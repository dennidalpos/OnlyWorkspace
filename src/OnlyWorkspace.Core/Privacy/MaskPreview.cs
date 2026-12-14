using System;
using System.Collections.Generic;
using System.Linq;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>One mask of the outgoing text: the placeholder, its category and the original value, which never leaves the PC.</summary>
public sealed class MaskPreviewItem
{
    public string Placeholder { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Original { get; set; } = string.Empty;
}

/// <summary>What the user sees before attachment text goes to an Extended profile (#249): the masked text and the masks.</summary>
public sealed class MaskPreview
{
    /// <summary>The masked parts of the request that carry attachment text.</summary>
    public IReadOnlyList<string> Texts { get; set; } = Array.Empty<string>();
    public IReadOnlyList<MaskPreviewItem> Masks { get; set; } = Array.Empty<MaskPreviewItem>();
}

/// <summary>The user's answer. Without confirmation nothing is sent.</summary>
public sealed class MaskPreviewDecision
{
    public bool Confirmed { get; set; }
    /// <summary>Placeholders to show again as originals.</summary>
    public IReadOnlyCollection<string> Unmask { get; set; } = Array.Empty<string>();
    /// <summary>Literal values to mask in addition.</summary>
    public IReadOnlyCollection<string> AddValues { get; set; } = Array.Empty<string>();

    public static MaskPreviewDecision Cancel() => new();
}

/// <summary>The user declined the preview: a stop, not a model failure.</summary>
public sealed class MaskPreviewCancelledException : OperationCanceledException
{
    public MaskPreviewCancelledException() : base(L.T("Invio annullato dall'anteprima del mascheramento.", "Request cancelled from the masking preview.")) { }
}

public sealed partial class Pseudonymizer
{
    /// <summary>Marker the pane writes before each attachment's text.</summary>
    public const string AttachmentMarker = "[Allegato: ";
    /// <summary>Audit key counting manual edits; never a value.</summary>
    public const string ManualEditsKey = "MODIFICHE";
    private const string ManualCategory = "MANUALE";
    private const int MaxManualValue = 200, MaxManualEdits = 200;

    /// <summary>
    /// Where each reader's attachment text begins (Outlook copy, archive copy, security-check source). Only used to show
    /// that part: whether the preview appears depends on <see cref="ChatMessage.CarriesAttachmentText"/> alone (#69).
    /// </summary>
    private static readonly string[] AttachmentStarts = { AttachmentMarker, "--- Allegato: ", "<fonte id=\"attachment:" };

    /// <summary>Positions of the messages the caller marked as carrying attachment text.</summary>
    public static IReadOnlyList<int> AttachmentMessages(IReadOnlyList<ChatMessage> messages) =>
        Enumerable.Range(0, messages.Count).Where(i => messages[i].CarriesAttachmentText).ToList();

    /// <summary>
    /// Masked attachment text and the masks that exist in it, ready to show. <paramref name="attachmentMessages"/> are
    /// positions in <paramref name="masked"/>; each shows from its first attachment. Marked messages with no known start
    /// (a prior chat question) are left out, unless none has one: then they are shown whole, never nothing.
    /// </summary>
    public MaskPreview BuildPreview(IReadOnlyList<ChatMessage> masked, IEnumerable<int> attachmentMessages)
    {
        var marked = attachmentMessages.Where(i => i >= 0 && i < masked.Count).Distinct().OrderBy(i => i)
            .Select(i => (Content: masked[i].Content, Start: AttachmentStart(masked[i].Content))).ToList();
        bool anyStart = marked.Any(m => m.Start >= 0);
        var texts = marked.Where(m => !anyStart || m.Start >= 0).Select(m => m.Content.Substring(Math.Max(0, m.Start)))
            .Where(t => t.Trim().Length > 0).ToList();
        var masks = _byPlaceholder.Where(kv => texts.Any(t => t.Contains(kv.Key))).OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new MaskPreviewItem { Placeholder = kv.Key, Category = kv.Key.Substring(1, kv.Key.LastIndexOf('_') - 1), Original = kv.Value }).ToList();
        return new MaskPreview { Texts = texts, Masks = masks };
    }

    private static int AttachmentStart(string content) =>
        AttachmentStarts.Select(s => content.IndexOf(s, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    /// <summary>
    /// Applies the user's edits to text this map produced: listed placeholders show their original again, listed values
    /// become new masks. The audit gets the number of edits only. The result is accepted by CloudRequestGuard.SealMasked.
    /// </summary>
    public IReadOnlyList<ChatMessage> ApplyManualEdits(IReadOnlyList<ChatMessage> masked, IEnumerable<string>? unmask, IEnumerable<string>? addValues)
    {
        var undo = (unmask ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).Where(p => _byPlaceholder.ContainsKey(p)).ToList();
        // A value of invisible spaces only would become an empty pattern that matches between every two characters.
        var add = (addValues ?? Array.Empty<string>()).Select(v => v?.Trim() ?? string.Empty)
            .Where(v => PrivacyText.NormalizeSpaces(v).Trim().Length >= 2 && v.Length <= MaxManualValue && v.IndexOfAny(new[] { '\r', '\n' }) < 0)
            .Distinct(StringComparer.Ordinal).OrderByDescending(v => v.Length).ToList();
        if (undo.Count + add.Count > MaxManualEdits) throw new InvalidOperationException("Too many manual edits.");
        if (undo.Count + add.Count == 0) return masked;
        var changed = new HashSet<string>(StringComparer.Ordinal);
        // Values found in the text before any of them was masked: one inside a longer value (or the same value in
        // another case) is hidden by that one, and is not a mistyped value.
        var found = new HashSet<string>(StringComparer.Ordinal);
        // The user types what they read: case and spacing may differ from the text (#52).
        var patterns = add.ToDictionary(v => v, ManualPattern, StringComparer.Ordinal);
        var output = new List<ChatMessage>();
        foreach (var message in masked)
        {
            string text = message.Content;
            foreach (var placeholder in undo)
                if (text.Contains(placeholder)) { text = text.Replace(placeholder, _byPlaceholder[placeholder]); changed.Add("u\0" + placeholder); }
            var plain = PlainParts(text);
            foreach (var value in add)
                if (plain.Where((_, i) => i % 2 == 0).Any(part => patterns[value].IsMatch(part))) found.Add(value);
            foreach (var value in add)
            {
                // Placeholders already in the text are never cut: only the plain parts are searched.
                var parts = PlainParts(text);
                for (int i = 0; i < parts.Count; i += 2)
                {
                    string part = parts[i];
                    parts[i] = patterns[value].Replace(part, m => ManualPlaceholder(m.Value));
                    if (parts[i] != part) changed.Add("a\0" + value);
                }
                text = string.Concat(parts);
            }
            output.Add(new ChatMessage(message.Role, text));
        }
        // A value the user asked to hide that is nowhere in the text was mistyped: sending would leave the real one visible.
        if (add.Any(v => !found.Contains(v)))
            throw new DataEgressBlockedException(L.T("Un valore aggiunto da mascherare non compare nel testo da inviare, quindi non è stato possibile nasconderlo: nessun dato inviato. Riprova copiandolo dal testo dell'anteprima.", "A value added for masking does not appear in the text to send, so it could not be hidden: no data sent. Try again by copying it from the preview text."));
        // One edit per user choice that changed the text, never the value.
        int edits = changed.Count;
        Audit.Counts.TryGetValue(ManualEditsKey, out int before); Audit.Counts[ManualEditsKey] = checked(before + edits);
        foreach (var message in output) _produced.Add(message);
        return output;
    }

    /// <summary>The text split around its placeholders: plain text at even positions, placeholders at odd ones.</summary>
    private static List<string> PlainParts(string text)
    {
        var parts = new List<string>(); int position = 0;
        foreach (System.Text.RegularExpressions.Match p in Placeholder.Matches(text))
        {
            parts.Add(text.Substring(position, p.Index - position)); parts.Add(p.Value); position = p.Index + p.Length;
        }
        parts.Add(text.Substring(position));
        return parts;
    }

    private static System.Text.RegularExpressions.Regex ManualPattern(string value)
    {
        var words = PrivacyText.NormalizeSpaces(value).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(System.Text.RegularExpressions.Regex.Escape);
        return new System.Text.RegularExpressions.Regex(string.Join(@"[\s  -​  　]+", words),
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    }

    private string ManualPlaceholder(string value)
    {
        string key = ManualCategory + "\0" + value;
        if (_byValue.TryGetValue(key, out var existing)) return existing;
        _counters.TryGetValue(ManualCategory, out int n); string placeholder;
        do { placeholder = $"[{ManualCategory}_{++n}]"; } while (_reserved.Contains(placeholder));
        _counters[ManualCategory] = n; _byValue[key] = placeholder; _byPlaceholder[placeholder] = value;
        return placeholder;
    }
}
