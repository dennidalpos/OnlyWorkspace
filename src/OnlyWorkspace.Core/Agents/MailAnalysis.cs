using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OnlyWorkspace.Core.Security;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Agents;

/// <summary>What the user wants out of a set of emails: a preset, free text, or both.</summary>
public sealed class AnalysisGoal
{
    public const string Summary = "summary";
    public const string Reconstruct = "reconstruct";
    public const string OpenItems = "open";
    public const string Table = "table";
    public const string Calendar = "calendar";
    public const string FollowUps = "followups";
    /// <summary>Only the user's own request, no preset meaning.</summary>
    public const string Custom = "custom";

    public string Preset { get; set; } = Summary;
    public string Instruction { get; set; } = string.Empty;

    public bool IsReconstruction => Preset == Reconstruct;
    public bool IsTable => Preset == Table;
    public bool IsCalendar => Preset == Calendar;
    public bool IsFollowUps => Preset == FollowUps;

    public string Label => Preset switch
    {
        Reconstruct => L.T("Ricostruisci la pratica", "Rebuild the case"),
        OpenItems => L.T("Punti aperti", "Open items"),
        Table => L.T("Tabella dati", "Data table"),
        Calendar => L.T("Appuntamenti e scadenze", "Appointments and deadlines"),
        FollowUps => L.T("Email senza risposta", "Unanswered emails"),
        Custom => L.T("Personalizzata", "Custom"),
        _ => L.T("Riepilogo", "Overview")
    };

    /// <summary>Goal sentence for the prompts: preset meaning, then the user's own indications.</summary>
    public string Describe()
    {
        var preset = Preset switch
        {
            OpenItems => "Elenca i punti aperti: richieste in attesa di risposta, impegni presi, problemi non risolti, con chi li ha posti e quando.",
            Table => "Raccogli i dati principali di ogni email o documento (controparte, oggetto, date, scadenze, importi, riferimenti).",
            _ => "Riepiloga i contenuti: argomenti, decisioni, persone coinvolte, date e importi rilevanti."
        };
        var instruction = Instruction.Trim();
        if (instruction.Length == 0) return preset;
        // Free text alone drives a summary or a custom search; with another preset it refines it.
        return Preset is Summary or Custom ? instruction : preset + "\nIndicazioni dell'utente: " + instruction;
    }
}

public enum DocumentStatus
{
    Read,
    Scanned,
    Protected,
    Unsupported,
    TooLarge,
    /// <summary>Link or OLE object: Outlook cannot save it as a file.</summary>
    NotCopiable,
    /// <summary>External profile without permission to receive attachment content.</summary>
    NotSent,
    Empty,
    Error,
    Incomplete,
    /// <summary>Archived metadata only: the attachment content was intentionally not extracted.</summary>
    Reference,
    Blocked
}

/// <summary>One attachment met during an analysis and what happened to it.</summary>
public sealed class DocumentOutcome
{
    public string? ExtractionProblem { get; set; }

    public string Name { get; set; } = string.Empty;
    public DocumentStatus Status { get; set; } = DocumentStatus.Incomplete;
    public string EmailSubject { get; set; } = string.Empty;
    public DateTime EmailDate { get; set; }
    public string EntryId { get; set; } = string.Empty;
    public string StoreId { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public bool IncludedInRequest { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool PreparedForRequest { get; set; }

    public bool WasRead => Status == DocumentStatus.Read;

    public static bool CanRead(AttachmentFacts attachment) =>
        attachment.ScanStatus is not AttachmentScanStatus.Threat and not AttachmentScanStatus.Removed;

    /// <summary>Why an attachment was not copied for reading (OutlookDataService.CopyAttachments).</summary>
    public static DocumentStatus NotCopied(AttachmentFacts attachment, bool hasReader, bool contentAllowed) =>
        !CanRead(attachment) ? DocumentStatus.Blocked
        : !hasReader ? DocumentStatus.Unsupported
        : !contentAllowed ? DocumentStatus.NotSent
        : attachment.Size > AttachmentFacts.MaxCopyBytes ? DocumentStatus.TooLarge
        : DocumentStatus.NotCopiable;

    /// <summary>Only complete extraction can contribute text; partial does not necessarily mean oversized.</summary>
    public void ApplyExtraction(AttachmentExtraction extraction)
    {
        ExtractionProblem = extraction.Problem;
        Status = extraction.Truncated
            ? ExtractionProblem is null or "" or "text-limit" or "size-limit" or "expanded-size-limit"
                ? DocumentStatus.TooLarge : DocumentStatus.Incomplete
            : extraction.Error != null ? DocumentStatus.Error
            : ExtractionProblem switch
            {
                "scanned" or "ocr-unavailable" or "ocr-off" => DocumentStatus.Scanned,
                "protected" => DocumentStatus.Protected,
                "unsupported" => DocumentStatus.Unsupported,
                "archive-container" or "executable" => DocumentStatus.Reference,
                "text-limit" or "size-limit" or "expanded-size-limit" => DocumentStatus.TooLarge,
                null or "" => string.IsNullOrWhiteSpace(extraction.Text) ? DocumentStatus.Empty : DocumentStatus.Read,
                _ => DocumentStatus.Incomplete
            };
    }

    public string Reason => Status switch
    {
        DocumentStatus.Scanned => ExtractionProblem switch
        {
            "ocr-unavailable" => L.T("scansione o immagine: OCR non disponibile su questo PC", "scan or image: OCR not available on this PC"),
            "ocr-off" => L.T("scansione o immagine: OCR disattivato nelle impostazioni", "scan or image: OCR turned off in the settings"),
            _ => L.T("scansione o immagine senza testo riconoscibile", "scan or image without recognizable text")
        },
        DocumentStatus.Protected => L.T("protetto da password", "password protected"),
        DocumentStatus.Unsupported => UnsupportedReason(Name),
        DocumentStatus.Reference => L.T("solo riferimento: contenuto non estratto", "reference only: content not extracted"),
        DocumentStatus.TooLarge => L.T("troppo grande per essere letto intero", "too large to be read whole"),
        DocumentStatus.NotCopiable => L.T("collegamento o oggetto incorporato che Outlook non salva come file", "link or embedded object that Outlook does not save as a file"),
        DocumentStatus.Blocked => L.T("bloccato o con minaccia nota: contenuto escluso", "blocked or with a known threat: content excluded"),
        DocumentStatus.NotSent => L.T("contenuto non inviato al provider esterno", "content not sent to the external provider"),
        DocumentStatus.Empty => L.T("nessun testo all'interno", "no text inside"),
        DocumentStatus.Error => L.T("errore di lettura", "read error"),
        DocumentStatus.Incomplete => ExtractionProblem switch
        {
            "depth-limit" => L.T("contenitore oltre la profondità massima di lettura", "container beyond the maximum reading depth"),
            "scanned" => L.T("documento non letto per intero: contiene pagine scansionate senza testo riconoscibile", "document not read in full: it contains scanned pages without recognizable text"),
            "ocr-unavailable" => L.T("documento non letto per intero: contiene pagine scansionate e l'OCR non è disponibile su questo PC", "document not read in full: it contains scanned pages and OCR is not available on this PC"),
            "ocr-off" => L.T("documento non letto per intero: contiene pagine scansionate e l'OCR è disattivato nelle impostazioni", "document not read in full: it contains scanned pages and OCR is turned off in the settings"),
            "protected" => L.T("documento non letto per intero: contiene contenuti protetti da password", "document not read in full: it contains password-protected content"),
            "unsupported" or "unsupported-msg-attachment" => L.T("documento non letto per intero: contiene elementi non supportati", "document not read in full: it contains unsupported items"),
            "nested-read-error" => L.T("documento non letto per intero: errore di lettura di un elemento interno", "document not read in full: read error of an inner item"),
            "malformed-calendar" => L.T("documento non letto per intero: calendario non valido", "document not read in full: invalid calendar"),
            _ => L.T("documento non letto per intero", "document not read in full")
        },
        _ => L.T("letto", "read")
    };

    private static string UnsupportedReason(string name)
    {
        int dot = name.LastIndexOf('.');
        var ext = dot >= 0 ? name.Substring(dot + 1).ToLowerInvariant() : string.Empty;
        return ext switch
        {
            "doc" or "dot" or "xls" or "xlt" or "zip" => L.T("struttura o contenuto non supportati", "structure or content not supported"),
            "ppt" or "pps" => L.T("formato PowerPoint 97-2003 non supportato (salvare come .pptx)", "PowerPoint 97-2003 format not supported (save as .pptx)"),
            "heic" or "webp" => L.T("immagine in un formato senza OCR", "image in a format without OCR"),
            "rar" or "7z" or "gz" or "tgz" or "cab" => L.T("archivio compresso non supportato", "compressed archive not supported"),
            "p7m" => L.T("file firmato: il documento al suo interno non è in un formato supportato", "signed file: the document inside is not in a supported format"),
            "p7s" => "firma digitale separata, senza documento",
            _ => L.T("formato non supportato", "format not supported")
        };
    }
}

public sealed class AnalysisStats
{
    public int Found { get; set; }
    public int Analyzed { get; set; }
    /// <summary>Emails cited by the final answer.</summary>
    public int Relevant { get; set; }
    public int Failed { get; set; }
    public bool Stopped { get; set; }
    public DateTime? Oldest { get; set; }
    public DateTime? Newest { get; set; }
    public List<DocumentOutcome> Documents { get; } = new();
    /// <summary>Emails (subject and date) whose whole text does not fit the profile's context: not read at all.</summary>
    public List<string> TooLong { get; } = new();
    /// <summary>Emails the profile's exposure level kept out: no card at «Minimo», or past the level's data limit.</summary>
    public List<string> NotExposed { get; } = new();
}

public static class AnalysisReport
{
    /// <summary>Deterministic closing section: what was read and, by name, what was not and why.</summary>
    public static string BuildFooter(AnalysisStats s)
    {
        var sb = new StringBuilder();
        sb.Append(L.T("**Analisi", "**Analysis")).Append(s.Stopped ? L.T(" interrotta", " stopped") : string.Empty).Append("**: ")
          .Append(s.Analyzed == 1 ? L.T("1 email letta", "1 email read") : L.T($"{s.Analyzed} email lette", $"{s.Analyzed} emails read")).Append(L.T(" su ", " of ")).Append(s.Found);
        if (s.Oldest.HasValue && s.Newest.HasValue) sb.Append(L.T($" (dal {s.Oldest:dd/MM/yyyy} al {s.Newest:dd/MM/yyyy})", $" (from {s.Oldest:dd/MM/yyyy} to {s.Newest:dd/MM/yyyy})"));
        sb.Append(", ").Append(s.Relevant).Append(L.T(s.Relevant == 1 ? " citata nella risposta." : " citate nella risposta.", " cited in the answer."));
        if (s.Failed > 0) sb.Append(s.Failed == 1 ? L.T(" 1 email non analizzata per un errore del modello.", " 1 email not analyzed because of a model error.") : L.T($" {s.Failed} email non analizzate per un errore del modello.", $" {s.Failed} emails not analyzed because of a model error."));

        int read = s.Documents.Count(d => d.WasRead);
        if (read > 0) sb.Append(read == 1 ? L.T(" 1 allegato letto.", " 1 attachment read.") : L.T($" {read} allegati letti.", $" {read} attachments read."));
        AppendNotSent(sb, s.Documents);

        if (s.TooLong.Count > 0)
        {
            sb.Append(L.T("\n\n**Email troppo lunghe per il contesto del profilo in uso (", "\n\n**Emails too long for the context of the profile in use (")).Append(s.TooLong.Count)
              .Append(L.T(")**: non lette, per non rispondere su una parte sola. Ripeti l'analisi con un profilo dal contesto più ampio.", ")**: not read, so as not to answer on a part only. Repeat the analysis with a profile with a larger context."));
            foreach (var e in s.TooLong.Take(MaxListed)) sb.Append("\n- ").Append(e);
            if (s.TooLong.Count > MaxListed) sb.Append("\n- … e altre ").Append(s.TooLong.Count - MaxListed).Append('.');
        }

        if (s.NotExposed.Count > 0)
        {
            sb.Append(L.T("\n\n**Email non inviate per il livello di esposizione del profilo (", "\n\n**Emails not sent because of the profile's exposure level (")).Append(s.NotExposed.Count)
              .Append(L.T(")**: senza scheda di sintesi o oltre il limite di dati del livello. Restano nell'archivio locale.", ")**: without a summary card or over the level's data limit. They stay in the local archive."));
            foreach (var e in s.NotExposed.Take(MaxListed)) sb.Append("\n- ").Append(e);
            if (s.NotExposed.Count > MaxListed) sb.Append("\n- … e altre ").Append(s.NotExposed.Count - MaxListed).Append('.');
        }

        AppendNotRead(sb, s.Documents, withEmail: true);
        return sb.ToString();
    }

    /// <summary>
    /// Lines under an action on one email, whatever the model answered: the attachments not read and why,
    /// with the labels of the analysis footer. Empty when every attachment was read.
    /// </summary>
    public static string EmailDocuments(IReadOnlyCollection<DocumentOutcome> documents)
    {
        var notSent = new StringBuilder();
        AppendNotSent(notSent, documents);
        var sb = new StringBuilder();
        if (notSent.Length > 0) sb.Append("\n\n*").Append(notSent.ToString().TrimStart()).Append('*');
        AppendNotRead(sb, documents, withEmail: false);
        return sb.ToString();
    }

    /// <summary>
    /// The same reasons for the model, after the attachments it reads: it learns which documents the email carries
    /// and why it cannot see them, instead of guessing.
    /// </summary>
    public static string NotReadForModel(IReadOnlyCollection<DocumentOutcome> documents)
    {
        var list = NotReadList(documents);
        return list.Length == 0 ? string.Empty : "\n\n[Allegati non letti, contenuto non incluso: " + list + "]";
    }

    /// <summary>Every attachment not read, as «name (reason)», separated by «; ». Empty when all were read.</summary>
    public static string NotReadList(IEnumerable<DocumentOutcome> documents) =>
        string.Join("; ", documents.Where(d => !d.WasRead).Select(d => d.Name + " (" + d.Reason + ")"));

    // Same reason for all of them: a count, not a line per file.
    private static void AppendNotSent(StringBuilder sb, IEnumerable<DocumentOutcome> documents)
    {
        int notSent = documents.Count(d => d.Status == DocumentStatus.NotSent);
        if (notSent == 0) return;
        sb.Append(notSent == 1 ? L.T(" 1 allegato non inviato", " 1 attachment not sent") : L.T($" {notSent} allegati non inviati", $" {notSent} attachments not sent"))
          .Append(L.T(" al provider esterno (opzione del profilo disattivata).", " to the external provider (profile option turned off)."));
    }

    private static void AppendNotRead(StringBuilder sb, IEnumerable<DocumentOutcome> documents, bool withEmail)
    {
        var problems = documents.Where(d => d.Status != DocumentStatus.Read && d.Status != DocumentStatus.NotSent).ToList();
        if (problems.Count == 0) return;
        sb.Append(L.T("\n\n**Documenti non letti (", "\n\n**Documents not read (")).Append(problems.Count).Append(")**");
        foreach (var d in problems.Take(MaxListed))
        {
            sb.Append("\n- `").Append(d.Name).Append("` — ").Append(d.Reason);
            if (withEmail) sb.Append(L.T(" · email «", " · email «")).Append(d.EmailSubject).Append(L.T("» del ", "» of ")).Append(d.EmailDate.ToString("dd/MM/yyyy"));
        }
        if (problems.Count > MaxListed) sb.Append("\n- … e altri ").Append(problems.Count - MaxListed).Append('.');
    }

    private const int MaxListed = 40;
}

public static class FlowAnalysisReport
{
    public static string MissingOriginals(int missing, IReadOnlyList<string> examples) =>
        L.T($"\n{missing} originali non disponibili per questa analisi (possibile cache parziale, spostamento o rimozione). ", $"\n{missing} originals not available for this analysis (possibly a partial cache, a move or a removal). ") +
        L.T($"La sintesi non copre quelle email: {string.Join("; ", examples)}{(missing > examples.Count ? "; …" : string.Empty)}.", $"The summary does not cover those emails: {string.Join("; ", examples)}{(missing > examples.Count ? "; …" : string.Empty)}.");
}

public static class AnalysisTable
{
    /// <summary>TSV for the clipboard (quote=false) or CSV with RFC 4180 quoting.</summary>
    public static string ToDelimited(IReadOnlyList<string> headers, IEnumerable<string[]> rows, char separator, bool quote)
    {
        var sb = new StringBuilder();
        void Row(IEnumerable<string> cells) => sb.AppendLine(string.Join(separator.ToString(), cells.Select(c => Cell(c, separator, quote))));
        Row(headers);
        foreach (var row in rows) Row(row);
        return sb.ToString();
    }

    // A leading + or - is left alone on amounts and phone numbers.
    private static readonly System.Text.RegularExpressions.Regex SignedNumber = new(@"\A[+\-][\d\s.,'/()%€$£\-]*\z");

    /// <summary>Values come from an untrusted email: Excel runs a cell starting with = @ + - as a formula.</summary>
    private static string NeutralizeFormula(string v)
    {
        if (v.Length == 0) return v;
        bool formula = v[0] == '=' || v[0] == '@' || ((v[0] == '+' || v[0] == '-') && !SignedNumber.IsMatch(v));
        return formula ? "'" + v : v;
    }

    /// <summary>One delimited cell: line breaks flattened, formulas neutralized, RFC 4180 quoting when asked.</summary>
    internal static string Cell(string value, char separator, bool quote)
    {
        var v = NeutralizeFormula((value ?? string.Empty).Replace("\r", " ").Replace("\n", " ").TrimStart());
        if (!quote) return v.Replace('\t', ' ');
        return v.IndexOfAny(new[] { separator, '"' }) >= 0 || v.Length != v.Trim().Length ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}
