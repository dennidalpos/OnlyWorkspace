using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OnlyWorkspace.ConfigTool.Services;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Infrastructure.Llm;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

/// <summary>
/// First setup of the PC: AI model, archive permission, start with Windows and add-in state.
/// It edits copies; MainConfigForm applies the result and saves it through the usual validation and UAC path.
/// </summary>
public sealed class SetupWizardForm : Form
{

    private readonly List<Control> _steps = new();
    private readonly string[] _titles = { L.T("Cosa fa OnlyWorkspace", "What OnlyWorkspace does"), L.T("Modello IA", "AI model"), L.T("Archivio delle email", "Email archive"), L.T("Avvio e Outlook", "Start and Outlook"), L.T("Riepilogo", "Summary") };
    private int _step;

    private readonly SelectableLabel _lblHeader = Ui.SetFont(new SelectableLabel { Dock = DockStyle.Top, Height = 34 }, 12F, family: "Segoe UI Semibold");
    private readonly FlatButton _btnBack = Metrics.DialogButton(new FlatButton { Text = L.T("Indietro", "Back") });
    private readonly FlatButton _btnNext = Metrics.DialogButton(new FlatButton { Text = L.T("Avanti", "Next"), Kind = ButtonKind.Primary });
    private readonly FlatButton _btnCancel = Metrics.DialogButton(new FlatButton { Text = L.T("Chiudi senza applicare", "Close without applying") });

    private readonly ThemedComboBox _cmbProvider = new() { Width = 420 };
    private readonly ThemedComboBox _cmbPreset = new() { Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
    private Control _presetRow = null!;
    private readonly SelectableLabel _lblLocalAi = new() { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthDialog, 0), Visible = false, Margin = new Padding(0, 0, 0, 8) };
    private readonly ThemedTextBox _txtEndpoint = new() { Width = 420 };
    private readonly ThemedTextBox _txtModel = new() { Width = 260 };
    private readonly FlatButton _btnDetect = Metrics.CompactButton(new FlatButton { Text = DetectText });
    private readonly ThemedTextBox _txtKey = new() { Width = 420, UseSystemPasswordChar = true };
    private readonly SelectableLabel _lblKey = new() { Text = L.T("Chiave API:", "API key:"), AutoSize = true };
    private readonly SelectableLabel _lblTest = new() { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthDialog, 0) };
    private readonly SelectableLabel _lblModelNote = new() { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthDialog, 0) };
    private readonly ThemedCheckBox _chkArchive = new() { Text = L.T("Consenti l'archivio locale delle email su questo PC", "Allow the local email archive on this PC"), AutoSize = true, Checked = true };
    private readonly ThemedCheckBox _chkAttachments = new() { Text = L.T("Conserva e rendi cercabile il testo degli allegati leggibili", "Keep the text of readable attachments and make it searchable"), AutoSize = true, Checked = true };
    private readonly ThemedCheckBox _chkAutostart = new() { Text = L.T("Avvia OnlyWorkspace all'accesso a Windows (consigliato)", "Start OnlyWorkspace when signing in to Windows (recommended)"), AutoSize = true, Checked = true };
    private readonly SelectableLabel _lblAddin = new() { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthDialog, 0) };
    private readonly SelectableLabel _lblOutlook = new() { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthDialog, 0), Margin = new Padding(0, 12, 0, 0) };
    private readonly FlatButton _btnRepair = Metrics.CommandButton(new FlatButton { Text = L.T("Ripara add-in", "Repair add-in") });
    private readonly SelectableLabel _lblSummary = new() { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthDialog, 0) };
    private readonly ToolTip _tips = new() { AutoPopDelay = 20000, InitialDelay = 400, ReshowDelay = 100 };

    private InteractiveRequest? _connectionCheck;

    private static string DetectText => L.T("Scegli modello…", "Choose model…");

    /// <summary>Source of the «Profilo Outlook» line; tests replace the registry.</summary>
    internal Func<OutlookProfiles> ReadOutlookProfiles = () => OutlookProfiles.Read();
    /// <summary>Client of the model list; tests replace the service.</summary>
    internal Func<LlmProfileConfig, string?, OnlyWorkspace.Core.Interfaces.ILlmClient>? ClientFactory;
    /// <summary>True when an Ollama answers on this PC's loopback; tests replace the probe.</summary>
    internal Func<CancellationToken, Task<bool>> LocalAiProbe = LoopbackOllamaAnswersAsync;

    public LlmProfileConfig Profile { get; }
    public string? Secret { get; private set; }
    /// <summary>Chosen in the last step; the host applies it once the configuration is saved.</summary>
    public bool RunAtStartup => _chkAutostart.Checked;
    public bool ArchiveEnabled => _chkArchive.Checked;
    public bool IndexAttachments => _chkAttachments.Checked;

    public SetupWizardForm(LlmProfileConfig profile, string? secret, bool archiveEnabled, bool indexAttachments)
    {
        Profile = Copy(profile);
        ProviderCompatibility.Normalize(Profile);
        Secret = secret;
        Text = L.T("Configurazione guidata di OnlyWorkspace", "OnlyWorkspace guided setup");
        Font = new Font("Segoe UI", 9F);
        ClientSize = new Size(640, 470);
        MinimumSize = Metrics.WizardWindowMin;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        Icon = AppIconHelper.GetAppIcon();

        _steps.Add(Page(
            Note(L.T("Aggiunge a Outlook classico la scheda OnlyWorkspace e un riquadro laterale con sintesi, bozze, verifica di sicurezza e ricerca.", "Adds to classic Outlook the OnlyWorkspace tab and a side pane with summaries, drafts, security check and search."),
                L.T("OnlyWorkspace aggiunge a Outlook classico una scheda e un riquadro laterale: sintesi, bozze di risposta, verifica di sicurezza, attività e appuntamenti, estrazione di dati, ricerca e analisi della posta con un modello IA.", "OnlyWorkspace adds to classic Outlook a tab and a side pane: summaries, reply drafts, security check, tasks and appointments, data extraction, mail search and analysis with an AI model.")),
            Note(L.T("Le bozze si aprono in Outlook da rivedere: non viene inviata nessuna email da sola.", "Drafts open in Outlook to be reviewed: no email is ever sent by itself."),
                L.T("Le bozze si aprono in Outlook da rivedere: OnlyWorkspace non invia email. I profili IA e Web Search determinano quali dati possono uscire dal PC; gli invii esterni richiedono l'informativa accettata in Privacy e dati.", "Drafts open in Outlook to be reviewed: OnlyWorkspace does not send emails. The AI profiles and Web Search decide which data can leave the PC; external requests need the notice accepted in Privacy and data.")),
            Note(L.T("Imposta modello IA, archivio e avvio automatico; ogni scelta si cambia poi nella Configurazione.", "Sets AI model, archive and automatic start; each choice can be changed later in the Configuration."),
                L.T("Imposta per tutti gli utenti del PC il modello IA e l'autorizzazione dell'archivio (%ProgramData%\\OnlyWorkspace\\config.json e secrets.bin, chiavi cifrate; il salvataggio può chiedere l'autorizzazione di amministratore) e, per l'utente corrente, avvio automatico e caricamento dell'add-in. Ogni scelta si cambia poi nella Configurazione.", "Sets for every user of the PC the AI model and the archive authorization (%ProgramData%\\OnlyWorkspace\\config.json and secrets.bin, encrypted keys; saving may ask for administrator authorization) and, for the current user, automatic start and add-in loading. Each choice can be changed later in the Configuration."))));

        _cmbProvider.Items.AddRange(ProviderCatalog.All.Cast<object>().ToArray());
        _cmbProvider.SelectedItem = ProviderCatalog.Get(Profile.Type);
        _cmbProvider.SelectedIndexChanged += (_, _) => { _connectionCheck?.Cancel(); OnProviderChanged(); };
        foreach (var field in new Control[] { _txtEndpoint, _txtModel, _txtKey })
            field.TextChanged += (_, _) => _connectionCheck?.Cancel();
        FormClosed += (_, _) => _connectionCheck?.Cancel();
        _txtEndpoint.Text = Profile.BaseUrl;
        _txtModel.Text = Profile.Model;
        _txtKey.Text = secret ?? string.Empty;
        var test = Metrics.CommandButton(new FlatButton { Text = L.T("Verifica connessione", "Check connection") });
        test.Click += async (_, _) => await TestAsync(test);
        _btnDetect.Click += async (_, _) => await DetectAsync();
        var model = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        _btnDetect.Margin = new Padding(6, 0, 0, 0);
        model.Controls.Add(new InputFrame(_txtModel));
        model.Controls.Add(_btnDetect);
        // The key comes before the model: a cloud service lists its models only to a valid key.
        _cmbPreset.Items.Add(PresetNone);
        _cmbPreset.Items.AddRange(CloudProviderPresets.All.Cast<object>().ToArray());
        _cmbPreset.SelectedItem = CloudProviderPresets.Match(Profile.BaseUrl) ?? (object)PresetNone;
        _cmbPreset.SelectedIndexChanged += (_, _) => OnPresetChanged();
        _presetRow = Row(L.T("Preset cloud:", "Cloud preset:"), _cmbPreset);
        _steps.Add(Page(
            _lblLocalAi,
            Row(L.T("Servizio:", "Service:"), _cmbProvider),
            _presetRow,
            Row(L.T("Indirizzo (endpoint):", "Address (endpoint):"), new InputFrame(_txtEndpoint)),
            Row(_lblKey, new InputFrame(_txtKey)),
            Row(L.T("Modello:", "Model:"), model),
            test, _lblTest, _lblModelNote));

        _chkArchive.CheckedChanged += (_, _) => _chkAttachments.Enabled = _chkArchive.Checked;
        _chkArchive.Checked = archiveEnabled;
        _chkAttachments.Checked = indexAttachments;
        _steps.Add(Page(
            Note(L.T("Rende cercabile la posta delle cassette consentite, anche a Outlook chiuso.", "Makes the mail of the allowed mailboxes searchable, even with Outlook closed."),
                L.T("L'archivio rende cercabile la posta delle cassette consentite, anche a Outlook chiuso, e alimenta Ricostruisci la pratica.", "The archive makes the mail of the allowed mailboxes searchable, even with Outlook closed, and feeds Rebuild the case.")),
            _chkArchive, _chkAttachments,
            Note(L.T("Il database è cifrato e resta su questo PC; i file allegati originali non vengono archiviati.", "The database is encrypted and stays on this PC; the original attached files are not archived."),
                L.T("Il database cifrato in %LOCALAPPDATA%\\OnlyWorkspace\\archive conserva intestazioni, corpo integrale acquisito e, se abilitato, testo degli allegati leggibili; la ricerca usa tutto il testo, l'anteprima i primi 255 caratteri. I file allegati originali non vengono archiviati.", "The encrypted database in %LOCALAPPDATA%\\OnlyWorkspace\\archive keeps headers, the full acquired body and, if enabled, the text of readable attachments; search uses the whole text, the preview the first 255 characters. The original attached files are not archived.")),
            Note(L.T("Raccolta e ricerca sono locali e non usano modelli IA.", "Collection and search are local and use no AI models."),
                L.T("La raccolta e la ricerca sono locali e non usano modelli IA. Le azioni di analisi seguono il livello di esposizione del profilo e l'informativa accettata.", "Collection and search are local and use no AI models. Analysis actions follow the profile's exposure level and the accepted notice.")),
            Note(L.T("Vale per ogni utente su tutte le cassette aperte; ognuno può restringerlo in Configurazione.", "Applies to every user on every open mailbox; each user can narrow it in the Configuration."),
                L.T("Si attiva per ogni utente su tutte le cassette aperte, anche quelle aggiunte dopo; si restringe o si spegne in Configurazione → Archivio email → Le mie cassette. La raccolta richiede Outlook aperto e PC inattivo.", "It turns on for every user on every open mailbox, those added later too; it can be narrowed or turned off in Configuration → Email archive → My mailboxes. Collection needs Outlook open and the PC idle."))));

        _chkAutostart.Checked = true;
        _btnRepair.Click += (_, _) => RepairAddin();
        _steps.Add(Page(
            _chkAutostart,
            Note(L.T("All'accesso parte l'icona nell'area di notifica, che ospita l'archivio e gli avvisi di spazio.", "At sign-in the notification area icon starts, which hosts the archive and the space warnings."),
                L.T("All'accesso parte l'icona nell'area di notifica: ospita il motore dell'archivio, la ricerca a Outlook chiuso e gli avvisi di spazio. Scrive OnlyWorkspaceTray in HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run (solo utente corrente).", "At sign-in the notification area icon starts: it hosts the archive engine, search with Outlook closed and the space warnings. Writes OnlyWorkspaceTray in HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run (current user only).")),
            Ui.SetFont(new SelectableLabel { Text = "Add-in in Outlook", AutoSize = true, Margin = new Padding(0, 12, 0, 2) }, 9F, family: "Segoe UI Semibold"),
            _lblAddin, _btnRepair, _lblOutlook));

        _steps.Add(Page(_lblSummary));

        foreach (var (control, tip) in new (Control, string)[]
        {
            (_cmbPreset, L.T("Compila l'indirizzo di un servizio compatibile OpenAI con dati dichiarati nell'UE dal fornitore (non è un'attestazione di conformità) e segna il profilo come cloud. Non invia nulla: i dati escono solo dopo lo sblocco nell'informativa (Privacy).", "Fills in the address of an OpenAI compatible service with data declared in the EU by the supplier (not an attestation of compliance) and marks the profile as cloud. Sends nothing: data leaves only after unlocking in the notice (Privacy).")),
            (_cmbProvider, L.T("Sceglie il servizio IA; la destinazione dipende anche dall'indirizzo configurato. Su loopback e senza Web Search il testo resta su questo PC. Gli invii esterni richiedono l'informativa accettata in Privacy e dati. La scelta si applica al salvataggio.", "Chooses the AI service; the destination also depends on the configured address. On loopback and without Web Search the text stays on this PC. External requests need the notice accepted in Privacy and data. The choice applies when saving.")),
            (_txtEndpoint, L.T("Indirizzo a cui il modello riceve il testo. Per Ollama su questo PC è http://127.0.0.1:11434 (loopback); un indirizzo esterno richiede l'informativa accettata. Si applica al salvataggio.", "Address where the model receives the text. For Ollama on this PC it is http://127.0.0.1:11434 (loopback); an external address needs the accepted notice. Applies when saving.")),
            (_txtModel, L.T("Nome del modello da usare, come lo chiama il servizio (per esempio qwen3.5:9b). «Scegli modello…» lo fa scegliere dall'elenco del servizio. Si può cambiare dopo in Profili IA.", "Name of the model to use, as the service calls it (for example qwen3.5:9b). «Choose model…» lets you choose it from the service's list. It can be changed later in AI profiles.")),
            (_btnDetect, L.T("Chiede al servizio, con indirizzo e chiave inseriti, l'elenco dei modelli disponibili e te li fa scegliere. Invia la chiave al servizio all'indirizzo scelto, anche prima dell'informativa; non invia dati di Outlook.", "Asks the service, with the address and key entered, for the list of available models and lets you choose. Sends the key to the service at the chosen address, even before the notice; sends no Outlook data.")),
            (_txtKey, L.T("Chiave fornita dal servizio cloud. Viene salvata cifrata su questo PC (secrets.bin), mai in chiaro. «Verifica connessione» e «Scegli modello…» la inviano al servizio all'indirizzo scelto.", "Key provided by the cloud service. It is saved encrypted on this PC (secrets.bin), never in clear. «Check connection» and «Choose model…» send it to the service at the chosen address.")),
            (test, L.T("Prova indirizzo, chiave e modello con una richiesta di prova, senza dati di Outlook. Invia la chiave al servizio all'indirizzo scelto, anche prima dell'informativa. Senza modello mostra l'elenco da cui sceglierlo.", "Tests address, key and model with a test request, with no Outlook data. Sends the key to the service at the chosen address, even before the notice. Without a model it shows the list to choose from.")),
            (_chkArchive, L.T("Consente a ogni utente di conservare intestazioni e corpo integrale acquisito nel proprio archivio cifrato, cercabile anche a Outlook chiuso. Richiede Applica e salva, con eventuale UAC.", "Lets every user keep headers and the full acquired body in their own encrypted archive, searchable even with Outlook closed. Needs Apply and save, with UAC if required.")),
            (_chkAttachments, L.T("Conserva nell'archivio cifrato il testo degli allegati leggibili (PDF, Office, testo) per cercarlo; i file originali non vengono archiviati. Non autorizza da solo invii cloud. Richiede Applica e salva, con eventuale UAC.", "Keeps in the encrypted archive the text of readable attachments (PDF, Office, text) to search it; the original files are not archived. It does not by itself authorize cloud requests. Needs Apply and save, with UAC if required.")),
            (_chkAutostart, L.T("All'accesso a Windows parte l'icona OnlyWorkspace nell'area di notifica, necessaria all'archivio. Vale solo per il tuo utente.", "At Windows sign-in the OnlyWorkspace icon starts in the notification area, needed by the archive. Applies only to your user.")),
            (_btnRepair, L.T("Se Outlook ha disattivato l'add-in, lo riattiva per il tuo utente e chiede a Outlook di non disattivarlo più. Poi riavvia Outlook.", "If Outlook turned the add-in off, turns it on again for your user and asks Outlook not to turn it off again. Then restart Outlook.")),
            (_btnBack, L.T("Torna al passo precedente senza perdere le scelte.", "Goes back to the previous step without losing the choices.")),
            (_btnNext, L.T("Passa al passo successivo; all'ultimo applica le scelte e le salva.", "Goes to the next step; at the last one applies the choices and saves them.")),
            (_btnCancel, L.T("Chiude la procedura senza cambiare nulla.", "Closes the wizard without changing anything."))
        })
            _tips.SetToolTip(control, tip);

        var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 6, 20, 6) };
        foreach (var step in _steps) { step.Dock = DockStyle.Fill; step.Visible = false; host.Controls.Add(step); }
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12), WrapContents = false };
        footer.Controls.AddRange(new Control[] { _btnNext, _btnBack, _btnCancel });
        // Laid out right to left: Tab follows the reading order instead.
        _btnCancel.TabIndex = 0;
        _btnBack.TabIndex = 1;
        _btnNext.TabIndex = 2;
        _btnNext.Margin = _btnBack.Margin = new Padding(8, 0, 0, 0);
        _btnBack.Click += (_, _) => ShowStep(_step - 1);
        _btnNext.Click += (_, _) => Next();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _lblHeader.Padding = new Padding(20, 10, 20, 0);
        Controls.Add(host);
        Controls.Add(_lblHeader);
        Controls.Add(footer);
        CancelButton = _btnCancel;

        Ui.ScaleFromDesignDpi(this);
        DisabledControlTips.Attach(this, _tips);
        Shown += (_, _) => { Theme.Apply(this); Theme.ApplyWindowChrome(this); _ = ProbeLocalAiAsync(); };
        BackColor = Theme.Colors.Window;
        ForeColor = Theme.Colors.Text;
        OnProviderChanged(keepValues: true);
        RefreshAddinState();
        ShowStep(0);
    }

    private static LlmProfileConfig Copy(LlmProfileConfig p) =>
        System.Text.Json.JsonSerializer.Deserialize<LlmProfileConfig>(System.Text.Json.JsonSerializer.Serialize(p))!;

    /// <summary>A visible one-line summary with a «?» that opens the full text.</summary>
    private Control Note(string lead, string detail)
    {
        string title = lead.TrimEnd('.');
        var button = ContextHelp.Button(this, title, () => detail, _tips);
        button.AccessibleDescription = detail;
        var label = new SelectableLabel { Text = lead, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) };
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 0, 0, 6), Tag = label };
        row.Controls.Add(label);
        row.Controls.Add(button);
        return row;
    }

    private static Control Row(string label, Control field) => Row(new SelectableLabel { Text = label, AutoSize = true }, field);

    private static Control Row(Label label, Control field)
    {
        var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150F));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        label.Anchor = AnchorStyles.Left;
        row.Controls.Add(label, 0, 0);
        row.Controls.Add(field, 1, 0);
        return row;
    }

    private static Control Page(params Control[] controls)
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        page.Controls.AddRange(controls);
        page.Layout += (_, _) =>
        {
            // Wrap informative text at the available width, including when a vertical scrollbar appears.
            int width = Math.Max(1, page.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            foreach (Control control in page.Controls)
                if (control.Tag is Label lead && control.Controls.Count == 2)
                {
                    // A note row: the summary wraps, the «?» keeps its place beside it.
                    var button = control.Controls[1];
                    int room = Math.Max(1, width - control.Margin.Horizontal - button.Width - button.Margin.Horizontal - lead.Margin.Horizontal);
                    var maximum = new Size(room, 0);
                    if (lead.MaximumSize != maximum) lead.MaximumSize = maximum;
                }
                else if (control is Label || control is CheckBox)
                {
                    var maximum = new Size(Math.Max(1, width - control.Margin.Horizontal), 0);
                    if (control.MaximumSize != maximum) control.MaximumSize = maximum;
                }
        };
        return page;
    }

    private const string PresetNone = "(indirizzo manuale)";

    private static async Task<bool> LoopbackOllamaAnswersAsync(CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
            using var response = await http.GetAsync(ProviderCatalog.Get(ProviderCatalog.Ollama).DefaultBaseUrl + "/api/tags", ct).ConfigureAwait(true);
            return response.IsSuccessStatusCode;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Without a local Ollama the wizard points at the cloud presets; it sends nothing and changes nothing.</summary>
    private async Task ProbeLocalAiAsync()
    {
        bool local = await LocalAiProbe(CancellationToken.None).ConfigureAwait(true);
        if (IsDisposed) return;
        _lblLocalAi.Text = local ? string.Empty
            : L.T("Nessuna IA locale (Ollama) rilevata su questo PC. Per usare un servizio cloud scegli «Compatibile OpenAI» e un preset: prima i servizi con dati dichiarati nell'UE. Nulla viene inviato prima dello sblocco nell'informativa (Privacy).", "No local AI (Ollama) detected on this PC. To use a cloud service choose «OpenAI compatible» and a preset: services with data declared in the EU first. Nothing is sent before unlocking in the notice (Privacy).");
        _lblLocalAi.Visible = !local;
    }

    private void OnPresetChanged()
    {
        if (_cmbPreset.SelectedItem is CloudProviderPreset preset)
        {
            _txtEndpoint.Text = preset.BaseUrl;
            _lblTest.Text = string.Empty;
        }
        OnProviderChanged(keepValues: true);
    }

    private ProviderCapabilities Caps => _cmbProvider.SelectedItem as ProviderCapabilities ?? ProviderCatalog.All[0];

    private void OnProviderChanged(bool keepValues = false)
    {
        var caps = Caps;
        if (!keepValues)
        {
            _cmbPreset.SelectedItem = PresetNone;
            _txtEndpoint.Text = caps.DefaultBaseUrl;
            _txtModel.Text = caps.DefaultModel;
            _lblTest.Text = string.Empty;
        }
        bool needsKey = caps.RequiresSecret;
        _lblKey.Text = needsKey ? L.T("Chiave API:", "API key:") : L.T("Token (facoltativo):", "Token (optional):");
        _lblModelNote.Text = caps.IsExternal
            ? L.T("Cloud: le azioni IA inviano dati al servizio configurato, entro il livello di esposizione del profilo (parte da «1 · Minimo»: fatti locali con segnaposto). Puoi salvare il profilo cloud come predefinito; gli invii di posta restano bloccati fino all'autorizzazione in Privacy e dati. «Verifica connessione» e «Scegli modello…» invece inviano subito la chiave a questo servizio, senza dati di Outlook. La chiave è salvata cifrata in secrets.bin.", "Cloud: AI actions send data to the configured service, within the profile's exposure level (it starts from «1 · Minimal»: local facts with placeholders). You can save the cloud profile as default; mail requests stay blocked until authorized in Privacy and data. «Check connection» and «Choose model…» instead send the key to this service at once, with no Outlook data. The key is saved encrypted in secrets.bin.")
            : L.T("Il modello usa il server indicato. Su loopback (questo PC), senza Web Search, il testo resta sul PC. Un indirizzo esterno o Web Search possono inviare dati fuori dal PC e richiedono l'informativa accettata in Privacy e dati. Il servizio locale e il modello vanno installati a parte.", "The model uses the stated server. On loopback (this PC), without Web Search, the text stays on the PC. An external address or Web Search can send data outside the PC and need the notice accepted in Privacy and data. The local service and the model are installed separately.");
        _presetRow.Visible = caps.Type == ProviderCatalog.OpenAICompatible;
        if (caps.Type == ProviderCatalog.OpenAICompatible && _cmbPreset.SelectedItem is CloudProviderPreset chosen)
            _lblModelNote.Text = L.T($"{chosen.Name}: {chosen.RegionLabel} secondo il fornitore (non è un'attestazione di conformità); le azioni IA inviano dati a questo servizio entro il livello di esposizione del profilo. Documentazione: {chosen.DocsUrl}. ", $"{chosen.Name}: {chosen.RegionLabel} according to the supplier (not an attestation of compliance); AI actions send data to this service within the profile's exposure level. Documentation: {chosen.DocsUrl}. ") + _lblModelNote.Text;
        if (caps.Type == ProviderCatalog.OpenAICompatible)
            _lblModelNote.Text = L.T("Inserisci indirizzo e modello del servizio compatibile OpenAI. Ricerca web e lettura delle capacità specifiche non sono disponibili. ", "Enter address and model of the OpenAI compatible service. Web search and reading specific capabilities are not available. ") + _lblModelNote.Text;
        if (!caps.LiveProven)
            _lblModelNote.Text = ProviderCapabilities.UntestedNote + " " + _lblModelNote.Text;
    }

    private LlmProfileConfig Edited()
    {
        var caps = Caps;
        var p = Copy(Profile);
        bool switched = p.Type != caps.Type;
        p.Type = caps.Type;
        p.BaseUrl = _txtEndpoint.Text.Trim();
        p.Model = _txtModel.Text.Trim();
        p.External = caps.IsExternal || (!switched && p.External) || (caps.Type == ProviderCatalog.OpenAICompatible && _cmbPreset.SelectedItem is CloudProviderPreset);
        if (!caps.AuthTypes.Contains(p.AuthType)) p.AuthType = caps.AuthTypes[0];
        if (caps.AuthTypes.Contains("bearer") && p.AuthType == "none" && !string.IsNullOrWhiteSpace(_txtKey.Text)) p.AuthType = "bearer";
        if (switched)
        {
            p.DisplayName = caps.DisplayName;
            p.WebSearchEnabled = false;
            p.AllowAttachmentUpload = false;
        }
        return p;
    }

    private string? TypedSecret => string.IsNullOrWhiteSpace(_txtKey.Text) ? null : _txtKey.Text.Trim();

    private async System.Threading.Tasks.Task TestAsync(Button button)
    {
        if (_connectionCheck != null) { _connectionCheck.Cancel(); return; }
        var p = Edited();
        using var run = new InteractiveRequest();
        _connectionCheck = run;
        string label = button.Text;
        button.Text = L.T("Annulla verifica", "Cancel check");
        _lblTest.Text = L.T("Verifica in corso (massimo 10 secondi)…", "Checking (at most 10 seconds)…");
        Theme.SetTone(_lblTest, Tone.Warning);
        try
        {
            var client = (ClientFactory ?? ((profile, key) => LlmClientFactory.CreateClient(profile, key)))(p, TypedSecret);
            try
            {
                if (p.Model.Length == 0)
                {
                    var models = await client.ListModelsAsync(run.Token);
                    run.Token.ThrowIfCancellationRequested();
                    if (IsDisposed) return;
                    _lblTest.Text = models.Count == 0 ? L.T("Connessione riuscita, ma il servizio non elenca modelli: scrivi il nome del modello.", "Connection succeeded, but the service lists no models: write the model name.")
                        : L.T($"Connessione riuscita ({models.Count} modelli disponibili): scegli il modello dall'elenco.", $"Connection succeeded ({models.Count} models available): choose the model from the list.");
                    Theme.SetTone(_lblTest, Tone.Success);
                    if (models.Count > 0) ModelPicker.Show(_btnDetect, models, PickModel);
                }
                else
                {
                    var health = await client.CheckHealthAsync(run.Token);
                    run.Token.ThrowIfCancellationRequested();
                    if (IsDisposed) return;
                    bool modelFound = !health.IsModelMissing && (health.AvailableModels.Count == 0 || health.AvailableModels.Any(m => ModelMatches(p, m)));
                    _lblTest.Text = health.IsModelMissing ? MissingModelText(p, health.AvailableModels.Count)
                        : !health.IsHealthy ? L.T("Connessione non riuscita: ", "Connection failed: ") + health.ErrorMessage
                        : modelFound ? L.T($"Connessione riuscita ({health.AvailableModels.Count} modelli disponibili).", $"Connection succeeded ({health.AvailableModels.Count} models available).")
                        : MissingModelText(p, health.AvailableModels.Count);
                    Theme.SetTone(_lblTest, health.IsHealthy && modelFound ? Tone.Success : Tone.Danger);
                }
            }
            finally { (client as IDisposable)?.Dispose(); }
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed) { _lblTest.Text = run.TimedOut ? L.T("Tempo massimo di 10 secondi superato.", "Maximum time of 10 seconds exceeded.") : L.T("Verifica annullata.", "Check cancelled."); Theme.SetTone(_lblTest, Tone.Warning); }
        }
        catch (Exception ex)
        {
            OnlyWorkspace.Infrastructure.Logging.OnlyWorkspaceLog.Logger.Warning(ex, "Setup connection check failed");
            if (!IsDisposed) { _lblTest.Text = "Errore: " + ErrorText.For(ex); Theme.SetTone(_lblTest, Tone.Danger); }
        }
        finally { _connectionCheck = null; if (!IsDisposed) button.Text = label; }
    }

    private static string MissingModelText(LlmProfileConfig profile, int count) =>
        L.T($"Connessione riuscita, ma il modello «{profile.Model}» non è tra i {count} disponibili. Scegli un modello dall'elenco.", $"Connection succeeded, but the model «{profile.Model}» is not among the {count} available. Choose a model from the list.");

    private static bool ModelMatches(LlmProfileConfig profile, string model)
    {
        var expected = profile.Model;
        if (profile.Type.Equals("gemini", StringComparison.OrdinalIgnoreCase))
        {
            if (model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) model = model.Substring(7);
            if (expected.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) expected = expected.Substring(7);
        }
        return string.Equals(model, expected, StringComparison.OrdinalIgnoreCase) ||
            profile.Type.Equals("ollama", StringComparison.OrdinalIgnoreCase) && model.StartsWith(expected + ":", StringComparison.OrdinalIgnoreCase);
    }

    private void PickModel(string model)
    {
        _txtModel.Text = model;
        _lblTest.Text = string.Empty;
    }

    private bool KeyMissing()
    {
        if (!Caps.RequiresSecret || TypedSecret != null) return false;
        CopyableMessageBox.Show(this, L.T("Il servizio cloud scelto richiede una chiave API.", "The chosen cloud service needs an API key."), L.T("Modello IA", "AI model"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    /// <summary>«Scegli modello…», also opened by «Avanti» without a model: the service's models in a menu under the button.</summary>
    private async System.Threading.Tasks.Task DetectAsync()
    {
        if (!_btnDetect.Enabled || KeyMissing()) return;
        _btnDetect.Enabled = false;
        _btnDetect.Text = L.T("Rilevamento…", "Detecting…");
        try { await ModelPicker.PickAsync(_btnDetect, Edited(), TypedSecret, PickModel, ClientFactory); }
        finally
        {
            if (!IsDisposed)
            {
                _btnDetect.Enabled = true;
                _btnDetect.Text = DetectText;
            }
        }
    }

    /// <summary>The Outlook profile the archive will follow, read again at each showing: Outlook may have been set up meanwhile.</summary>
    private void RefreshOutlookProfile()
    {
        var profiles = ReadOutlookProfiles();
        _lblOutlook.Text = profiles.Describe();
        Theme.SetTone(_lblOutlook, profiles.Names.Count > 0 ? Tone.Success : Tone.Warning);
    }

    private void RefreshAddinState()
    {
        var (state, message) = AddinRegistration.Evaluate(AddinRegistration.Read());
        _lblAddin.Text = message;
        Theme.SetTone(_lblAddin, state == AddinState.Ready ? Tone.Success : Tone.Warning);
        _btnRepair.Visible = state is AddinState.DisabledByOutlook or AddinState.DisabledByUser;
    }

    private void RepairAddin()
    {
        try
        {
            AddinRegistration.Repair();
            RefreshAddinState();
            if (_btnRepair.Visible == false) _lblAddin.Text += L.T(" Riavvia Outlook per caricarlo.", " Restart Outlook to load it.");
        }
        catch (Exception ex)
        {
            CopyableMessageBox.Show(this, L.T("Riparazione non riuscita: ", "Repair failed: ") + ErrorText.For(ex), "Add-in Outlook", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void Next()
    {
        if (_step == 1 && KeyMissing()) return;
        if (_step == 1 && string.IsNullOrWhiteSpace(_txtModel.Text))
        {
            // Nothing to type from memory: the service's list opens instead of a message (DetectAsync reports its own errors).
            _ = DetectAsync();
            return;
        }
        if (_step < _steps.Count - 1) { ShowStep(_step + 1); return; }

        var edited = Edited();
        Profile.Type = edited.Type;
        Profile.DisplayName = edited.DisplayName;
        Profile.BaseUrl = edited.BaseUrl;
        Profile.Model = edited.Model;
        Profile.AuthType = edited.AuthType;
        Profile.External = edited.External;
        Profile.AllowAttachmentUpload = edited.AllowAttachmentUpload;
        Profile.WebSearchEnabled = edited.WebSearchEnabled;
        Secret = TypedSecret;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void ShowStep(int index)
    {
        _step = Math.Max(0, Math.Min(_steps.Count - 1, index));
        Ui.ShowView(_steps[_step], _steps, _step);
        _lblHeader.Text = L.T($"Passo {_step + 1} di {_steps.Count} · {_titles[_step]}", $"Step {_step + 1} of {_steps.Count} · {_titles[_step]}");
        _btnBack.Enabled = _step > 0;
        _btnNext.Text = _step == _steps.Count - 1 ? L.T("Applica e salva", "Apply and save") : L.T("Avanti", "Next");
        if (_step >= 3) RefreshOutlookProfile();
        if (_step == _steps.Count - 1) _lblSummary.Text = Summary();
    }

    private string Summary()
    {
        var p = Edited();
        return string.Join("\r\n\r\n", new[]
        {
            L.T($"Modello IA: {p.Model} su {p.BaseUrl} ({(p.IsExternal ? "cloud" : "locale")}).", $"AI model: {p.Model} on {p.BaseUrl} ({(p.IsExternal ? "cloud" : "local")})."),
            ArchiveEnabled
                ? L.T("Archivio: consentito, con intestazioni e corpo integrale acquisito", "Archive: allowed, with headers and the full acquired body") + (IndexAttachments ? L.T(", con il testo degli allegati.", ", with the attachment text.") : L.T(", senza il testo degli allegati.", ", without the attachment text.")) + L.T(" Database cifrato per utente, su tutte le cassette aperte; file allegati originali non archiviati.", " Database encrypted per user, on every open mailbox; original attached files not archived.")
                : L.T("Archivio: non consentito; si può abilitare in seguito in Configurazione → Archivio email.", "Archive: not allowed; it can be enabled later in Configuration → Email archive."),
            L.T("Gli invii esterni delle azioni IA e di Web Search richiedono l'informativa accettata.", "External requests of AI actions and Web Search need the accepted notice."),
            L.T("Avvio con Windows: ", "Start with Windows: ") + (_chkAutostart.Checked ? L.T("sì, per l'utente corrente.", "yes, for the current user.") : "no."),
            // Already a sentence about the add-in: a prefix would repeat it («Add-in: Add-in registrato…»).
            _lblAddin.Text,
            _lblOutlook.Text,
            L.T("«Applica e salva» scrive config.json e secrets.bin (può comparire la richiesta di autorizzazione di amministratore). Poi apri Outlook: nella scheda OnlyWorkspace usa «Riquadro».", "«Apply and save» writes config.json and secrets.bin (the administrator authorization prompt may appear). Then open Outlook: in the OnlyWorkspace tab use «Pane».")
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _connectionCheck?.Cancel(); _tips.Dispose(); }
        base.Dispose(disposing);
    }
}
