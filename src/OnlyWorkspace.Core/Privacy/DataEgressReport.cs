using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Privacy;

/// <summary>The PC the report describes, read by the caller (registry, environment).</summary>
public sealed class DataEgressWorkstation
{
    public string Machine { get; set; } = string.Empty;
    /// <summary>Windows user who exports the report.</summary>
    public string ExportedBy { get; set; } = string.Empty;
    public string Windows { get; set; } = string.Empty;
    public string ProductVersion { get; set; } = string.Empty;
    public string Outlook { get; set; } = string.Empty;
    public string WebView2 { get; set; } = string.Empty;
    /// <summary>The config.json the report was read from.</summary>
    public string ConfigPath { get; set; } = string.Empty;
    public DateTime GeneratedUtc { get; set; }
}

/// <summary>
/// The data egress notice as a printable A4 page: workstation, AI profiles, authorizations, who enabled the egress,
/// history and the accepted text. Pure HTML with inline CSS and no scripts or external resources.
/// </summary>
public static class DataEgressReport
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public static string Title => L.T("Informativa sull'uscita dei dati — OnlyWorkspace", "Notice on data leaving Outlook — OnlyWorkspace");

    /// <summary>One line of the state: authorized, to renew, or not authorized.</summary>
    public static string State(WorkspaceConfig config, Func<string, string?>? resolveSecret = null)
    {
        var consent = config.DataEgress?.Consent;
        if (consent == null) return L.T("Non autorizzata: nessun dato di Outlook esce verso servizi esterni.", "Not authorized: no Outlook data leaves for external services.");
        if (!DataEgress.Current(consent)) return L.T($"Da rinnovare: accettata su un testo precedente (versione {consent.NoticeVersion}); l'uscita dei dati è bloccata.", $"To renew: accepted on an earlier text (version {consent.NoticeVersion}); data leaving Outlook is blocked.");
        var missing = DataEgress.EgressProfiles(config).Where(p => !DataEgress.HasProfileGrant(config, p, resolveSecret)).Select(p => p.DisplayName.Length == 0 ? p.Id : p.DisplayName).ToList();
        return missing.Count == 0 ? L.T("Autorizzata per tutti i profili configurati.", "Authorized for every configured profile.")
            : L.T("Da autorizzare o rinnovare; invii bloccati per i profili: ", "To authorize or renew; requests blocked for the profiles: ") + string.Join(", ", missing) + ".";
    }

    public static string RenderHtml(WorkspaceConfig config, DataEgressWorkstation workstation,
        IReadOnlyList<PseudonymizationAudit>? pseudonymization = null, Func<string, string?>? resolveSecret = null)
    {
        var consent = config.DataEgress?.Consent;
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"").Append(L.Tag).Append("\"><head><meta charset=\"utf-8\"><title>").Append(E(Title)).Append("</title><style>")
            .Append(Css).Append("</style></head><body>");

        html.Append("<header><div class=\"brand\">OnlyWorkspace</div><h1>").Append(E(DataEgressNotice.Title)).Append("</h1>")
            .Append("<p class=\"state ").Append(consent != null && DataEgress.Current(consent) && DataEgress.Missing(config, resolveSecret).Count == 0 ? "ok" : "warn").Append("\">")
            .Append(E(State(config, resolveSecret))).Append(L.T("</p><p class=\"muted\">Generato il ", "</p><p class=\"muted\">Generated on ")).Append(E(When(workstation.GeneratedUtc)))
            .Append(" da ").Append(E(workstation.ExportedBy)).Append("</p></header>");

        Section(html, L.T("Postazione", "Workstation"), Table(new[]
        {
            Row("Computer", workstation.Machine), Row(L.T("Esportato dall'utente Windows", "Exported by the Windows user"), workstation.ExportedBy), Row("Windows", workstation.Windows),
            Row("OnlyWorkspace", workstation.ProductVersion), Row("Outlook", workstation.Outlook), Row("Runtime WebView2", workstation.WebView2),
            Row(L.T("Configurazione", "Configuration"), workstation.ConfigPath)
        }));

        if (consent != null)
        {
            Section(html, L.T("Autorizzazione tecnica", "Technical authorization"), Table(new[]
            {
                Row(L.T("Registrata il", "Recorded on"), When(consent.AcceptedUtc)), Row(L.T("Utente Windows", "Windows user"), consent.WindowsUser), Row("Computer", consent.Machine),
                Row(L.T("Testo accettato", "Accepted text"), L.T($"versione {consent.NoticeVersion}, SHA-256 {consent.NoticeHash}", $"version {consent.NoticeVersion}, SHA-256 {consent.NoticeHash}"))
            }));
            if (consent.NoticeVersion < 6)
            {
                Section(html, L.T("Dichiarazioni precedenti (storiche)", "Earlier declarations (historical)"), Table(new[]
                {
                    Row(L.T("Responsabile", "Responsible person"), consent.Describe()), Row(L.T("Base giuridica", "Legal basis"), consent.LegalBasis), Row(L.T("Valutazione d'impatto", "Impact assessment"), consent.Dpia)
                }));
            }
            html.Append("<section><h2>Server autorizzati</h2>");
            if (consent.Providers.Count == 0) html.Append(L.T("<p>Nessun server: la configurazione al momento dell'accettazione non inviava dati.</p>", "<p>No server: the configuration at the time of acceptance did not send data.</p>"));
            else
            {
                html.Append("<table class=\"grid\"><thead><tr><th>Server</th><th>Livello massimo</th></tr></thead><tbody>");
                foreach (var p in consent.Providers)
                    html.Append("<tr><td>").Append(E(p.Host)).Append("</td><td>").Append(E(ExposurePolicy.Label(p.Level))).Append("</td></tr>");
                html.Append("</tbody></table>");
            }
            html.Append("</section>");
        }

        html.Append(L.T("<section><h2>Profili IA (modelli coinvolti)</h2><table class=\"grid\"><thead><tr><th>Profilo</th><th>Servizio e modello</th><th>Server</th>", "<section><h2>AI profiles (models involved)</h2><table class=\"grid\"><thead><tr><th>Profile</th><th>Service and model</th><th>Server</th>"))
            .Append(L.T("<th>Destinazione</th><th>Area</th><th>Livello</th><th>Allegati</th><th>Ricerca web</th><th>Uso</th><th>Stato</th></tr></thead><tbody>", "<th>Destination</th><th>Area</th><th>Level</th><th>Attachments</th><th>Web search</th><th>Use</th><th>Status</th></tr></thead><tbody>"));
        foreach (var p in config.Profiles ?? new List<LlmProfileConfig>())
        {
            var uses = new List<string>();
            if (string.Equals(p.Id, config.DefaultProfile, StringComparison.OrdinalIgnoreCase)) uses.Add("predefinito");
            var web = WebSearchAction.All.Where(a => WebSearchAction.Uses(p, a.Key)).Select(a => a.Value).ToList();
            bool allowed = DataEgress.AllowsModel(config, p, resolveSecret) && DataEgress.AllowsWeb(config, p, resolveSecret);
            string server = Uri.TryCreate(p.BaseUrl, UriKind.Absolute, out var url) ? url.Host : p.BaseUrl;
            html.Append("<tr><td>").Append(E(p.DisplayName.Length == 0 ? p.Id : p.DisplayName)).Append("</td><td>")
                .Append(E(ProviderCatalog.Get(p.Type).DisplayName)).Append("<br>").Append(E(p.Model)).Append("</td><td>").Append(E(server))
                .Append("</td><td>").Append(p.IsExternal ? "cloud" : L.T("locale", "local")).Append("</td><td>").Append(E(p.IsExternal ? ServiceRegions.Label(p.ServiceRegion) : "—"))
                .Append("</td><td>").Append(E(p.IsExternal ? ExposurePolicy.Label(p.Exposure) : "—"))
                .Append("</td><td>").Append(p.IsExternal ? YesNo(p.SendsAttachmentText) : L.T("in locale", "local")).Append("</td><td>")
                .Append(E(web.Count == 0 ? "no" : string.Join(", ", web) + (DataEgress.WebHosts(p).Count > 0 ? " (" + string.Join(", ", DataEgress.WebHosts(p)) + ")" : "")))
                .Append("</td><td>").Append(E(uses.Count == 0 ? "—" : string.Join(", ", uses))).Append("</td><td>")
                .Append(allowed ? L.T("utilizzabile", "usable") : L.T("<strong>bloccato</strong> — da autorizzare o rinnovare", "<strong>blocked</strong> — to authorize or renew")).Append("</td></tr>");
        }
        html.Append("</tbody></table></section>");

        var archive = config.Archive ?? new WorkspaceArchiveConfig();
        var archiveRows = new List<string>
        {
            Row(L.T("Archivio locale cifrato", "Encrypted local archive"), archive.Enabled ? L.T("attivo", "on") : L.T("spento", "off")),
            Row(L.T("Testo degli allegati nell'archivio", "Attachment text in the archive"), archive.IndexAttachmentText ? L.T("sì", "yes") : "no"),
        };
        Section(html, L.T("Archivio locale", "Local archive"), Table(archiveRows));

        var history = config.DataEgress?.History ?? new List<DataEgressEvent>();
        if (history.Count > 0)
        {
            html.Append(L.T("<section><h2>Storico delle autorizzazioni</h2><table class=\"grid\"><thead><tr><th>Quando</th><th>Azione</th><th>Responsabile</th>", "<section><h2>Authorization history</h2><table class=\"grid\"><thead><tr><th>When</th><th>Action</th><th>Responsible person</th>"))
                .Append(L.T("<th>Utente e computer</th><th>Versione</th><th>Profili, server e livelli</th></tr></thead><tbody>", "<th>User and computer</th><th>Version</th><th>Profiles, servers and levels</th></tr></thead><tbody>"));
            foreach (var e in history.AsEnumerable().Reverse())
            {
                html.Append("<tr><td>").Append(E(When(e.AtUtc))).Append("</td><td>").Append(E(e.Action)).Append("</td><td>").Append(E(e.Responsible))
                    .Append("</td><td>").Append(E(e.WindowsUser + L.T(" su ", " on ") + e.Machine)).Append("</td><td>").Append(e.NoticeVersion)
                    .Append("</td><td>").Append(E(string.Join(", ", e.Profiles))).Append("<br>")
                    .Append(E(string.Join(", ", e.Levels.Count > 0 ? e.Levels : e.Hosts)));
                if (e.ConfirmedUnspecifiedRegionProfiles is { Count: > 0 })
                    html.Append(L.T("<br>Area non specificata confermata per ", "<br>Unspecified area confirmed for ")).Append(E(string.Join(", ", e.ConfirmedUnspecifiedRegionProfiles)));
                html.Append("</td></tr>");
            }
            html.Append("</tbody></table></section>");
        }

        if (pseudonymization != null)
        {
            html.Append(L.T("<section><h2>Pseudonimizzazione — registro locale degli ultimi 30 giorni</h2>", "<section><h2>Pseudonymization — local log of the last 30 days</h2>"))
                .Append(L.T("<p>Solo metadati: nessun testo originale o mappa dei segnaposto. «Invio avviato» indica un tentativo, non conferma la ricezione del server. I conteggi includono anche richieste fallite.</p>", "<p>Metadata only: no original text or placeholder map. «Request started» marks an attempt, it does not confirm that the server received it. The counts include failed requests too.</p>"));
            if (pseudonymization.Count == 0) html.Append(L.T("<p>Nessuna richiesta registrata.</p>", "<p>No request recorded.</p>"));
            else
            {
                html.Append(L.T("<table class=\"grid\"><thead><tr><th>Data e richiesta</th><th>Esito</th><th>Sostituzioni per categoria</th><th>Revisioni</th></tr></thead><tbody>", "<table class=\"grid\"><thead><tr><th>Date and request</th><th>Outcome</th><th>Replacements by category</th><th>Reviews</th></tr></thead><tbody>"));
                foreach (var record in pseudonymization.OrderByDescending(r => r.Utc))
                    html.Append("<tr><td>").Append(E(When(record.Utc))).Append("<br>").Append(E(record.RequestId))
                        .Append("</td><td>").Append(E(record.Outcome switch
                        {
                            "prepared" => L.T("Preparata", "Prepared"),
                            "dispatching" => L.T("Invio avviato", "Request started"),
                            "completed" => L.T("Completata", "Completed"),
                            "failed" => L.T("Non riuscita", "Failed"),
                            "blocked" => L.T("Bloccata prima dell'invio", "Blocked before sending"),
                            "cancelled" => L.T("Interrotta", "Stopped"),
                            _ => L.T("Esito non disponibile", "Outcome not available")
                        })).Append("</td><td>")
                        .Append(E(string.Join(", ", record.Counts.OrderBy(p => p.Key).Select(p => p.Key + ": " + p.Value))))
                        .Append("</td><td>").Append(E(string.Join(", ", record.Revisions.OrderBy(p => p.Key).Select(p => p.Key + ": " + p.Value))))
                        .Append("</td></tr>");
                html.Append("</tbody></table>");
            }
            html.Append("</section>");
        }
        string text = consent != null && consent.NoticeText.Length > 0 ? consent.NoticeText : DataEgressNotice.Text;
        string version = consent != null && consent.NoticeText.Length > 0
            ? L.T($"Testo accettato, versione {consent.NoticeVersion}, SHA-256 {DataEgressNotice.HashOf(text)}", $"Accepted text, version {consent.NoticeVersion}, SHA-256 {DataEgressNotice.HashOf(text)}")
            : L.T($"Testo corrente, versione {DataEgressNotice.Version}, SHA-256 {DataEgressNotice.Hash}", $"Current text, version {DataEgressNotice.Version}, SHA-256 {DataEgressNotice.Hash}") + (consent == null ? L.T(" (non ancora accettato)", " (not accepted yet)") : "");
        html.Append(L.T("<section class=\"notice\"><h2>Testo dell'informativa</h2><p class=\"muted\">", "<section class=\"notice\"><h2>Text of the notice</h2><p class=\"muted\">")).Append(E(version)).Append("</p>");
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
            html.Append(paragraph.Length == 0 ? "" : paragraph.StartsWith("• ", StringComparison.Ordinal) ? "<p class=\"item\">" + E(paragraph) + "</p>"
                : paragraph.Length < 40 ? "<h3>" + E(paragraph) + "</h3>" : "<p>" + E(paragraph) + "</p>");
        html.Append("</section>");

        html.Append(L.T("<section class=\"sign\"><div><span>Luogo e data</span></div><div><span>Firma del responsabile</span></div></section>", "<section class=\"sign\"><div><span>Place and date</span></div><div><span>Signature of the responsible person</span></div></section>"));
        html.Append(L.T("<footer>Documento generato da OnlyWorkspace sul computer ", "<footer>Document generated by OnlyWorkspace on the computer ")).Append(E(workstation.Machine))
            .Append(L.T(". Non sostituisce la valutazione del titolare né una consulenza legale.</footer></body></html>", ". It does not replace the controller's assessment or legal advice.</footer></body></html>"));
        return html.ToString();
    }

    private const string Css =
        "@page{size:A4;margin:16mm 14mm 18mm}" +
        "*{box-sizing:border-box}body{font-family:'Segoe UI',Arial,sans-serif;font-size:9.5pt;color:#1d1d1f;line-height:1.4;margin:0}" +
        "header{border-bottom:3px solid #1A5FB4;padding-bottom:8px;margin-bottom:12px}" +
        ".brand{color:#1A5FB4;font-weight:600;font-size:10pt;letter-spacing:.04em;text-transform:uppercase}" +
        "h1{font-size:15pt;margin:4px 0 6px}h2{font-size:11.5pt;color:#1A5FB4;margin:16px 0 6px;break-after:avoid}h3{font-size:10pt;margin:10px 0 4px;break-after:avoid}" +
        "p{margin:0 0 6px}.item{padding-left:12px;text-indent:-10px}.muted{color:#5f6368;font-size:8.5pt}" +
        ".state{display:inline-block;padding:3px 8px;border-radius:4px;font-weight:600}.ok{background:#e6f4ea;color:#137333}.warn{background:#fef7e0;color:#8a5300}" +
        "table{width:100%;border-collapse:collapse;margin-bottom:4px}tr{break-inside:avoid}" +
        "table.kv th{width:38%;text-align:left;font-weight:600;color:#3c4043;vertical-align:top;padding:3px 8px 3px 0;border-bottom:1px solid #e0e0e0}" +
        "table.kv td{padding:3px 0;border-bottom:1px solid #e0e0e0;overflow-wrap:anywhere}" +
        "table.grid{font-size:8.3pt}table.grid th{background:#eef3fb;text-align:left;padding:4px;border:1px solid #c9d7ee}" +
        "table.grid td{padding:4px;border:1px solid #dadce0;vertical-align:top;overflow-wrap:break-word}" +
        ".notice{break-before:page}.sign{display:flex;gap:24px;margin-top:28px;break-inside:avoid}" +
        ".sign div{flex:1;border-top:1px solid #5f6368;padding-top:4px;margin-top:40px;color:#5f6368;font-size:8.5pt}" +
        "footer{margin-top:18px;color:#5f6368;font-size:8pt;border-top:1px solid #e0e0e0;padding-top:6px}";

    private static void Section(StringBuilder html, string title, string body) =>
        html.Append("<section><h2>").Append(E(title)).Append("</h2>").Append(body).Append("</section>");

    private static string Table(IEnumerable<string> rows) => "<table class=\"kv\"><tbody>" + string.Concat(rows) + "</tbody></table>";

    private static string Row(string name, string? value) => "<tr><th>" + E(name) + "</th><td>" + E(Blank(value)) + "</td></tr>";

    private static string Blank(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value!;

    private static string YesNo(bool value) => value ? L.T("sì", "yes") : "no";

    private static string When(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm", Italian);

    private static string Day(string date) =>
        DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("dd/MM/yyyy", Italian) : date;

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);
}
