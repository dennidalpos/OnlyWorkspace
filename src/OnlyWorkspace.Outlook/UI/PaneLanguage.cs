using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace OnlyWorkspace.Outlook.UI;

/// <summary>
/// The pane page in English. TaskPane.html stays the Italian source; TaskPane.en.json maps its visible pieces, each
/// with its delimiters, to English: markup text as &gt;text&lt;, attribute values as ="value" and script string
/// literals with their quotes. Pieces without an entry stay Italian. Applied before the script hash is computed.
/// </summary>
public static class PaneLanguage
{
    private const string ScriptOpen = "<script>";
    private static readonly Regex MarkupPiece = new(">[^<>]+<|=\"[^\"]*\"", RegexOptions.CultureInvariant);

    public static string Localize(string html, IReadOnlyDictionary<string, string> english)
    {
        int body = html.IndexOf("<body", StringComparison.Ordinal);
        int script = html.IndexOf(ScriptOpen, StringComparison.Ordinal);
        if (body < 0 || script < body) throw new InvalidOperationException("The pane page must have a body before its script.");
        int scriptEnd = html.IndexOf("</script>", script, StringComparison.Ordinal);
        if (scriptEnd < 0) throw new InvalidOperationException("The pane page script is not closed.");

        var result = new StringBuilder(html.Length + html.Length / 8);
        result.Append(html, 0, body).Replace("<html lang=\"it\">", "<html lang=\"en\">");
        result.Append(MarkupPiece.Replace(html.Substring(body, script - body), m => english.TryGetValue(m.Value, out var text) ? text : m.Value));
        int start = script + ScriptOpen.Length;
        result.Append(ScriptOpen);
        AppendScript(result, html.Substring(start, scriptEnd - start), english);
        result.Append(html, scriptEnd, html.Length - scriptEnd);
        return result.ToString();
    }

    /// <summary>String literals of the script (comments and regular expressions skipped), as the keys were made.</summary>
    public static IEnumerable<(int Start, int End)> ScriptLiterals(string js)
    {
        int i = 0, n = js.Length;
        char prev = '\0';
        while (i < n)
        {
            char c = js[i];
            if (c == '/' && i + 1 < n && js[i + 1] == '/') { int j = js.IndexOf('\n', i); i = j < 0 ? n : j; continue; }
            if (c == '/' && i + 1 < n && js[i + 1] == '*') { int j = js.IndexOf("*/", i + 2, StringComparison.Ordinal); i = j < 0 ? n : j + 2; continue; }
            if (c is '\'' or '"' or '`')
            {
                int j = i + 1;
                while (j < n && js[j] != c)
                {
                    if (js[j] == '\\') { j += 2; continue; }
                    if (c != '`' && js[j] == '\n') break;
                    j++;
                }
                int end = Math.Min(j + 1, n);
                yield return (i, end);
                i = end; prev = 'x'; continue;
            }
            if (c == '/' && (prev == '\0' || "(,=:[!&|?{};+-*%<>~^".IndexOf(prev) >= 0))
            {
                int j = i + 1;
                bool inClass = false;
                while (j < n)
                {
                    char ch = js[j];
                    if (ch == '\\') { j += 2; continue; }
                    if (ch == '[') inClass = true;
                    else if (ch == ']') inClass = false;
                    else if ((ch == '/' && !inClass) || ch == '\n') break;
                    j++;
                }
                i = j + 1; prev = 'x'; continue;
            }
            if (!char.IsWhiteSpace(c)) prev = c;
            i++;
        }
    }

    private static void AppendScript(StringBuilder result, string js, IReadOnlyDictionary<string, string> english)
    {
        int last = 0;
        foreach (var (start, end) in ScriptLiterals(js))
        {
            string literal = js.Substring(start, end - start);
            string? text = literal == "'it-IT'" ? "'en-GB'" : english.TryGetValue(literal, out var t) ? t : null;
            if (text == null) continue;
            result.Append(js, last, start - last).Append(text);
            last = end;
        }
        result.Append(js, last, js.Length - last);
    }
}
