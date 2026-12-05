using System;
using System.Collections.Generic;
using System.IO;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>
/// Names the pane itself writes into a request (#52): people of the emails it read (sender, To, Cc) and the attachment
/// file names before each attachment's text. They become request entities, so they are masked wherever they appear.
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
            yield return new PrivacyEntity { Category = category, Value = person };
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
            yield return new PrivacyEntity { Category = PseudonymizationContext.AttachmentCategory, Value = stem.Length >= 3 ? stem : file };
        }
    }

    private static string SafeExtension(string file)
    {
        int dot = file.LastIndexOf('.');
        if (dot <= 0 || dot == file.Length - 1 || file.Length - dot > 10) return string.Empty;
        for (int i = dot + 1; i < file.Length; i++) if (!char.IsLetterOrDigit(file[i])) return string.Empty;
        return file.Substring(dot);
    }
}
