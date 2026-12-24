using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using OnlyWorkspace.Outlook.UI;
using Xunit;

namespace OnlyWorkspace.Tests;

/// <summary>The English pane is the Italian page with its visible pieces replaced: every entry must still match.</summary>
public sealed class PaneLanguageTests
{
    private static string UiFile(string name) =>
        File.ReadAllText(Path.Combine(TestBuildPaths.RepositoryRoot, "src", "OnlyWorkspace.Outlook", "UI", name));

    private static Dictionary<string, string> English() =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(UiFile("TaskPane.en.json"))!;

    [Fact]
    public void EveryEntry_MatchesAPieceOfThePageWithTheSameDelimiters()
    {
        string html = UiFile("TaskPane.html");
        int script = html.IndexOf("<script>", System.StringComparison.Ordinal);
        string js = html.Substring(script + 8, html.IndexOf("</script>", script, System.StringComparison.Ordinal) - script - 8);
        var literals = new HashSet<string>(PaneLanguage.ScriptLiterals(js).Select(r => js.Substring(r.Start, r.End - r.Start)));
        string markup = html.Substring(0, script);
        foreach (var entry in English())
        {
            Assert.True(entry.Key.Length >= 2 && entry.Value.Length >= 2, entry.Key);
            bool found = entry.Key[0] == '>' ? markup.Contains(entry.Key)
                : entry.Key[0] == '=' ? markup.Contains(entry.Key) || literals.Contains(entry.Key)
                : literals.Contains(entry.Key);
            Assert.True(found, "Stale entry: " + entry.Key);
            Assert.Equal(entry.Key[0], entry.Value[0]);
            Assert.Equal(entry.Key[entry.Key.Length - 1], entry.Value[entry.Value.Length - 1]);
        }
    }

    [Fact]
    public void English_TranslatesThePageAndKeepsOneScript()
    {
        string italian = UiFile("TaskPane.html");
        string english = PaneLanguage.Localize(italian, English());
        Assert.Contains("<html lang=\"en\">", english);
        Assert.Contains(">Summary<", english);
        Assert.Contains("'(no subject)'", english);
        Assert.DoesNotContain("'it-IT'", english);
        Assert.DoesNotContain(">Storico conversazioni<", english);
        // Progress, paging and connection-test pieces built in the script (#8).
        foreach (string piece in new[] { "'remaining '", "' examined'", "' candidates'", "' of '", "' (at '" }) Assert.Contains(piece, english);
        // The script keeps its shape: same number of literals, and the page still passes the policy builder.
        string Js(string h) { int s = h.IndexOf("<script>", System.StringComparison.Ordinal) + 8; return h.Substring(s, h.IndexOf("</script>", s, System.StringComparison.Ordinal) - s); }
        Assert.Equal(PaneLanguage.ScriptLiterals(Js(italian)).Count(), PaneLanguage.ScriptLiterals(Js(english)).Count());
        Assert.Contains("Content-Security-Policy", PageContentSecurity.Apply(english));
        Assert.Equal(Regex.Matches(italian, "<[a-z]").Count, Regex.Matches(english, "<[a-z]").Count);
    }
}
