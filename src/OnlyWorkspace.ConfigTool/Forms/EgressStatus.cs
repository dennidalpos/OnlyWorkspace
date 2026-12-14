using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Storage;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

/// <summary>What the «Privacy e dati» page says about data leaving the PC: text and tone, with no control.</summary>
internal sealed class EgressStatus
{
    public string Text { get; set; } = string.Empty;
    public Tone Tone { get; set; }
    /// <summary>There is at least one profile that sends data outside: «Leggi e autorizza» makes sense.</summary>
    public bool CanAccept { get; set; }
    /// <summary>A consent exists: «Revoca» makes sense.</summary>
    public bool CanRevoke { get; set; }

    private static readonly CultureInfo Italian = L.Culture;

    public static EgressStatus Build(WorkspaceConfig config, Func<string, string?> resolveSecret)
    {
        static string When(DateTime utc) => utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Italian);

        var consent = config.DataEgress?.Consent;
        var hosts = DataEgress.Hosts(config);
        var missing = DataEgress.Missing(config, resolveSecret);
        var lines = new List<string>();
        Tone tone;
        if (consent == null)
        {
            lines.Add(L.T("Non accettata: profili cloud e ricerca web esterna sono bloccati.", "Not accepted: cloud profiles and external web search are blocked."));
            lines.Add(hosts.Count == 0 ? L.T("La configurazione attuale non invia dati a server esterni.", "The current configuration sends no data to external servers.") : L.T("Server configurati: ", "Configured servers: ") + string.Join(", ", hosts) + ".");
            tone = hosts.Count == 0 ? Tone.Muted : Tone.Warning;
        }
        else
        {
            lines.Add(L.T($"Autorizzazione tecnica; ", $"Technical authorization; ") +
                L.T($"registrata il {When(consent.AcceptedUtc)} dall'utente {consent.WindowsUser} su {consent.Machine}.", $"recorded on {When(consent.AcceptedUtc)} by the user {consent.WindowsUser} on {consent.Machine}."));
            lines.Add(L.T("Destinazioni autorizzate: ", "Authorized destinations: ") + (consent.Providers.Count == 0 ? "nessuno"
                : string.Join(", ", consent.Providers.Select(p => L.T($"{p.Host} fino a «{ExposurePolicy.Label(p.Level)}»", $"{p.Host} up to «{ExposurePolicy.Label(p.Level)}»")))) + ".");
            if (!DataEgress.Current(consent))
            {
                lines.Add(L.T($"Da rinnovare: il testo dell'informativa è cambiato (versione {DataEgressNotice.Version}). Fino ad allora l'uscita dei dati è bloccata.", $"To renew: the text of the notice changed (version {DataEgressNotice.Version}). Until then data leaving Outlook is blocked."));
                tone = Tone.Warning;
            }
            else if (missing.Count > 0)
            {
                lines.Add(L.T("Server da autorizzare (servizio, livello, permessi o chiavi mai autorizzati): ", "Servers to authorize (service, level, permissions or keys never authorized): ") + string.Join(", ", missing) + ".");
                tone = Tone.Warning;
            }
            else tone = Tone.Success;
        }
        var history = config.DataEgress?.History ?? new List<DataEgressEvent>();
        var egressProfiles = DataEgress.EgressProfiles(config).ToList();
        // One line per service: the authorization covers every profile and model of the service with the same permissions.
        foreach (var service in DataEgress.ByService(egressProfiles))
        {
            var blocked = service.Where(p => !DataEgress.HasProfileGrant(config, p, resolveSecret)).Select(DataEgress.Name).ToList();
            string names = string.Join(", ", service.Select(DataEgress.Name));
            lines.Add($"• {DataEgress.Endpoint(service.First().BaseUrl)} ({names}): " + (blocked.Count == 0 ? L.T("autorizzato", "authorized")
                : L.T("invii bloccati per ", "requests blocked for ") + string.Join(", ", blocked) + L.T(", permessi o chiavi mai autorizzati", ", permissions or keys never authorized")));
        }
        if (history.Count > 0)
        {
            lines.Add(L.T("Storico:", "History:"));
            lines.AddRange(history.AsEnumerable().Reverse().Take(5).Select(e => $"• {When(e.AtUtc)} {e.Action}: {e.Responsible} (utente {e.WindowsUser})"));
        }
        return new EgressStatus
        {
            Text = string.Join("\r\n", lines),
            Tone = tone,
            CanAccept = egressProfiles.Any(),
            CanRevoke = consent != null
        };
    }
}
