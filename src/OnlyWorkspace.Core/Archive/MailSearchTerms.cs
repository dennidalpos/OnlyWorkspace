using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OnlyWorkspace.Core.Archive;

/// <summary>Broad local check for a source whose searchable text was indexed only in part.</summary>
public static class MailSearchTerms
{
    private static readonly Regex Term = new("\"([^\"]+)\"", RegexOptions.Compiled);

    public static IReadOnlyList<string> Terms(string question)
    {
        var terms = new List<string>();
        foreach (Match term in Term.Matches(ArchiveText.BuildFtsQuery(question))) terms.Add(term.Groups[1].Value);
        return terms;
    }

    public static bool Matches(string question, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var codes = ArchiveSearchText.Codes(question);
        if (codes.Count == 0) return AnyTerm(Terms(question));
        // As in the archive search (#55): with codes and words, both must be found.
        var found = ArchiveSearchText.Codes(text);
        if (!codes.Exists(code => found.Exists(value => value.IndexOf(code, StringComparison.OrdinalIgnoreCase) >= 0))) return false;
        var words = Terms(ArchiveSearchText.WithoutCodes(question));
        return words.Count == 0 || AnyTerm(words);

        bool AnyTerm(IReadOnlyList<string> terms)
        {
            foreach (var term in terms)
                if (text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
