using OnlyWorkspace.Core.Agents;
using OnlyWorkspace.Core.Models;

namespace OnlyWorkspace.Tests;

/// <summary>
/// The CSV/TSV export of «Tabella dati» (Posta), which took over the cell rules of the removed «Estrai dati»: values come
/// from untrusted emails, so a cell Excel would run as a formula is neutralized, and separators and quotes are quoted.
/// </summary>
public sealed class AnalysisTableTests
{
    private static readonly string[] Headers = { "Campo", "Valore" };

    [Fact]
    public void FormulaLikeValues_AreNeutralized_AmountsAndPhonesAreNot()
    {
        var rows = new[]
        {
            new[] { "Note", "=HYPERLINK(\"http://x\")" },
            new[] { "Rif", "@SUM(A1)" },
            new[] { "Cmd", "-2+cmd|' /C calc'!A0" },
            new[] { "Saldo", "-1.234,50 €" },
            new[] { "Telefono", "+39 02 1234567" }
        };

        var tsv = AnalysisTable.ToDelimited(Headers, rows, '\t', quote: false);
        Assert.Contains("Note\t'=HYPERLINK", tsv);
        Assert.Contains("Rif\t'@SUM(A1)", tsv);
        Assert.Contains("Cmd\t'-2+cmd", tsv);
        Assert.Contains("Saldo\t-1.234,50 €", tsv);
        Assert.Contains("Telefono\t+39 02 1234567", tsv);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", AnalysisTable.ToDelimited(Headers, rows, ';', quote: true));
    }

    [Fact]
    public void Csv_QuotesSeparatorsAndQuotes_TsvFlattensTabsAndLineBreaks()
    {
        var rows = new[] { new[] { "Cavo \"HDMI\"; 2m", "riga\r\nseconda\tcolonna" } };

        Assert.Contains("\"Cavo \"\"HDMI\"\"; 2m\";riga  seconda\tcolonna", AnalysisTable.ToDelimited(Headers, rows, ';', quote: true));
        Assert.Contains("Cavo \"HDMI\"; 2m\triga  seconda colonna", AnalysisTable.ToDelimited(Headers, rows, '\t', quote: false));
    }

    [Fact]
    public void EveryRow_IsKept()
    {
        var rows = Enumerable.Range(1, 201).Select(i => new[] { "row" + i, "=UNTRUSTED()" }).ToList();

        var csv = AnalysisTable.ToDelimited(Headers, rows, ';', quote: true);
        Assert.Contains("row201", csv);
        Assert.Contains("'=UNTRUSTED()", csv);
    }

    [Fact]
    public void EstraiDati_IsGone_AsAnActionAndAsAWebSearchChoice()
    {
        Assert.Null(WebSearchAction.Of("extract_data"));
        Assert.DoesNotContain(WebSearchAction.All, a => a.Key == "extract" || a.Value == "Estrai dati");
    }
}
