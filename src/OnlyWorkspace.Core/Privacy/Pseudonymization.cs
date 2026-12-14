using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>Plain local data only. Never serialized with a model request or audit record.</summary>
public sealed class PrivacyEntity
{
    public long Id { get; set; }
    public string Category { get; set; } = "PERSONA";
    public string Value { get; set; } = string.Empty;
    /// <summary>Masked only in the header lines and attachment markers of the request, not in the free text (#74).</summary>
    public bool HeaderOnly { get; set; }
}

public sealed class PseudonymizationContext
{
    public IReadOnlyList<PrivacyIdentity> Entities { get; }
    public bool MaskAmounts { get; }
    public bool MaskDates { get; }
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly TimeSpan _budget;
    private readonly CancellationToken _token;
    private PrivacyEntityIndex? _index;
    internal CancellationToken Token => _token;
    internal TimeSpan Remaining => _budget - _elapsed.Elapsed;
    internal IEnumerable<PseudonymMatch> MatchEntities(string text) => (_index ??= new PrivacyEntityIndex(Entities, Check)).Detect(text, Check);
    /// <summary>Category of the attachment file names the pane writes into the request: masked before any rule, restored in the answer.</summary>
    public const string AttachmentCategory = "ALLEGATO";
    public PseudonymizationContext(IEnumerable<PrivacyEntity>? entities = null, bool maskAmounts = false,
        bool maskDates = false, CancellationToken token = default, TimeSpan? budget = null)
    {
        Entities = Array.AsReadOnly((entities ?? Array.Empty<PrivacyEntity>()).Select(e =>
            new PrivacyIdentity(e.Category, e.Value)).ToArray());
        MaskAmounts = maskAmounts; MaskDates = maskDates; _token = token;
        _budget = budget ?? TimeSpan.FromSeconds(10);
        if (_budget <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(budget));
    }
    public void Check()
    {
        _token.ThrowIfCancellationRequested();
        if (_elapsed.Elapsed > _budget) throw new DataEgressBlockedException(L.T("Pseudonimizzazione non completata in tempo: nessun dato inviato.", "Pseudonymization did not finish in time: no data sent."));
    }
}

public sealed class PrivacyIdentity
{
    public string Category { get; }
    public string Value { get; }
    public PrivacyIdentity(string category, string value) { Category = category; Value = value; }
}

public sealed class PseudonymMatch
{
    public int Start { get; }
    public int Length { get; }
    public string Category { get; }
    public PseudonymMatch(int start, int length, string category) { Start = start; Length = length; Category = category; }
}

public interface IPseudonymizationStrategy
{
    string Id { get; }
    string Revision { get; }
    int Priority { get; }
    IEnumerable<PseudonymMatch> Detect(string text, PseudonymizationContext context);
}

public sealed class PseudonymizationAudit
{
    public string RequestId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Utc { get; set; } = DateTime.UtcNow;
    public string Outcome { get; set; } = "prepared";
    public Dictionary<string, string> Revisions { get; set; } = new();
    public Dictionary<string, int> Counts { get; set; } = new();
}

public interface IPseudonymizationAuditStore
{
    void Write(PseudonymizationAudit record);
    IReadOnlyList<PseudonymizationAudit> Read();
}

/// <summary>Versioned, shipped data. No downloaded rules and no executable extensions.</summary>
public sealed class PseudonymizationCatalog
{
    private static readonly Lazy<string> RevisionValue = new(() => Load().Revision);
    public static string CurrentRevision => RevisionValue.Value;
    public string Revision { get; set; } = string.Empty;
    public string NamePattern { get; set; } = string.Empty;
    public List<string> NameOpeners { get; set; } = new();
    public List<PrivacyPattern> Patterns { get; set; } = new();
    /// <summary>Labels of the local recognizer mapped to catalog categories (#248); read by the ner strategy (#247).</summary>
    public Dictionary<string, string> NerLabels { get; set; } = new();
    public string? CategoryOfNerLabel(string label) => NerLabels.TryGetValue(label ?? string.Empty, out var category) ? category : null;
    internal static bool ValidCategory(string value) => !string.IsNullOrEmpty(value) && value.Length <= 16 &&
        System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[A-Z][A-Z0-9]+\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    public static PseudonymizationCatalog Load()
    {
        using var input = typeof(PseudonymizationCatalog).Assembly.GetManifestResourceStream("OnlyWorkspace.Core.Privacy.strategies.json")
            ?? throw new DataEgressBlockedException(L.T("Strategie di pseudonimizzazione mancanti: nessun dato inviato.", "Pseudonymization strategies missing: no data sent."));
        using var reader = new StreamReader(input);
        var catalog = JsonSerializer.Deserialize<PseudonymizationCatalog>(reader.ReadToEnd())
            ?? throw new DataEgressBlockedException(L.T("Strategie di pseudonimizzazione non valide: nessun dato inviato.", "Pseudonymization strategies not valid: no data sent."));
        catalog.Validate();
        return catalog;
    }
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Revision) || string.IsNullOrWhiteSpace(NamePattern) || Patterns.Count == 0 ||
            Patterns.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != Patterns.Count)
            throw new InvalidDataException("Invalid privacy catalog.");
        if (NerLabels.Any(kv => string.IsNullOrWhiteSpace(kv.Key) || !ValidCategory(kv.Value))) throw new InvalidDataException("Invalid privacy label map.");
        var names = Regex(NamePattern);
        if (!names.GetGroupNames().Contains("name") || !names.GetGroupNames().Contains("email")) throw new InvalidDataException("Invalid privacy name pattern.");
        foreach (var p in Patterns)
            if (string.IsNullOrWhiteSpace(p.Id) || !ValidCategory(p.Category) ||
                (p.Option != "" && p.Option != "amounts" && p.Option != "dates") || !PatternChecks.Known(p.Check ?? "") || !Regex(p.Pattern).GetGroupNames().Contains("value"))
                throw new InvalidDataException("Invalid privacy pattern.");
    }
    internal static Regex Regex(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    /// <param name="recognizer">The local model layer (#247); null keeps the rules alone.</param>
    public IReadOnlyList<IPseudonymizationStrategy> Strategies(INerRecognizer? recognizer = null) => Patterns.Select(p =>
        (IPseudonymizationStrategy)new PatternStrategy(p, Revision))
        .Concat(new IPseudonymizationStrategy[] { new EntityStrategy(Revision), new AttachmentNameStrategy(Revision), new FormFieldStrategy(Revision) })
        .Concat(recognizer == null ? Array.Empty<IPseudonymizationStrategy>() : new IPseudonymizationStrategy[] { new NerStrategy(recognizer, this) }).ToArray();

    private sealed class PatternStrategy : IPseudonymizationStrategy
    {
        private readonly PrivacyPattern _rule;
        private readonly Regex _pattern;
        public string Id => _rule.Id;
        public string Revision { get; }
        public int Priority => _rule.Priority;
        public PatternStrategy(PrivacyPattern rule, string revision) { _rule = rule; Revision = revision; _pattern = Regex(rule.Pattern); }
        public IEnumerable<PseudonymMatch> Detect(string text, PseudonymizationContext context)
        {
            if ((_rule.Option == "amounts" && !context.MaskAmounts) || (_rule.Option == "dates" && !context.MaskDates)) yield break;
            foreach (Match match in _pattern.Matches(text))
            {
                context.Check();
                var value = match.Groups["value"];
                int length = PatternChecks.ValidLength(_rule.Check ?? "", value.Value);
                if (length > 0) yield return new PseudonymMatch(value.Index, length, _rule.Category);
            }
        }
    }
    private sealed class EntityStrategy : IPseudonymizationStrategy
    {
        public string Id => "local-entities";
        public string Revision { get; }
        public int Priority => 50;
        public EntityStrategy(string revision) => Revision = revision;
        public IEnumerable<PseudonymMatch> Detect(string text, PseudonymizationContext context)
        {
            foreach (var match in context.MatchEntities(text))
                if (match.Category != PseudonymizationContext.AttachmentCategory) yield return match;
        }
    }
    // A file name may hold a tax code, a name or a company: the whole name goes before every rule (#52), never cut by one.
    private sealed class AttachmentNameStrategy : IPseudonymizationStrategy
    {
        public string Id => "attachment-names";
        public string Revision { get; }
        public int Priority => 1000;
        public AttachmentNameStrategy(string revision) => Revision = revision;
        public IEnumerable<PseudonymMatch> Detect(string text, PseudonymizationContext context)
        {
            foreach (var match in context.MatchEntities(text))
                if (match.Category == PseudonymizationContext.AttachmentCategory) yield return match;
        }
    }
}

public sealed class PrivacyPattern
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Pattern { get; set; } = string.Empty;
    public string Option { get; set; } = string.Empty;
    /// <summary>Checksum the value must pass: "" (none), "luhn", "iban", "piva" or "phone" (<see cref="PatternChecks"/>).</summary>
    public string Check { get; set; } = string.Empty;
    public int Priority { get; set; }
}
