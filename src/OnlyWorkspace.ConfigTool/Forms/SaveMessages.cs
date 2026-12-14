using System;
using System.Collections.Generic;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

/// <summary>What the ConfigTool says about saving and which values its numeric boxes accept, with no control.</summary>
internal static class SaveMessages
{
    public static string ValidationFailed(IEnumerable<string> errors) => L.T("Validazione fallita:\n\n- ", "Validation failed:\n\n- ") + string.Join("\n- ", errors);

    /// <summary>Status after a save: warnings (missing key or model, cards profile gone) belong here, not only in a log.</summary>
    public static (string Text, Tone Tone) Saved(IReadOnlyList<string> warnings, DateTime now)
    {
        if (warnings.Count == 0) return (L.T($"Salvato alle {now:HH:mm}. Le modifiche sono attive per l'Add-in Outlook.", $"Saved at {now:HH:mm}. The changes are active for the Outlook add-in."), Tone.Success);
        string lead = warnings.Count == 1 ? L.T("con un avviso: ", "with a warning: ") : L.T($"con {warnings.Count} avvisi (tutti nel log di Manutenzione e backup): ", $"with {warnings.Count} warnings (all in the Maintenance and backup log): ");
        return (L.T($"Salvato alle {now:HH:mm}, ", $"Saved at {now:HH:mm}, ") + lead + warnings[0], Tone.Warning);
    }

    public static string BlockedUntilNotice(IEnumerable<string> blocked) =>
        L.T("Salvato. Bloccati finché non si accetta l'informativa sull'uscita dei dati (Privacy e dati): ", "Saved. Blocked until the notice on data leaving Outlook is accepted (Privacy and data): ") + string.Join(", ", blocked) + ".";

    public static int MaxSearchItems(int value) => Math.Max(10, Math.Min(200, value));
    public static int RetentionDays(int value) => Math.Max(1, Math.Min(365, value));
    public static int MaxConversations(int value) => Math.Max(10, Math.Min(1000, value));
}
