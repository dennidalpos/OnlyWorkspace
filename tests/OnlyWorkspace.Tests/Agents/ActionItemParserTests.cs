using System;
using OnlyWorkspace.Core.Agents;
using Xunit;

namespace OnlyWorkspace.Tests;

public class ActionItemParserTests
{
    [Theory]
    [InlineData("\"  Porto\\t \\r\\n\"", "Porto")]
    [InlineData("\"   \"", "")]
    [InlineData("null", "")]
    [InlineData("42", "")]
    [InlineData("true", "")]
    [InlineData("[]", "")]
    [InlineData("{}", "")]
    public void ModelTextFields_TrimStringsWithoutConvertingOtherJsonKinds(string value, string expected)
    {
        var item = Assert.Single(ActionItemParser.Parse("{\"items\":[{\"title\":\"  Azione  \",\"location\":" + value + ",\"notes\":" + value + "}]}"));

        Assert.Equal("Azione", item.Title);
        Assert.Equal(expected, item.Location);
        Assert.Equal(expected, item.Notes);
    }

    [Fact]
    public void ParsesTasksAndAppointments_WithDefaults()
    {
        var json = "```json\n{\"items\":[" +
                   "{\"type\":\"task\",\"title\":\"Inviare preventivo\",\"due\":\"2026-10-16\"}," +
                   "{\"type\":\"appointment\",\"title\":\"Call fornitore\",\"start\":\"2026-10-15T10:00\",\"location\":\"Teams\"}," +
                   "{\"type\":\"appointment\",\"title\":\"Fiera\",\"start\":\"2026-11-02\"}]}\n```";
        var items = ActionItemParser.Parse(json);

        Assert.Equal(3, items.Count);
        Assert.Equal(new DateTime(2026, 10, 16), items[0].Due);
        Assert.True(items[1].IsAppointment);
        Assert.Equal(new DateTime(2026, 10, 15, 11, 0, 0), items[1].End);
        Assert.True(items[2].AllDay);
        Assert.Equal(new DateTime(2026, 11, 3), items[2].End);
    }

    [Fact]
    public void AppointmentWithoutStart_BecomesTask_AndInvalidEntriesAreDropped()
    {
        var json = "{\"items\":[{\"type\":\"appointment\",\"title\":\"Riunione da fissare\",\"start\":\"giovedì\"},{\"type\":\"task\",\"title\":\"\"},42]}";
        var items = ActionItemParser.Parse(json);

        var item = Assert.Single(items);
        Assert.False(item.IsAppointment);
        Assert.Null(item.Due);
    }

    [Theory]
    [InlineData("2026-10-13T10:00:00Z")]
    [InlineData("2026-10-13T10:00+02:00")]
    [InlineData("2026-10-13T10:00:00.000Z@2026-10-13T10:00")] // gemini-3.8-flash, 2026-10-10
    public void StartKeepsTheStatedTime_WhateverTheModelAppends(string start)
    {
        var item = Assert.Single(ActionItemParser.Parse("{\"items\":[{\"type\":\"appointment\",\"title\":\"Riunione\",\"start\":\"" + start + "\"}]}"));

        Assert.Equal(new DateTime(2026, 10, 13, 10, 0, 0), item.Start);
        Assert.False(item.AllDay);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nessun json")]
    [InlineData("{\"items\": \"x\"}")]
    [InlineData("{rotto")]
    public void InvalidResponses_AreReportedNotEmpty(string json)
    {
        Assert.Throws<InvalidModelOutputException>(() => ActionItemParser.Parse(json));
    }

    [Fact]
    public void EmptyItemList_IsAValidAnswer()
    {
        Assert.Empty(ActionItemParser.Parse("{\"items\": []}"));
    }

    [Fact]
    public void TruncatedUsage_IsReported()
    {
        ModelOutput.EnsureComplete(null);
        ModelOutput.EnsureComplete(new OnlyWorkspace.Core.Models.LlmCompletion());
        var ex = Assert.Throws<InvalidModelOutputException>(() => ModelOutput.EnsureComplete(new OnlyWorkspace.Core.Models.LlmCompletion { IsTruncated = true }));
        Assert.Equal(ModelOutput.TruncatedMessage, ex.Message);
    }
    [Fact]
    public void MultiDayAllDayAppointment_KeepsItsLastDay_AndShowsIt()
    {
        // #58: «dal 10 al 12» ended at the start of the 12th (end exclusive) and the label showed only the 10th.
        var item = Assert.Single(ActionItemParser.Parse("{\"items\":[{\"type\":\"appointment\",\"title\":\"Fiera\",\"start\":\"2026-12-10\",\"end\":\"2026-12-12\"}]}"));
        Assert.True(item.AllDay);
        Assert.Equal(new DateTime(2026, 12, 13), item.End);
        Assert.Contains("10 dic 2026 – ", item.WhenLabel);
        Assert.Contains("12 dic 2026 (tutto il giorno)", item.WhenLabel);

        var single = Assert.Single(ActionItemParser.Parse("{\"items\":[{\"type\":\"appointment\",\"title\":\"Ferie\",\"start\":\"2026-12-10\",\"end\":\"2026-12-10\"}]}"));
        Assert.Equal(new DateTime(2026, 12, 11), single.End);
        Assert.DoesNotContain("–", single.WhenLabel);
    }
}
