using System;
using System.Threading;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Logging;

namespace OnlyWorkspace.Outlook.UI;

/// <summary>
/// How a turn that ends without an answer is told apart (#66): a Stop cancels the turn's token, while «Annulla» in the masking
/// preview throws <see cref="MaskPreviewCancelledException"/> with the token still live. Both are the user's choice, so both end
/// with the grey «stream_cancelled» note and an Information log line, never with «Operazione non riuscita» and Riprova.
/// </summary>
internal static class PaneCancellation
{
    public const string Stopped = "Operazione interrotta.";
    public const string PreviewDeclined = "Invio annullato: nessun dato inviato.";
    public const string PreviewDeclinedAfterCloud = "Invio annullato: questa richiesta non è stata inviata.";

    /// <summary>True for a Stop of this turn or for a send declined in the masking preview.</summary>
    public static bool IsStop(OperationCanceledException ex, CancellationToken ct) =>
        ct.IsCancellationRequested || IsPreviewDeclined(ex);

    public static bool IsPreviewDeclined(Exception ex) => ex is MaskPreviewCancelledException;

    /// <summary>
    /// The terminal message of a stopped turn. A declined preview carries <c>previewDeclined</c> so the page can say whether an
    /// earlier request of the same turn already reached the cloud: then it shows <c>afterCloud</c> instead of <c>message</c>.
    /// </summary>
    public static object Terminal(OperationCanceledException ex, string op, string stopped = Stopped,
        string declined = PreviewDeclined, string afterCloud = PreviewDeclinedAfterCloud)
    {
        if (!IsPreviewDeclined(ex)) return new { type = "stream_cancelled", message = stopped };
        OnlyWorkspaceLog.Logger.Information("{Op}: send declined in the masking preview", op);
        return new { type = "stream_cancelled", message = declined, previewDeclined = true, afterCloud };
    }
}
