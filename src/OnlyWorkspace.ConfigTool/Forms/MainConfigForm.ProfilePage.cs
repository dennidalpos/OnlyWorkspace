using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using OnlyWorkspace.Infrastructure.Logging;
using OnlyWorkspace.ConfigTool.Services;
using OnlyWorkspace.ConfigTool.Tray;
using OnlyWorkspace.Core;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Core.Validation;
using OnlyWorkspace.Infrastructure.Configuration;
using OnlyWorkspace.Infrastructure.Llm;
using OnlyWorkspace.Infrastructure.Security;
using OnlyWorkspace.Infrastructure.Storage;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

public sealed partial class MainConfigForm
{

    private Control BuildProfilesPage()
    {
        var layout = new TableLayoutPanel { ColumnCount = 2, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 196F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        layout.Controls.Add(BuildProfileList(), 0, 0);

        // Profile details: one section at a time (scrolls only when the window is short)
        var editCard = new Card { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var editLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        editLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        editLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        editLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var conn = NewGrid();
        var ctx = NewGrid();
        var net = NewGrid();
        var capsGrid = NewGrid();
        var grids = new[] { conn, ctx, net, capsGrid };
        ctx.Visible = net.Visible = capsGrid.Visible = false;
        // Diagnostics last and never the section shown on opening.
        var sections = new SegmentedBar(L.T("Connessione", "Connection"), L.T("Contesto", "Context"), L.T("Autorizzazioni", "Authorizations"), L.T("Avanzate", "Advanced"));
        var sectionTips = new[]
        {
            L.T("Servizio, indirizzo, modello, chiave e tempi di attesa del profilo selezionato.", "Service, address, model, key and wait times of the selected profile."),
            L.T("Quanto testo il modello legge e scrive (solo per i modelli locali) e quanto è creativo nelle risposte.", "How much text the model reads and writes (local models only) and how creative it is in its answers."),
            L.T("Cosa può uscire dal PC: con Minimo solo fatti protetti; con Standard ed Esteso anche testo mascherato. Query web non verificabili bloccate.", "What can leave the PC: with Minimal only protected facts; with Standard and Extended masked text too. Web queries that cannot be verified are blocked."),
            L.T("Diagnostica del modello: capacità con esito, provenienza e data; si aggiornano con il pulsante Diagnosi.", "Model diagnostics: capabilities with outcome, origin and date; they refresh with the Diagnostics button.")
        };
        for (int i = 0; i < sections.Controls.Count && i < sectionTips.Length; i++) Tip(sections.Controls[i], sectionTips[i]);
        var host = _profileHost = new ScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        sections.SelectedIndexChanged += (s, e) =>
        {
            for (int i = 0; i < grids.Length; i++) grids[i].Visible = i == sections.SelectedIndex;
            // The scrolling host otherwise keeps the extent of a taller section shown before (empty scroll bar).
            host.PerformLayout();
            Ui.ShowView(host, grids, sections.SelectedIndex);
        };
        host.Controls.AddRange(grids);
        editLayout.Controls.Add(sections, 0, 0);
        editLayout.Controls.Add(host, 0, 1);
        editCard.Controls.Add(editLayout);
        layout.Controls.Add(editCard, 1, 0);

        BuildConnectionRows(conn);
        BuildCapabilityRows(capsGrid);
        BuildContextRows(ctx);
        BuildPermissionRows(net);
        editLayout.Controls.Add(BuildProfileTestRow(), 0, 2);

        return layout;
    }

    /// <summary>Profile list with add, remove and default.</summary>
    /// <summary>Shows whether the model is installed and intact; the button stays disabled while it is usable, so it is not downloaded again.</summary>
    private async System.Threading.Tasks.Task RefreshModelStatusAsync(bool keepMessage)
    {
        if (!ModelInstallFlow.Available) { _btnInstallModel.Enabled = false; return; }
        _btnInstallModel.Enabled = false;
        if (!keepMessage) _lblInstallModel.Text = L.T("Controllo del modello installato…", "Checking the installed model…");
        OnlyWorkspace.Infrastructure.Privacy.PiiModelStatus? status = null;
        try { status = await ModelInstallFlow.CheckAsync(); }
        catch (Exception ex) { _lblInstallModel.Text = L.T("Controllo del modello non riuscito: ", "Checking the model failed: ") + ex.Message; }
        if (IsDisposed || _btnInstallModel.IsDisposed) return;
        _btnInstallModel.Text = ModelInstallFlow.ButtonText(status);
        _btnInstallModel.Enabled = status != null && status.NeedsInstall;
        if (status != null && (!keepMessage || status.State == OnlyWorkspace.Infrastructure.Privacy.PiiModelState.Ready))
            _lblInstallModel.Text = ModelInstallFlow.Describe(status);
    }

    private Card BuildProfileList()
    {
        var listCard = new Card(L.T("Profili", "Profiles")) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0) };
        var listLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        listLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        listLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        listLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        listLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        listLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _lstProfiles = new ProfileListBox
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 8),
            Caption = o => ((ProfileItem)o).Name,
            IsMarked = o => ((ProfileItem)o).IsDefault
        };
        _lstProfiles.SelectedIndexChanged += LstProfiles_SelectedIndexChanged;
        Tip(_lstProfiles, L.T("Modelli IA configurati. Selezionane uno per vederne e cambiarne le impostazioni a destra. La stella indica quello usato di default dagli utenti.", "Configured AI models. Select one to see and change its settings on the right. The star marks the one users get by default."));
        listLayout.Controls.Add(_lstProfiles, 0, 0);
        listLayout.SetColumnSpan(_lstProfiles, 2);

        var btnAdd = SecondaryButton(L.T("Aggiungi", "Add"));
        btnAdd.Glyph = "\uE710";
        btnAdd.Dock = DockStyle.Fill;
        btnAdd.Margin = new Padding(0, 0, 3, 6);
        btnAdd.Click += BtnAddProfile_Click;
        Tip(btnAdd, L.T("Aggiunge un profilo nuovo, partendo da un modello locale (Ollama su questo PC); poi scegli servizio, modello e chiave. Si applica con Salva.", "Adds a new profile, starting from a local model (Ollama on this PC); then choose service, model and key. Applies with Save."));
        var btnRemove = SecondaryButton(L.T("Rimuovi", "Remove"));
        btnRemove.Glyph = "\uE738";
        btnRemove.Dock = DockStyle.Fill;
        btnRemove.Margin = new Padding(3, 0, 0, 6);
        btnRemove.Click += BtnRemoveProfile_Click;
        Tip(btnRemove, L.T("Toglie il profilo selezionato e la sua chiave salvata. Ne deve restare almeno uno. Si applica con Salva.", "Removes the selected profile and its saved key. At least one must remain. Applies with Save."));
        listLayout.Controls.Add(btnAdd, 0, 1);
        listLayout.Controls.Add(btnRemove, 1, 1);

        var btnSetDefault = SecondaryButton(L.T("Imposta predefinito", "Set as default"));
        btnSetDefault.Glyph = "\uE734";
        btnSetDefault.Dock = DockStyle.Fill;
        btnSetDefault.Click += (s, e) =>
        {
            if (_lstProfiles.SelectedItem is ProfileItem item)
            {
                _config.DefaultProfile = item.Profile.Id;
                RefreshProfileNames();
                SetStatus(L.T($"Profilo '{item.Profile.Id}' impostato come predefinito.", $"Profile '{item.Profile.Id}' set as default."));
                MarkDirty();
            }
        };
        Tip(btnSetDefault, L.T("Il profilo selezionato diventa quello usato da tutti gli utenti nel riquadro di Outlook. Si applica con Salva.", "The selected profile becomes the one every user gets in the Outlook pane. Applies with Save."));
        listLayout.Controls.Add(btnSetDefault, 0, 2);
        listLayout.SetColumnSpan(btnSetDefault, 2);

        listCard.Controls.Add(listLayout);
        return listCard;
    }

    /// <summary>Connessione: identity, provider, endpoint, model, credentials, timeouts and proxy.</summary>
    private void BuildConnectionRows(TableLayoutPanel conn)
    {
        _txtProfileId = AddRow(conn, "ID profilo:", new ThemedTextBox { Width = 180, Anchor = AnchorStyles.Left },
            L.T("ID univoco nei file di configurazione. Invio o uscita dal campo aggiorna il profilo; Salva applica la modifica.", "Unique ID in the configuration files. Enter or leaving the field updates the profile; Save applies the change."));
        _txtProfileId.Leave += (s, e) => ApplyProfileIdChange();
        _txtProfileId.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { ApplyProfileIdChange(); e.SuppressKeyPress = true; } };

        _txtDisplayName = AddRow(conn, L.T("Nome visualizzato:", "Display name:"), StretchTextBox(),
            L.T("Nome mostrato in Stato e nel suggerimento del pallino del riquadro. Si applica con Salva.", "Name shown in Status and in the tooltip of the pane's dot. Applies with Save."));
        _txtDisplayName.TextChanged += (s, e) =>
        {
            OnProfileFieldChanged();
            if (!_isLoading) RefreshProfileNames();
        };

        _cmbProvider = AddRow(conn, L.T("Servizio IA:", "AI service:"), Combo(240),
            L.T("Sei servizi preimpostati. Compatibile OpenAI richiede un indirizzo, senza ricerca web né lettura capacità. I precedenti restano nei loro profili. «non provato» indica un servizio senza prova con un account reale. Si applica con Salva.", "Six preset services. OpenAI compatible needs an address, without web search or capability reading. Earlier ones stay in their profiles. «not tested» marks a service never tested with a real account. Applies with Save."));
        _cmbProvider.Items.AddRange(ProviderCatalog.All.Cast<object>().ToArray());
        _cmbProvider.SelectedIndexChanged += (s, e) => OnProviderChanged();

        _cmbCloudPreset = AddRow(conn, L.T("Preset cloud:", "Cloud preset:"), Combo(240),
            L.T("Compila l'indirizzo di un servizio compatibile OpenAI con dati dichiarati nell'UE (dichiarazione del fornitore, non attestazione di conformità) e lo segna come cloud: le azioni IA inviano dati al servizio, entro il livello di esposizione del profilo. Si applica con Salva.", "Fills in the address of an OpenAI compatible service with data declared in the EU (the supplier's declaration, not an attestation of compliance) and marks it as cloud: AI actions send data to the service, within the profile's exposure level. Applies with Save."));
        _cmbCloudPreset.Items.Add(CloudPresetNone);
        _cmbCloudPreset.Items.AddRange(CloudProviderPresets.All.Cast<object>().ToArray());
        _cmbCloudPreset.SelectedIndex = 0;
        _cmbCloudPreset.SelectedIndexChanged += (s, e) => OnCloudPresetChosen();

        _txtEndpoint = AddRow(conn, L.T("Indirizzo del servizio:", "Service address:"), StretchTextBox(),
            L.T("Indirizzo del servizio: HTTP solo su loopback (127.0.0.1), HTTPS per rete e cloud. Si applica con Salva.", "Service address: HTTP only on loopback (127.0.0.1), HTTPS for network and cloud. Applies with Save."));
        _txtEndpoint.TextChanged += (s, e) => { SyncCloudPreset(CurrentCaps()); OnProfileFieldChanged(); ApplyCapabilities(); InvalidateWebSupport(); };

        _txtModel = new ThemedTextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right };
        _txtModel.TextChanged += (s, e) =>
        {
            if (!_isLoading && _lstProfiles.SelectedItem is ProfileItem selected &&
                !string.Equals(selected.Profile.Model, _txtModel.Text.Trim(), StringComparison.Ordinal))
            {
                if (_chkWebSearch.Checked) _webOffReason = L.T("il modello è cambiato", "the model changed");
                _chkWebSearch.Checked = false;
                selected.Profile.WebSearchEnabled = false;
            }
            OnProfileFieldChanged();
            if (!_isLoading) { ShowModelLimits(); InvalidateWebSupport(); }
        };
        _txtModel.HandleCreated += (s, e) => ApplyModelHint();
        Tip(_txtModel, L.T("Nome esatto del modello. Per il cloud inserisci prima la chiave, poi usa «Scegli modello…». Si applica con Salva.", "Exact name of the model. For the cloud, enter the key first, then use «Choose model…». Applies with Save."));
        _btnDetectModels = SecondaryButton(DetectModelsText);
        Metrics.CompactButton(_btnDetectModels);
        _btnDetectModels.Click += BtnDetectModels_Click;
        Tip(_btnDetectModels, L.T("Elenca i modelli inviando la chiave inserita al servizio, senza dati di Outlook. Per le capacità usa Avanzate; Salva applica la scelta.", "Lists the models by sending the entered key to the service, with no Outlook data. For capabilities use Advanced; Save applies the choice."));
        AddRow(conn, L.T("Modello:", "Model:"), FillRow(new InputFrame(_txtModel), _btnDetectModels), L.T("Nome del modello invocato.", "Name of the model invoked."));

        _lblModelLimits = AddRow(conn, "", new SelectableLabel { AutoSize = true, Margin = new Padding(3, 0, 3, 6) },
            L.T("Quanto testo il modello può leggere e scrivere, come dichiarato dal servizio. Non tutti i servizi lo pubblicano.", "How much text the model can read and write, as declared by the service. Not every service publishes it."));
        Theme.SetTone(_lblModelLimits, Tone.Muted);

        _cmbAuthType = AddRow(conn, L.T("Autenticazione:", "Authentication:"), Combo(180),
            L.T("Autenticazione del servizio: nessuna, token Bearer o chiave API. Mantieni il valore proposto se corretto. Si applica con Salva.", "Authentication of the service: none, Bearer token or API key. Keep the proposed value if correct. Applies with Save."));
        _cmbAuthType.SelectedIndexChanged += (s, e) => { OnProfileFieldChanged(); ApplyCapabilities(); InvalidateWebSupport(); };

        _txtToken = new ThemedTextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, UseSystemPasswordChar = true };
        _txtToken.TextChanged += (s, e) =>
        {
            if (!_isLoading && _lstProfiles.SelectedItem is ProfileItem item)
            {
                _diagnosis.CancelConnection();
                _inMemorySecrets[item.Profile.Id] = _txtToken.Text;
                MarkDirty();
                InvalidateWebSupport();
                InvalidateProbes(item.Profile);
            }
        };
        Tip(_txtToken, L.T("Chiave del servizio, cifrata su questo PC con Salva. Lascia vuoto e salva per rimuoverla.", "Key of the service, encrypted on this PC with Save. Leave empty and save to remove it."));
        _chkShowToken = new ThemedCheckBox { Text = L.T("Mostra", "Show"), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(6, 3, 3, 3) };
        _chkShowToken.CheckedChanged += (s, e) => _txtToken.UseSystemPasswordChar = !_chkShowToken.Checked;
        Tip(_chkShowToken, L.T("Mostra la chiave in chiaro per controllarla; non viene salvato nulla.", "Shows the key in clear to check it; nothing is saved."));
        _tokenRow = AddRow(conn, L.T("Chiave di accesso:", "Access key:"), FillRow(new InputFrame(_txtToken), _chkShowToken), L.T("Token o API key del profilo.", "Token or API key of the profile."));


        _numFirstTokenTimeout = AddRow(conn, L.T("Timeout primo token (s):", "First token timeout (s):"), Numeric(5, 3600, 120, 5),
            L.T("Secondi per l’inizio della risposta, incluso il caricamento del modello. Si applica con Salva.", "Seconds for the answer to start, model loading included. Applies with Save."));
        _numFirstTokenTimeout.ValueChanged += (s, e) => OnProfileFieldChanged();

        _numIdleTimeout = AddRow(conn, L.T("Timeout inattività (s):", "Idle timeout (s):"), Numeric(0, 3600, 60, 5),
            L.T("Secondi senza nuovi dati prima di fermare la risposta iniziata; 0 disattiva il limite. Si applica con Salva.", "Seconds without new data before stopping an answer already started; 0 turns the limit off. Applies with Save."));
        _numIdleTimeout.ValueChanged += (s, e) => OnProfileFieldChanged();

        _chkUseProxy = AddWide(conn, new ThemedCheckBox { Text = L.T("Usa il proxy di sistema", "Use the system proxy"), AutoSize = true },
            L.T("Usa il proxy di Windows per raggiungere il servizio; lascialo spento sul PC locale. Si applica con Salva.", "Uses the Windows proxy to reach the service; leave it off on the local PC. Applies with Save."));
        _chkUseProxy.CheckedChanged += (s, e) => OnProfileFieldChanged();
    }

    /// <summary>Contesto: Ollama context, output and budget, temperature, keep alive, reasoning.</summary>
    private void BuildContextRows(TableLayoutPanel ctx)
    {
        _cmbPreset = AddRow(ctx, L.T("Preset contesto:", "Context preset:"), Combo(210),
            L.T("Solo locale: imposta contesto e risposta; più testo richiede più memoria. Nel cloud decide il servizio. Si applica con Salva.", "Local only: sets context and answer; more text needs more memory. In the cloud the service decides. Applies with Save."));
        _cmbPreset.SelectedIndexChanged += (s, e) => OnPresetChanged();

        _numNumCtx = AddRow(ctx, "NumCtx (Ollama):", Numeric(2048, 262144, 16384, 1024),
            L.T("Solo Ollama: token disponibili per domanda e risposta. Cambiarli può ricaricare il modello. Si applica con Salva.", "Ollama only: tokens available for question and answer. Changing them can reload the model. Applies with Save."));
        _numNumCtx.ValueChanged += (s, e) => OnContextValueChanged(recomputeBudget: true);

        _numMaxTokens = AddRow(ctx, L.T("Max output token:", "Max output tokens:"), Numeric(256, 128000, 2048, 256),
            L.T("Solo locale: massimo di token della risposta. Si applica con Salva.", "Local only: maximum tokens of the answer. Applies with Save."));
        _numMaxTokens.ValueChanged += (s, e) => OnContextValueChanged(recomputeBudget: true);

        _numBudget = Numeric(1000, 1000000, 12698, 500);
        _numBudget.ValueChanged += (s, e) => OnContextValueChanged(recomputeBudget: false);
        Tip(_numBudget, L.T("Solo locale: token per email e allegati. Se il testo supera il budget, il riquadro si ferma e avvisa. Si applica con Salva.", "Local only: tokens for emails and attachments. If the text exceeds the budget, the pane stops and warns. Applies with Save."));
        AddRow(ctx, L.T("Budget token (prompt):", "Token budget (prompt):"), _numBudget, L.T("Solo locale: token per email e allegati. Se il testo supera il budget, il riquadro si ferma e avvisa. Si applica con Salva.", "Local only: tokens for emails and attachments. If the text exceeds the budget, the pane stops and warns. Applies with Save."));
        _lblBudgetHint = AddRow(ctx, "", new SelectableLabel { AutoSize = true, Margin = new Padding(3, 0, 3, 6) },
            L.T("Valore consigliato per le impostazioni scelte sopra.", "Recommended value for the settings chosen above."));
        Theme.SetTone(_lblBudgetHint, Tone.Muted);
        // A warning shown only when budget + output overflow NumCtx (UpdateBudgetHint): no standing «?» for a hidden label.
        _lblBudgetHint.Visible = false;

        _numTemp = AddRow(ctx, L.T("Temperatura:", "Temperature:"), new ThemedNumeric { Width = 100, Minimum = 0M, Maximum = 2M, DecimalPlaces = 2, Increment = 0.05M, Value = 0.3M, Anchor = AnchorStyles.Left },
            L.T("Variazione delle risposte: valori bassi la riducono, valori alti la aumentano. Si applica con Salva.", "Variation of the answers: low values reduce it, high values increase it. Applies with Save."));
        _numTemp.ValueChanged += (s, e) => OnProfileFieldChanged();

        _txtKeepAlive = AddRow(ctx, L.T("Mantieni in memoria (Ollama):", "Keep in memory (Ollama):"), new ThemedTextBox { Width = 100, Anchor = AnchorStyles.Left },
            L.T("Solo Ollama: durata in memoria dopo la richiesta (30m, 1h, 90s); 0 libera subito la memoria. Si applica con Salva.", "Ollama only: time in memory after the request (30m, 1h, 90s); 0 frees the memory at once. Applies with Save."));
        _txtKeepAlive.TextChanged += (s, e) => OnProfileFieldChanged();

        _chkDisableThinking = AddWide(ctx, new ThemedCheckBox { Text = L.T("Disattiva ragionamento del modello", "Turn off the model's reasoning"), AutoSize = true },
            L.T("Disattiva il ragionamento nei modelli supportati (Ollama, Qwen), riducendo tempi e token. Non viene mostrato. Si applica con Salva.", "Turns off reasoning in supported models (Ollama, Qwen), reducing time and tokens. It is not shown. Applies with Save."));
        _chkDisableThinking.CheckedChanged += (s, e) => OnProfileFieldChanged();
    }

    /// <summary>
    /// Notes wrap at the visible width of the field column: at 440 px one went past the card at 100% (A159), and the
    /// reason Ricerca web went off, set while the section was hidden, ran past the edge (#226).
    /// </summary>
    private void WrapPermissionNotes()
    {
        var net = _permissionGrid;
        if (net == null || net.ClientSize.Width == 0) return;
        foreach (var note in new[] { _lblExposure, _lblAttachmentsNote, _lblWebActionsNote })
        {
            if (note == null) continue;
            Control cell = note.Parent is FlowLayoutPanel inline && inline.Parent == net ? inline : note;
            int width = Math.Max(Ui.Px(this, 160), net.ClientSize.Width - cell.Left - cell.Margin.Right - cell.Padding.Horizontal - note.Margin.Horizontal);
            if (note.MaximumSize.Width != width) note.MaximumSize = new Size(width, 0);
        }
    }

    /// <summary>Autorizzazioni: cloud service, attachment text and Ricerca web.</summary>
    private void BuildPermissionRows(TableLayoutPanel net)
    {
        AddSubheading(net, L.T("Servizio e livello di esposizione", "Service and exposure level"));
        _chkExternal = AddWide(net, new ThemedCheckBox { Text = L.T("Servizio esterno: invii soggetti alla protezione dei dati", "External service: requests subject to data protection"), AutoSize = true },
            L.T("Il servizio è fuori da questo PC. Gli invii, già mascherati, richiedono l'autorizzazione in Privacy e dati. Sempre attivo per servizi cloud e indirizzi esterni.", "The service is outside this PC. Requests, already masked, need the authorization in Privacy and data. Always on for cloud services and external addresses."));
        _chkExternal.CheckedChanged += (s, e) =>
        {
            if (!_isLoading && _chkExternal.Enabled && _lstProfiles.SelectedItem is ProfileItem item)
                item.Profile.External = _chkExternal.Checked;
            OnProfileFieldChanged(); ApplyCapabilities();
        };

        _cmbExposure = AddRow(net, L.T("Esposizione dati:", "Data exposure:"), new ThemedComboBox { Width = 200, Anchor = AnchorStyles.Left },
            L.T("0 blocca ogni invio. Minimo invia solo fatti estratti in locale; Standard anche email e testo libero mascherati; Esteso aggiunge gli allegati con permesso distinto e la ricerca web con il testo pseudonimizzato. Si applica con Salva.", "0 blocks every request. Minimal sends only facts extracted locally; Standard emails and masked free text too; Extended adds attachments with a separate permission and web search with the pseudonymized text. Applies with Save."));
        foreach (var level in ExposurePolicy.All) _cmbExposure.Items.Add(new ExposureItem(level));
        _cmbExposure.SelectedIndexChanged += (s, e) => { ShowExposure(); OnProfileFieldChanged(); ApplyCapabilities(); UpdateWebActionsEnabled(); };
        _lblExposure = AddRow(net, "", new SelectableLabel { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthNarrow, 0), Margin = new Padding(3, 0, 3, 6) },
            L.T("Cosa esce dal PC al livello scelto.", "What leaves the PC at the chosen level."));
        Theme.SetTone(_lblExposure, Tone.Muted);
        DescriptionHelp(_lblExposure, L.T("Protezione dei dati", "Data protection"));
        _permissionGrid = net;
        net.Layout += (_, _) => WrapPermissionNotes();
        net.VisibleChanged += (_, _) => WrapPermissionNotes();

        _cmbRegion = AddRow(net, L.T("Area del servizio:", "Service area:"), new ThemedComboBox { Width = 200, Anchor = AnchorStyles.Left },
            L.T("Dove il servizio elabora i dati, secondo il contratto: UE, non UE o non specificata. Non è dedotta dall'indirizzo; se non specificata, l'informativa chiede una conferma. Si applica con Salva.", "Where the service processes the data, under the contract: EU, non-EU or not specified. It is not inferred from the address; if not specified, the notice asks for a confirmation. Applies with Save."));
        foreach (var region in new[] { ServiceRegion.Unspecified, ServiceRegion.Eu, ServiceRegion.NonEu }) _cmbRegion.Items.Add(new RegionItem(region));
        _cmbRegion.SelectedIndexChanged += (s, e) => OnProfileFieldChanged();

        AddSubheading(net, L.T("Cosa può partire verso il servizio", "What can go to the service"));
        _chkAllowAttachments = AddWide(net, new ThemedCheckBox { Text = L.T("Includi allegati verso il cloud", "Include attachments towards the cloud"), AutoSize = true },
            L.T("Disponibile con Esteso: include nelle richieste al servizio il testo estratto in locale dagli allegati, pseudonimizzato sul PC. I nomi dei file e i file restano sul PC. Si applica con Salva.", "Available with Extended: includes in the requests to the service the text extracted locally from attachments, pseudonymized on the PC. File names and files stay on the PC. Applies with Save."));
        _chkAllowAttachments.CheckedChanged += (s, e) => OnProfileFieldChanged();
        _lblAttachmentsNote = AddRow(net, "", new SelectableLabel { AutoSize = true, Text = L.T("Disponibile solo con Esteso.", "Available only with Extended."), Margin = new Padding(3, 0, 3, 6) },
            L.T("Perché «Includi allegati verso il cloud» non è selezionabile.", "Why «Include attachments towards the cloud» cannot be selected."));
        Theme.SetTone(_lblAttachmentsNote, Tone.Muted);
        _chkPseudonymizeAmounts = AddWide(net, new ThemedCheckBox { Text = L.T("Sostituisci gli importi con segnaposto", "Replace amounts with placeholders"), AutoSize = true },
            L.T("Sostituisce gli importi riconosciuti prima che il testo arrivi al modello e li ripristina nella risposta su questo PC. Nei profili cloud è sempre attiva. Si applica con Salva.", "Replaces the recognized amounts before the text reaches the model and restores them in the answer on this PC. Always on in cloud profiles. Applies with Save."));
        _chkPseudonymizeDates = AddWide(net, new ThemedCheckBox { Text = L.T("Sostituisci le date con segnaposto", "Replace dates with placeholders"), AutoSize = true },
            L.T("Sostituisce le date riconosciute prima che il testo arrivi al modello e le ripristina nella risposta su questo PC. Nei profili cloud è sempre attiva. Si applica con Salva.", "Replaces the recognized dates before the text reaches the model and restores them in the answer on this PC. Always on in cloud profiles. Applies with Save."));
        _chkLocalRecognition = AddWide(net, new ThemedCheckBox { Text = L.T("Riconosci nomi e indirizzi con il modello locale", "Recognize names and addresses with the local model"), AutoSize = true },
            L.T("Secondo strato di mascheramento: un modello locale individua persone, aziende e indirizzi che le regole non vedono, prima che il testo arrivi al servizio. Aprendo un'email la analizza in background. Se il modello non è installato o non è verificabile, la richiesta è bloccata e nulla viene inviato. Si applica con Salva.", "Second masking layer: a local model finds people, companies and addresses the rules do not see, before the text reaches the service. Opening an email analyzes it in the background. If the model is not installed or cannot be verified, the request is blocked and nothing is sent. Applies with Save."));
        _btnInstallModel = AddWide(net, SecondaryButton(L.T("Scarica e installa il modello…", "Download and install the model…")),
            L.T("Scarica il modello del riconoscimento locale dalla fonte fissata nel prodotto, ne verifica le impronte e lo installa accanto al riconoscitore (autorizzazione di amministratore). Non invia email, profili né chiavi.", "Downloads the local recognition model from the source fixed in the product, verifies its fingerprints and installs it next to the recognizer (administrator authorization). Sends no emails, profiles or keys."));
        _lblInstallModel = AddWide(net, new SelectableLabel { AutoSize = true, Text = ModelInstallFlow.Available ? "" : ModelInstallFlow.UnavailableReason, Margin = new Padding(3, 0, 3, 6) },
            L.T("Esito del download e dell'installazione del modello.", "Outcome of the model download and installation."));
        Theme.SetTone(_lblInstallModel, Tone.Muted);
        _btnInstallModel.Enabled = ModelInstallFlow.Available;
        _btnInstallModel.Click += async (s, e) =>
        {
            _btnInstallModel.Enabled = false;
            try { await ModelInstallFlow.RunAsync(this, text => _lblInstallModel.Text = text); }
            finally { await RefreshModelStatusAsync(keepMessage: true); }
        };
        _btnInstallModel.HandleCreated += async (s, e) => await RefreshModelStatusAsync(keepMessage: false);
        _chkPseudonymizeAmounts.CheckedChanged += (s, e) => OnProfileFieldChanged();
        _chkPseudonymizeDates.CheckedChanged += (s, e) => OnProfileFieldChanged();
        _chkLocalRecognition.CheckedChanged += (s, e) => OnProfileFieldChanged();

        AddSubheading(net, L.T("Ricerca web", "Web search"));
        _lblWebSupport = AddRow(net, L.T("Ricerca web:", "Web search:"), new SelectableLabel { AutoSize = true, Text = WebNotChecked, Margin = new Padding(3, 5, 3, 6) },
            L.T("Se il modello scelto sa cercare sul web, secondo il servizio o secondo la prova fatta con il pulsante.", "Whether the chosen model can search the web, according to the service or to the test made with the button."));
        _chkWebSearch = AddRow(net, L.T("Abilitazione:", "Enabling:"), new ThemedCheckBox { Text = L.T("Ricerca web attiva", "Web search on"), AutoSize = true },
            L.T("Abilita la ricerca web per le azioni spuntate sotto. Con Esteso la ricerca invia l'intera richiesta (testo di email e allegati compreso) pseudonimizzata sul PC; a Minimo e Standard nessuna ricerca; le query generate dal modello restano bloccate. Richiede l'informativa accettata.", "Enables web search for the actions ticked below. With Extended the search sends the whole request (email and attachment text included) pseudonymized on the PC; at Minimal and Standard no search; queries generated by the model stay blocked. Needs the accepted notice."));
        _chkWebSearch.CheckedChanged += (s, e) =>
        {
            if (_chkWebSearch.Checked) _webOffReason = null;
            OnProfileFieldChanged();
            UpdateWebActionsEnabled();
        };
        // Two columns as wide as their longest action: the boxes line up from row to row, and a third column
        // did not fit the field at the default window width (the last actions were cut off).
        _webActions = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, GrowStyle = TableLayoutPanelGrowStyle.AddRows, Margin = Padding.Empty };
        for (int i = 0; i < _webActions.ColumnCount; i++) _webActions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var action in WebSearchAction.All)
        {
            var box = new ThemedCheckBox { Text = action.Value, Tag = action.Key, AutoSize = true, Margin = new Padding(3, 3, 8, 3) };
            box.CheckedChanged += (s, e) => OnProfileFieldChanged();
            Tip(box, WebActionTips.TryGetValue(action.Key, out var tip) ? tip : L.T("Questa azione del riquadro può cercare sul web.", "This pane action can search the web."));
            _webActions.Controls.Add(box);
        }
        AddRow(net, L.T("Azioni con ricerca:", "Actions with search:"), _webActions, L.T("Quali azioni del riquadro integrano la risposta con una ricerca sul web.", "Which pane actions add a web search to the answer."));
        _lblWebActionsNote = AddRow(net, "", new SelectableLabel { AutoSize = true, Margin = new Padding(3, 0, 3, 6) },
            L.T("Perché le azioni con ricerca non sono selezionabili.", "Why the actions with search cannot be selected."));
        Theme.SetTone(_lblWebActionsNote, Tone.Muted);
        _txtWebSearchKey = AddRow(net, L.T("Chiave Ollama Web:", "Ollama Web key:"), new ThemedTextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, UseSystemPasswordChar = true },
            L.T("Solo Ollama Web: chiave distinta da quella del modello. Salva la conserva cifrata su questo PC.", "Ollama Web only: key separate from the model's. Save keeps it encrypted on this PC."));
        _txtWebSearchKey.TextChanged += (s, e) =>
        {
            if (_isLoading || _lstProfiles.SelectedItem is not ProfileItem selected) return;
            _inMemoryWebSecrets[selected.Profile.Id] = _txtWebSearchKey.Text;
            MarkDirty();
            InvalidateWebSupport();
            InvalidateProbes(selected.Profile, webOnly: true);
        };
    }

    private void ShowExposure() =>
        _lblExposure.Text = _chkExternal.Checked ? ExposurePolicy.Describe(SelectedExposure) : L.T("Profilo locale: nessun dato lascia il PC; importi e date si sostituiscono se lo scegli.", "Local profile: no data leaves the PC; amounts and dates are replaced if you choose so.");

    /// <summary>Diagnosi with its result, always visible under the sections.</summary>
    private TableLayoutPanel BuildProfileTestRow()
    {
        _btnTestProfile = SecondaryButton(L.T("Diagnosi", "Diagnostics"));
        _btnTestProfile.Click += BtnTestProfile_Click;
        Tip(_btnTestProfile, ProbeCost + L.T(" Invia la chiave al servizio. Non salva le modifiche.", " Sends the key to the service. Does not save the changes."));
        // AutoSize with side anchors wraps to the column: a long error grows the row instead of being clipped.
        _lblTestResult = Ui.SetFont(new OperationalStatusLabel
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(10, 0, 0, 0)
        }, 9F, family: "Segoe UI Semibold");
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 8, 0, 0) };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        actions.Controls.Add(_btnTestProfile, 0, 0);
        actions.Controls.Add(_lblTestResult, 1, 0);
        return actions;
    }
}
