using System.Collections.Generic;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Security;

/// <summary>
/// Output of the extractor's security mode (--security): what the static reading saw in an attachment, its
/// links and what it could not read. Separate from AttachmentExtraction, so archive text and caches never change.
/// </summary>
public sealed class AttachmentInspection
{
    public string? Format { get; set; }
    public bool HasMacros { get; set; }
    /// <summary>Text, depth or size limits reached: part of the content was not read.</summary>
    public bool Truncated { get; set; }
    /// <summary>Reader problem of the attachment itself (protected, unsupported...), as in AttachmentExtraction.</summary>
    public string? Problem { get; set; }
    public string? Error { get; set; }
    public List<InspectionFinding> Findings { get; set; } = new();
    public List<InspectionLink> Links { get; set; } = new();
    public List<InspectionLimit> Limits { get; set; } = new();
    /// <summary>Files met inside the attachment (archives, attached emails), for the name and type checks.</summary>
    public List<InspectionEntry> Entries { get; set; } = new();
    /// <summary>Files read by a static reader (scripts, pages, documents with links): an unsupported top file is then not a gap.</summary>
    public int Inspected { get; set; }
}

public sealed class InspectionFinding
{
    /// <summary>Rule code (InspectionRules), never free text.</summary>
    public string Rule { get; set; } = string.Empty;
    /// <summary>File inside the attachment: «archivio.zip › avvio.ps1»; empty for the attachment itself.</summary>
    public string File { get; set; } = string.Empty;
    public int Line { get; set; }
    public int Column { get; set; }
    public string Snippet { get; set; } = string.Empty;
}

public sealed class InspectionLink
{
    public string File { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
}

public sealed class InspectionEntry
{
    /// <summary>Path inside the attachment: «cartella.zip › fattura.pdf.exe».</summary>
    public string File { get; set; } = string.Empty;
    /// <summary>FileSignature type of the content, null when not recognised.</summary>
    public string? DetectedType { get; set; }
}

public sealed class InspectionLimit
{
    public string File { get; set; } = string.Empty;
    /// <summary>Reason code: obfuscated, encoded-script, binary-program, unreadable-script, findings-limit, links-limit, entries-limit, text-limit, timeout.</summary>
    public string Reason { get; set; } = string.Empty;
}

/// <summary>Meaning and wording of each rule: the badge depends on these local values only.</summary>
public static class InspectionRules
{
    public static (ObservationKind Kind, string Text)? Describe(string rule) => rule switch
    {
        "script.download-exec" => (ObservationKind.Deception, L.T("Lo script scarica codice da Internet e lo esegue.", "The script downloads code from the Internet and runs it.")),
        "script.hidden-exec" => (ObservationKind.Deception, L.T("Lo script avvia un comando con la finestra nascosta.", "The script starts a command with a hidden window.")),
        "script.defense-change" => (ObservationKind.Deception, L.T("Lo script disattiva o modifica protezioni di Windows (Defender, firewall o copie di ripristino).", "The script turns off or changes Windows protections (Defender, firewall or restore copies).")),
        "script.encoded" => (ObservationKind.Attention, L.T("Lo script esegue un comando codificato, non leggibile direttamente.", "The script runs an encoded command, not directly readable.")),
        "script.obfuscated" => (ObservationKind.Attention, L.T("Lo script contiene codice offuscato che la lettura statica non risolve.", "The script contains obfuscated code that static reading does not resolve.")),
        "script.download" => (ObservationKind.Attention, L.T("Lo script scarica dati o file da Internet.", "The script downloads data or files from the Internet.")),
        "script.exec" => (ObservationKind.Context, L.T("Lo script avvia programmi o comandi.", "The script starts programs or commands.")),
        "html.script" => (ObservationKind.Context, L.T("La pagina contiene script.", "The page contains scripts.")),
        "html.password" => (ObservationKind.Attention, L.T("La pagina chiede una password in un modulo.", "The page asks for a password in a form.")),
        "html.password-external" => (ObservationKind.Deception, L.T("La pagina chiede una password e la invia a un sito esterno.", "The page asks for a password and sends it to an external site.")),
        "html.redirect" => (ObservationKind.Attention, L.T("La pagina porta automaticamente a un altro indirizzo.", "The page automatically leads to another address.")),
        "pdf.javascript" => (ObservationKind.Attention, L.T("Il PDF contiene azioni JavaScript.", "The PDF contains JavaScript actions.")),
        "pdf.launch" => (ObservationKind.Attention, L.T("Il PDF contiene un’azione che può avviare programmi o aprire file.", "The PDF contains an action that can start programs or open files.")),
        "ooxml.remote-template" => (ObservationKind.Attention, L.T("Il documento carica un modello da Internet quando viene aperto.", "The document loads a template from the Internet when it is opened.")),
        "ooxml.remote-object" => (ObservationKind.Deception, L.T("Il documento carica un oggetto esterno quando viene aperto (forma usata per far eseguire comandi a Office).", "The document loads an external object when it is opened (a form used to make Office run commands).")),
        "ooxml.remote-frame" => (ObservationKind.Attention, L.T("Il documento carica una pagina o un documento esterno quando viene aperto.", "The document loads an external page or document when it is opened.")),
        _ => null
    };

    public static string LimitText(string reason) => reason switch
    {
        "obfuscated" => L.T("codice offuscato non risolto dalla lettura statica", "obfuscated code not resolved by static reading"),
        "encoded-script" => L.T("script codificato (Script Encoder) non leggibile staticamente", "encoded script (Script Encoder) not statically readable"),
        "binary-program" => L.T("programma compilato: il comportamento non viene dedotto dalla sola presenza", "compiled program: its behaviour is not inferred from its mere presence"),
        "unreadable-script" => L.T("script non leggibile come testo", "script not readable as text"),
        "findings-limit" => L.T("osservazioni oltre il limite: elencate solo le prime", "observations over the limit: only the first ones listed"),
        "links-limit" => L.T("link oltre il limite: controllati solo i primi", "links over the limit: only the first ones checked"),
        "entries-limit" => L.T("file contenuti oltre il limite: controllati solo i primi nomi", "contained files over the limit: only the first names checked"),
        "text-limit" => L.T("contenuto oltre il limite di lettura", "content over the reading limit"),
        "timeout" => L.T("lettura interrotta per tempo", "reading stopped for time"),
        _ => L.T("contenuto non analizzato", "content not analyzed")
    };
}
