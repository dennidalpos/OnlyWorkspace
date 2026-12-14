using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>One reversible map per request. The map never enters the audit record.</summary>
public sealed partial class Pseudonymizer
{
    private static readonly Regex Placeholder = new(@"\[[A-Z][A-Z0-9]{1,15}_\d+\]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    // Only the references the product writes: placeholders ([CAT_n], [FATTO_n]) and citations ([Mn], [Wn]). Any other text in
    // capitals between brackets ([RSSMRA80A01H501U], [AB123CD]) is data and goes through the rules (#52).
    private static readonly Regex ProtectedToken = new(@"\[(?:[A-Z][A-Z0-9]{1,15}_\d+|[MW]\d+)\]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly JsonSerializerOptions JsonText = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Dictionary<string, string> _byValue = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _byPlaceholder = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reserved = new(StringComparer.Ordinal);
    private readonly PseudonymizationCatalog _catalog;
    private readonly IReadOnlyList<IPseudonymizationStrategy> _strategies;
    private readonly PrivacyEntity[] _entities;
    private readonly bool _amounts, _dates;
    private readonly TimeSpan? _budget;
    private bool _used;
    // Messages this map produced: CloudRequestGuard.SealMasked accepts nothing else (reference equality).
    private readonly HashSet<ChatMessage> _produced = new();
    internal bool Produced(ChatMessage message) => _produced.Contains(message);
    public int Count => _byPlaceholder.Count;
    public bool UsesLocalRecognition => _strategies.Any(strategy => strategy is NerStrategy);
    public PseudonymizationAudit Audit { get; } = new();

    public Pseudonymizer(IEnumerable<PrivacyEntity>? entities = null, bool maskAmounts = false, bool maskDates = false,
        PseudonymizationCatalog? catalog = null, IEnumerable<IPseudonymizationStrategy>? strategies = null, TimeSpan? budget = null, INerRecognizer? recognizer = null)
    {
        _catalog = catalog ?? PseudonymizationCatalog.Load(); _catalog.Validate();
        _strategies = (strategies ?? _catalog.Strategies(recognizer)).OrderByDescending(s => s.Priority).ThenBy(s => s.Id, StringComparer.Ordinal).ToArray();
        if (_strategies.Count == 0 || _strategies.Any(s => string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Revision)) ||
            _strategies.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != _strategies.Count)
            throw new DataEgressBlockedException(L.T("Strategie di pseudonimizzazione non valide: nessun dato inviato.", "Pseudonymization strategies not valid: no data sent."));
        _entities = (entities ?? Array.Empty<PrivacyEntity>()).Select(e => new PrivacyEntity { Id = e.Id, Category = e.Category, Value = e.Value, HeaderOnly = e.HeaderOnly }).ToArray();
        _amounts = maskAmounts; _dates = maskDates; _budget = budget;
        Audit.Revisions["catalog"] = _catalog.Revision;
        foreach (var strategy in _strategies) Audit.Revisions[strategy.Id] = strategy.Revision;
    }

    public IReadOnlyList<ChatMessage> Mask(IEnumerable<ChatMessage> messages) => Mask(messages, default);
    public IReadOnlyList<ChatMessage> Mask(IEnumerable<ChatMessage> messages, CancellationToken token)
    {
        if (_used) throw new InvalidOperationException("Use a new map for every request.");
        _used = true;
        try
        {
            var list = messages.ToArray(); var entities = new List<PrivacyEntity>(_entities);
            // A recognizer that must start again (new process, model changed on disk: #67) gets its start-up time on top.
            var budget = (_budget ?? BudgetFor(list)) + PendingStartup();
            var context = new PseudonymizationContext(_entities, _amounts, _dates, token, budget); context.Check();
            var names = PseudonymizationCatalog.Regex(_catalog.NamePattern);
            foreach (var message in list)
            {
                context.Check();
                foreach (Match p in ProtectedToken.Matches(message.Content)) _reserved.Add(p.Value);
                string plain = PrivacyText.NormalizeSpaces(message.Content);
                foreach (Match match in names.Matches(plain))
                {
                    context.Check();
                    foreach (string name in NameForms(match.Groups["name"].Value)) entities.Add(new PrivacyEntity { Value = name });
                }
                foreach (Match match in WrittenNames.Matches(plain))
                {
                    context.Check();
                    entities.AddRange(WrittenNameEntities(match));
                }
            }
            // Keep the same deadline for discovery and detection.
            var unique = entities.GroupBy(e => e.Category + "\0" + e.Value + "\0" + e.HeaderOnly, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            var detected = new PseudonymizationContext(unique.Where(e => !e.HeaderOnly), _amounts, _dates, token, budget);
            var headerNames = new PseudonymizationContext(unique.Where(e => e.HeaderOnly), _amounts, _dates, token, budget);
            var output = new List<ChatMessage>();
            foreach (var message in list) { context.Check(); output.Add(new ChatMessage(message.Role, MaskText(message.Content, detected, headerNames, context))); }
            context.Check();
            foreach (var message in output) _produced.Add(message);
            return output;
        }
        catch (OperationCanceledException) { Audit.Outcome = "cancelled"; throw; }
        // Already worded for the reader (timeout, recognizer unavailable...): keep the real reason instead of a generic one.
        catch (DataEgressBlockedException) { Audit.Outcome = "blocked"; throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Audit.Outcome = "blocked"; throw new DataEgressBlockedException(L.T("Pseudonimizzazione non completata: la richiesta non è stata inviata.", "Pseudonymization not completed: the request was not sent."), ex); }
    }

    /// <summary>
    /// Names the product writes in its own lines (#64): the organizer of a calendar item and the file names in the
    /// attachment markers, including those of attachments nested in an attached email ([Email allegata: ...] and the
    /// [Allegato: ...] lines under it) and of archived attachments (--- Allegato: ... ---). They become request entities
    /// with the same neutral labels as the names the pane knows (#52), so they are masked wherever they appear.
    /// </summary>
    private static readonly Regex WrittenNames = new(
        @"^[ \t]*Organizzatore:[ \t]*(?<organizer>[^\r\n]+?)[ \t]*\r?$" +
        @"|\[(?:Allegato|Email allegata):[ \t]*(?<file>[^\[\]\r\n][^\]\r\n]*?)(?:[ \t]+—[^\]\r\n]*)?\]" +
        @"|^---[ \t]Allegato:[ \t]*(?<file>[^\r\n]+?)[ \t]+---[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    // «allegato» is the reader's placeholder for an attachment without a name: masking it would hide the word everywhere.
    private static IEnumerable<PrivacyEntity> WrittenNameEntities(Match match)
    {
        var organizer = match.Groups["organizer"];
        if (organizer.Success) return RequestNames.Entities(new[] { organizer.Value }, Array.Empty<string>());
        string file = match.Groups["file"].Value.Trim();
        return string.Equals(file, "allegato", StringComparison.OrdinalIgnoreCase)
            ? Array.Empty<PrivacyEntity>()
            : RequestNames.Entities(Array.Empty<string>(), new[] { file });
    }

    /// <summary>
    /// The forms of one sender name to mask everywhere in the request: «Rossi, Mario» is also «Mario Rossi» and «Rossi Mario»;
    /// greetings and titles in front are dropped while two words remain. One word alone is too common to mask everywhere.
    /// </summary>
    internal IEnumerable<string> NameForms(string raw)
    {
        string text = raw.Trim().Trim('"', '\'', '“', '”').Trim();
        int comma = text.IndexOf(',');
        if (comma > 0)
        {
            string last = text.Substring(0, comma).Trim(), first = text.Substring(comma + 1).Trim();
            if (last.Length > 0 && first.Length > 0 && last.IndexOf(' ') < 0 && first.Split(' ').Length <= 2)
            {
                yield return last + ", " + first; yield return first + " " + last; yield return last + " " + first;
                yield break;
            }
            text = text.Replace(",", " ");
        }
        var words = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 2 && _catalog.NameOpeners.Contains(words[0].TrimEnd('.', ':'), StringComparer.OrdinalIgnoreCase)) words.RemoveAt(0);
        if (words.Count >= 2) yield return string.Join(" ", words);
    }

    // The 10 s default fits rules only; with the local recognizer each 2000-char block may use its own budget, so a long attachment needs more.
    private TimeSpan BudgetFor(ChatMessage[] messages)
    {
        var budget = TimeSpan.FromSeconds(10);
        if (UsesLocalRecognition)
            foreach (var message in messages)
                foreach (var (_, length) in NerStrategy.Blocks(message.Content)) budget += NerStrategy.BudgetFor(length);
        return budget > TimeSpan.FromMinutes(5) ? TimeSpan.FromMinutes(5) : budget;
    }

    /// <summary>
    /// Where names are written as names: header lines, also quoted (&gt;), in bold, after a list number («[1] Da: …») or in
    /// English (Da:, A:, Cc:, Ccn:, Mittente:, Destinatari:, From:, To:, Bcc:, Organizzatore:, Partecipanti:), the headers of
    /// the conversation messages ([Messaggio #n - Nome (data)]:) and of archived emails ([Email del … da Nome …]),
    /// attachment markers ([Allegato: …], [Allegati …], [Email allegata: …], --- Allegato: … ---) and names quoted in «…».
    /// A single-word name (#74) is masked only inside these spans.
    /// </summary>
    private static readonly Regex HeaderSpans = new(
        @"^[ \t>*]*(?:\[[^\]\r\n]{1,12}\][ \t]*)?\**(?:Da|A|Cc|Ccn|Bcc|From|To|Mittente|Destinatari?|Organizzatore|Partecipanti)\**[ \t]*:[^\r\n]*" +
        @"|^[ \t]*\[Messaggio #\d+[^\r\n]*" +
        @"|\[Email del [^\]\r\n]*\]" +
        @"|\[(?:Allegat|Email allegat)[^\]\r\n]*\]" +
        @"|^---[ \t]Allegat[^\r\n]*" +
        @"|«[^»\r\n]*»",
        RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    // Same priorities as the strategies for the names masked everywhere: a file name before every rule, a person after the rules (an address stays whole).
    private static int HeaderNamePriority(string category) => category == PseudonymizationContext.AttachmentCategory ? 1000 : 50;

    private TimeSpan PendingStartup()
    {
        var total = TimeSpan.Zero;
        foreach (var ner in _strategies.OfType<NerStrategy>()) total += ner.PendingStartup;
        return total;
    }

    private string MaskText(string text, PseudonymizationContext detected, PseudonymizationContext headerNames, PseudonymizationContext deadline)
    {
        // Rules read a copy of the same length with odd spaces made plain; the masks are cut from the original.
        string original = text; text = PrivacyText.NormalizeSpaces(text);
        var protectedSpans = ProtectedToken.Matches(text).Cast<Match>().Select(m => (Start: m.Index, End: m.Index + m.Length)).ToArray();
        var candidates = new List<(PseudonymMatch Match, int Priority, string Strategy)>();
        foreach (var strategy in _strategies)
        {
            deadline.Check();
            foreach (var match in strategy.Detect(text, detected))
            {
                deadline.Check();
                if (match.Start < 0 || match.Length <= 0 || match.Start > text.Length - match.Length || !PseudonymizationCatalog.ValidCategory(match.Category)) throw new InvalidOperationException("Invalid privacy match.");
                if (!protectedSpans.Any(p => match.Start < p.End && match.Start + match.Length > p.Start)) candidates.Add((match, strategy.Priority, strategy.Id));
            }
        }
        if (headerNames.Entities.Count > 0)
            foreach (Match span in HeaderSpans.Matches(text))
            {
                deadline.Check();
                foreach (var found in headerNames.MatchEntities(span.Value))
                {
                    var match = new PseudonymMatch(span.Index + found.Start, found.Length, found.Category);
                    if (!protectedSpans.Any(p => match.Start < p.End && match.Start + match.Length > p.Start)) candidates.Add((match, HeaderNamePriority(match.Category), "header-names"));
                }
            }
        var chosen = new List<PseudonymMatch>();
        foreach (var candidate in candidates.OrderByDescending(c => c.Priority).ThenByDescending(c => c.Match.Length).ThenBy(c => c.Match.Start).ThenBy(c => c.Strategy, StringComparer.Ordinal))
        {
            deadline.Check(); var m = candidate.Match;
            if (!chosen.Any(p => m.Start < p.Start + p.Length && m.Start + m.Length > p.Start)) chosen.Add(m);
            // A model entity cut by a rule keeps what the rule left out: «[INDIRIZZO_1] San Giovanni» was sent as is (#52).
            else if (candidate.Strategy == "ner")
                foreach (var rest in Uncovered(text, m, chosen)) chosen.Add(rest);
        }
        text = original;
        var output = new StringBuilder(); int position = 0;
        foreach (var match in chosen.OrderBy(m => m.Start))
        {
            deadline.Check(); output.Append(text, position, match.Start - position);
            string value = text.Substring(match.Start, match.Length), key = match.Category + "\0" + value;
            if (!_byValue.TryGetValue(key, out var placeholder))
            {
                _counters.TryGetValue(match.Category, out int n);
                do { placeholder = $"[{match.Category}_{++n}]"; } while (_reserved.Contains(placeholder));
                _counters[match.Category] = n; _byValue[key] = placeholder; _byPlaceholder[placeholder] = value;
            }
            Audit.Counts.TryGetValue(match.Category, out int count); Audit.Counts[match.Category] = checked(count + 1);
            output.Append(placeholder); position = match.Start + match.Length;
        }
        output.Append(text, position, text.Length - position); return output.ToString();
    }

    /// <summary>The parts of <paramref name="match"/> no chosen mask covers, trimmed of spaces and punctuation, with a letter or digit.</summary>
    private static IEnumerable<PseudonymMatch> Uncovered(string text, PseudonymMatch match, List<PseudonymMatch> chosen)
    {
        int end = match.Start + match.Length, start = match.Start;
        var covers = chosen.Where(p => p.Start < end && p.Start + p.Length > match.Start).OrderBy(p => p.Start).ToList();
        var rests = new List<PseudonymMatch>();
        foreach (var cover in covers.Concat(new[] { new PseudonymMatch(end, 0, match.Category) }))
        {
            int a = start, b = Math.Min(cover.Start, end);
            while (a < b && !char.IsLetterOrDigit(text[a])) a++;
            while (b > a && !char.IsLetterOrDigit(text[b - 1])) b--;
            if (b - a >= 2) rests.Add(new PseudonymMatch(a, b - a, match.Category));
            start = Math.Max(start, cover.Start + cover.Length);
        }
        return rests;
    }

    public string Restore(string text) => Placeholder.Replace(text, m => _byPlaceholder.TryGetValue(m.Value, out var v) ? v : m.Value);
    public string RestoreJson(string json) => Placeholder.Replace(json, m =>
    {
        if (!_byPlaceholder.TryGetValue(m.Value, out var value)) return m.Value;
        string quoted = JsonSerializer.Serialize(value, JsonText);
        return quoted.Substring(1, quoted.Length - 2);
    });
    public sealed class StreamRestorer
    {
        private readonly Pseudonymizer _owner;
        private readonly StringBuilder _pending = new();
        public StreamRestorer(Pseudonymizer owner) => _owner = owner;
        public string Push(string chunk)
        {
            _pending.Append(chunk); string text = _pending.ToString(); int open = text.LastIndexOf('[');
            int keep = open >= 0 && text.IndexOf(']', open) < 0 && text.Length - open <= 40 ? text.Length - open : 0;
            _pending.Clear(); if (keep > 0) _pending.Append(text, text.Length - keep, keep);
            return _owner.Restore(text.Substring(0, text.Length - keep));
        }
        public string Flush() { string text = _owner.Restore(_pending.ToString()); _pending.Clear(); return text; }
    }
}
