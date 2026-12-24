using System.Text.Json;
using OnlyWorkspace.Core.Agents;

namespace OnlyWorkspace.Tests;

public sealed class ExtractionCompletenessTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public void AllValidActionsAndFullTitles_AreKept(int count)
    {
        string title = new string('t', 240);
        var actions = ActionItemParser.Parse(JsonSerializer.Serialize(new { items = Enumerable.Range(1, count).Select(i => new { title = title + i, type = "task" }) }));
        Assert.Equal(count, actions.Count);
        Assert.Equal(title + count, actions[count - 1].Title);
        Assert.False(actions.Diagnostics.IsPartial);
    }

    [Fact]
    public void InvalidEntries_AreCountedWithReasons()
    {
        var actions = ActionItemParser.Parse("{\"items\":[42,{}, {\"title\":\"last\"}]}");
        Assert.Single(actions);
        Assert.Equal(2, actions.Diagnostics.DiscardedCount);
        Assert.Contains("attività senza titolo valido: 1", actions.Diagnostics.Describe());
    }
}
