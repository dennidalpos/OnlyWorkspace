using System.Text.Json;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Outlook.UI;

namespace OnlyWorkspace.Tests;

/// <summary>#66: «Annulla» in the masking preview ends the turn like a Stop (grey note), not like a failure with Riprova.</summary>
public sealed class PaneCancellationTests
{
    private static JsonElement Json(object value) => JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement;

    [Fact]
    public void PreviewDecline_IsAStop_EvenWithTheTurnTokenLive()
    {
        using var cts = new CancellationTokenSource();
        Assert.True(PaneCancellation.IsStop(new MaskPreviewCancelledException(), cts.Token));
        Assert.False(PaneCancellation.IsStop(new OperationCanceledException(), cts.Token), "A timeout or a foreign cancel stays a failure.");

        cts.Cancel();
        Assert.True(PaneCancellation.IsStop(new OperationCanceledException(), cts.Token));
    }

    [Fact]
    public void PreviewDecline_EndsWithCancelledNote_AndTheCloudVariant()
    {
        var end = Json(PaneCancellation.Terminal(new MaskPreviewCancelledException(), "Summary"));

        Assert.Equal("stream_cancelled", end.GetProperty("type").GetString());
        Assert.Equal(PaneCancellation.PreviewDeclined, end.GetProperty("message").GetString());
        Assert.True(end.GetProperty("previewDeclined").GetBoolean());
        Assert.Equal(PaneCancellation.PreviewDeclinedAfterCloud, end.GetProperty("afterCloud").GetString());
        Assert.False(end.TryGetProperty("retryable", out _));
    }

    [Fact]
    public void Stop_KeepsItsOwnMessage_WithoutPreviewFields()
    {
        var end = Json(PaneCancellation.Terminal(new OperationCanceledException(), "Summary", "Verifica interrotta."));

        Assert.Equal("stream_cancelled", end.GetProperty("type").GetString());
        Assert.Equal("Verifica interrotta.", end.GetProperty("message").GetString());
        Assert.False(end.TryGetProperty("previewDeclined", out _));
        Assert.False(end.TryGetProperty("afterCloud", out _));
    }

    [Fact]
    public void SecurityCheck_CanWordBothVariants()
    {
        var end = Json(PaneCancellation.Terminal(new MaskPreviewCancelledException(), "Security check",
            declined: "Lettura IA annullata: conservati i controlli locali, nessun dato inviato.",
            afterCloud: "Lettura IA annullata: conservati i controlli locali, questa richiesta non è stata inviata."));

        Assert.StartsWith("Lettura IA annullata", end.GetProperty("message").GetString());
        Assert.EndsWith("non è stata inviata.", end.GetProperty("afterCloud").GetString());
    }
}
