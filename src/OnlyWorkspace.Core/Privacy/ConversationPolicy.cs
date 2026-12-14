using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>A conversation belongs to one destination and data policy. Unknown history is for reading only.</summary>
public static class ConversationPolicy
{
    public static string ChangedMessage => L.T("La destinazione o i permessi dei dati sono cambiati: il prossimo messaggio apre una nuova conversazione. Lo storico precedente resta consultabile.", "The destination or the data permissions changed: the next message opens a new conversation. The earlier history can still be consulted.");

    public static string Key(LlmProfileConfig profile)
    {
        using var hash = SHA256.Create();
        string endpoint = Uri.TryCreate(profile.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var uri)
            ? uri.AbsoluteUri : profile.BaseUrl;
        return Convert.ToBase64String(hash.ComputeHash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 9,
            profile.Id,
            Type = profile.Type.Trim().ToLowerInvariant(),
            profile.Model,
            profile.EgressAuthorizationKey,
            Endpoint = endpoint,
            Auth = profile.AuthType.ToLowerInvariant(),
            profile.SecretRef,
            profile.UseSystemProxy,
            External = profile.IsExternal,
            profile.Exposure,
            profile.AllowAttachmentUpload,
            Region = profile.IsExternal ? profile.ServiceRegion : ServiceRegion.Unspecified,
            Amounts = profile.IsExternal || profile.PseudonymizeAmounts,
            Dates = profile.IsExternal || profile.PseudonymizeDates,
            PseudonymizationRevision = PseudonymizationCatalog.CurrentRevision,
            profile.LocalRecognition,
            profile.WebSearchEnabled,
            profile.WebSearchSecretRef,
            WebActions = (profile.WebSearchActions ?? new()).Select(a => a.ToLowerInvariant()).Distinct().OrderBy(a => a, StringComparer.Ordinal).ToArray(),
            WebHosts = DataEgress.WebHosts(profile)
        })));
    }

    public static bool Matches(ConversationHistory conversation, LlmProfileConfig profile) =>
        conversation.ProfileId == profile.Id && conversation.PolicyKey == Key(profile);

    public static ConversationHistory Create(LlmProfileConfig profile, string? title = null) =>
        new() { ProfileId = profile.Id, PolicyKey = Key(profile), Title = title ?? L.T("Nuova conversazione", "New conversation") };
}
