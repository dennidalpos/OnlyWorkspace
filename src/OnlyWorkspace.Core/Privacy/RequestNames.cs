using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>
/// Names the pane itself writes into a request (#52): people of the emails it read (sender, To, Cc) and the attachment
/// file names before each attachment's text. They become request entities. A name of two or more words, or with digits or
/// a capital inside a word, is masked wherever it appears; a single plain word («Mario», «Info», «documento») only in the
/// header lines and attachment markers that carry it, so the same word in the text stays readable (#74).
/// </summary>
public static class RequestNames
{
    /// <summary>«Rossi, Mario» also as «Mario Rossi» and «Rossi Mario»; a file name by its stem, so the extension stays readable.</summary>
    public static IEnumerable<PrivacyEntity> Entities(IEnumerable<string> people, IEnumerable<string> files)
    {
        foreach (var raw in people)
        {
            string person = (raw ?? string.Empty).Trim();
            if (person.Length < 3) continue;
            string category = PrivacyEntityCategory.OfDisplayName(person);
            yield return new PrivacyEntity { Category = category, Value = person, HeaderOnly = !Distinctive(person) };
            int comma = person.IndexOf(',');
            if (comma > 0 && comma < person.Length - 1)
            {
                string last = person.Substring(0, comma).Trim(), first = person.Substring(comma + 1).Trim();
                if (last.Length == 0 || first.Length == 0) continue;
                yield return new PrivacyEntity { Category = category, Value = first + " " + last };
                yield return new PrivacyEntity { Category = category, Value = last + " " + first };
            }
        }
        foreach (var raw in files)
        {
            string file = (raw ?? string.Empty).Trim();
            if (file.Length == 0) continue;
            string extension = SafeExtension(file);
            string stem = file.Substring(0, file.Length - extension.Length).Trim();
            // A stem shorter than three characters would match too much text: the whole name becomes one placeholder.
            string value = stem.Length >= 3 ? stem : file;
            yield return new PrivacyEntity { Category = PseudonymizationContext.AttachmentCategory, Value = value, HeaderOnly = !Distinctive(value) };
        }
    }

    private static readonly char[] WordSeparators = { ' ', '\t', '_', '-', '.', ',', ';', '(', ')', '[', ']', '+', '&', '/' };

    /// <summary>
    /// True for a name unlikely to be a common word: two or more words, a digit, or a capital after a lower-case letter
    /// («OffertaRossi», «McDonald»). A single word in capitals («INFO») is not: the match ignores case.
    /// </summary>
    internal static bool Distinctive(string value)
    {
        if (value.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit)) >= 2) return true;
        if (value.Any(char.IsDigit)) return true;
        for (int i = 1; i < value.Length; i++)
            if (char.IsUpper(value[i]) && char.IsLower(value[i - 1])) return true;
        return false;
    }

    private static string SafeExtension(string file)
    {
        int dot = file.LastIndexOf('.');
        if (dot <= 0 || dot == file.Length - 1 || file.Length - dot > 10) return string.Empty;
        for (int i = dot + 1; i < file.Length; i++) if (!char.IsLetterOrDigit(file[i])) return string.Empty;
        return file.Substring(dot);
    }
}
