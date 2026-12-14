using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

/// <summary>What the coordinator decides about a pane message before and after running it, with no Outlook or WebView2.</summary>
internal static class PaneMessageRules
{
    /// <summary>Actions that read the selected or opened email: without one the pane asks to select it.</summary>
    public static bool NeedsEmail(string? type) =>
        type is "summary" or "email_followup" or "reply" or "security" or "action_items" or "custom_reply";

    public static string NoEmailToast => L.T("Seleziona o apri un'email per questa azione.", "Select or open an email for this action.");

    public static string NoProfileMessage => L.T("Nessun profilo IA configurato o configurazione non valida.", "No AI profile configured or invalid configuration.");

    /// <summary>Result of the connection check shown in the pane («connection_health_result»).</summary>
    public static object ConnectionHealth(bool isHealthy, string? version, int modelsCount, long latencyMs, string? errorMessage) => new
    {
        type = "connection_health_result",
        isHealthy,
        version,
        modelsCount,
        latencyMs,
        errorMessage
    };

    public static object ConnectionFailed(string errorMessage) => new
    {
        type = "connection_health_result",
        isHealthy = false,
        errorMessage
    };
}
