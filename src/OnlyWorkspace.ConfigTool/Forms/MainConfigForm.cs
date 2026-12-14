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
using OnlyWorkspace.ConfigTool.Services;
using OnlyWorkspace.ConfigTool.Tray;
using OnlyWorkspace.Core;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Core.Validation;
using OnlyWorkspace.Infrastructure.Configuration;
using OnlyWorkspace.Infrastructure.Security;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

public sealed partial class MainConfigForm : Form
{
    private readonly string _configDir;
    private readonly FileConfigurationService _configService;
    private static readonly string WindowTitle = $"OnlyWorkspace {OnlyWorkspace.Core.ProductInfo.Version} - Gestione e Configurazione";

    private readonly DpapiSecretVault _vault;
    private readonly AdminPasswordService _adminPassword;
    private readonly TrayApplicationContext? _trayContext;
    private readonly ToolTip _tips = new() { AutoPopDelay = 20000, InitialDelay = 400, ReshowDelay = 100 };
    private WorkspaceConfig _config = new();
    private readonly Dictionary<string, string> _inMemorySecrets = new();
    private readonly Dictionary<string, string> _inMemoryWebSecrets = new();
    private ProfileEditor? _profileEditor;
    private ProfileEditor Profiles => _profileEditor ??= new ProfileEditor(() => _config, _inMemorySecrets, _inMemoryWebSecrets);
    private bool _isDirty;
    /// <summary>SHA-256 of config.json when this window last read or wrote it: another writer is detected before a save (#57).</summary>
    private string? _loadedDigest;
    /// <summary>Answer to "config.json changed since it was loaded": Yes reloads, No overwrites, anything else cancels. Replaced in tests.</summary>
    internal Func<DialogResult>? ConfigChangedChoice;
    private bool _isLocked;
    private readonly Dictionary<Control, bool> _lockedControls = new();
    private bool _isLoading;
    // Set while code rewrites context fields, so their change events don't re-derive the preset.
    private bool _syncingContext;
    // Set while list entries are re-assigned to refresh their text: the selection event must not reload the editor.
    private bool _refreshingList;
    // Limits and capabilities read from the provider for _modelLimitsKey ("profileId|type|url|model").
    private ModelInfo? _modelInfo;
    private string? _modelLimitsKey;
    // Set when config.json or secrets.bin exist but cannot be read: saving would overwrite them.
    private string? _loadProblem;
    private bool LoadBlocked => _loadProblem != null;
    /// <summary>Load failed but config.json still parsed: its values are on screen, read-only.</summary>
    private bool _fileShown;

    private void MarkDirty()
    {
        if (_isLoading) return;
        if (!_isDirty)
        {
            _isDirty = true;
            UpdateTitle();
        }
    }

    private void UpdateTitle()
    {
        Text = _isDirty ? WindowTitle + " *" : WindowTitle;
    }

    private static string DetectModelsText => L.T("Scegli modello…", "Choose model…");

    private Panel _sidebar = null!;
    private TableLayoutPanel _footer = null!;
    private Panel _pageHost = null!;
    private Label _lblPageTitle = null!;
    private readonly List<NavButton> _navButtons = new();
    private readonly List<Control> _pages = new();
    private ListBox _lstProfiles = null!;
    private TextBox _txtProfileId = null!;
    private TextBox _txtDisplayName = null!;
    private ComboBox _cmbProvider = null!;
    private ComboBox _cmbCloudPreset = null!;
    private bool _syncingPreset;
    private TextBox _txtEndpoint = null!;
    private TextBox _txtModel = null!;
    private Button _btnDetectModels = null!;
    private ComboBox _cmbAuthType = null!;
    private TextBox _txtToken = null!;
    private CheckBox _chkShowToken = null!;
    private TableLayoutPanel _tokenRow = null!;
    private ComboBox _cmbPreset = null!;
    private NumericUpDown _numBudget = null!;
    private Label _lblBudgetHint = null!;
    private NumericUpDown _numNumCtx = null!;
    private NumericUpDown _numMaxTokens = null!;
    private NumericUpDown _numTemp = null!;
    private CheckBox _chkDisableThinking = null!;
    private TextBox _txtKeepAlive = null!;
    private NumericUpDown _numFirstTokenTimeout = null!;
    private NumericUpDown _numIdleTimeout = null!;
    private CheckBox _chkUseProxy = null!;
    private CheckBox _chkExternal = null!;
    private TableLayoutPanel _webActions = null!;
    private CheckBox _chkAllowAttachments = null!;
    private CheckBox _chkPseudonymizeAmounts = null!;
    private CheckBox _chkPseudonymizeDates = null!;
    private CheckBox _chkLocalRecognition = null!;
    private Button _btnInstallModel = null!;
    private Label _lblInstallModel = null!;
    private ComboBox _cmbExposure = null!;
    private ComboBox _cmbRegion = null!;
    private SelectableLabel _lblExposure = null!;
    private SelectableLabel _lblAttachmentsNote = null!;
    private TableLayoutPanel? _permissionGrid;
    private SelectableLabel _lblWebActionsNote = null!;
    private CheckBox _chkWebSearch = null!;
    /// <summary>Why a change just turned Ricerca web off (shown beside the box until it is ticked again or the profile changes).</summary>
    private string? _webOffReason;
    private TextBox _txtWebSearchKey = null!;
    private Label _lblWebSupport = null!;
    private Label _lblModelLimits = null!;
    private ScrollPanel _profileHost = null!;
    private OperationalStatusLabel _lblTestResult = null!;
    private Button _btnTestProfile = null!;

    private ComboBox _cmbDefaultProfile = null!;
    private NumericUpDown _numMaxSearch = null!;
    private NumericUpDown _numFollowUpDays = null!;
    private NumericUpDown _numMaxAnalysis = null!;
    private ComboBox _cmbLogLevel = null!;
    private CheckBox _chkHistoryEnabled = null!;
    private CheckBox _chkArchiveEnabled = null!;
    private CheckBox _chkIndexAttachments = null!;
    private CheckBox _chkAttachmentOcr = null!;
    private NumericUpDown _numRetentionDays = null!;
    private NumericUpDown _numMaxConversations = null!;
    private CheckBox _chkAutostart = null!;
    private Label _lblAddinState = null!;
    private Button _btnRepairAddin = null!;
    private Button _btnOpenDataFolder = null!;

    private TextBox _txtLog = null!;

    private OperationalStatusLabel _lblStatus = null!;
    private Button _btnSave = null!;
    private Button _btnUnlock = null!;
    private Button _btnResetPassword = null!;
    private Button _btnManagePassword = null!;
    private bool _requiresElevation;
    private List<TableLayoutPanel>? _batchGrids;

    public MainConfigForm(string? configDir = null) : this(configDir, null)
    {
    }

    public MainConfigForm(string? configDir, TrayApplicationContext? trayContext, string? preferencesDir = null)
    {
        _configDir = configDir ?? OnlyWorkspace.Core.AppPaths.ConfigDirectory;
        _configService = new FileConfigurationService(_configDir, preferencesDir);
        _vault = new DpapiSecretVault();
        _adminPassword = new AdminPasswordService(_configDir);
        _trayContext = trayContext;

        InitializeFormComponents();
        Ui.ScaleFromDesignDpi(this);
        DisabledControlTips.Attach(this, _tips);
        // Watch first: it reads a theme changed since the tray started, before the window takes its colours.
        Theme.Watch();
        ApplyTheme();
        Theme.Changed += OnThemeChanged;
        LoadActiveConfiguration();
    }

    private void InitializeFormComponents()
    {
        Text = WindowTitle;
        Icon = AppIconHelper.GetAppIcon();
        // Fits 1366x768 at 100% and 1920x1080 at 150%; FitToScreen handles anything smaller.
        ClientSize = new Size(900, 600);
        MinimumSize = Metrics.MainWindowMin;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

        _footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            ColumnCount = 5,
            Padding = new Padding(16, 10, 16, 10)
        };
        _footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (int i = 0; i < 4; i++) _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _footer.Paint += (s, e) =>
        {
            using var pen = new Pen(Theme.Colors.Border);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };
        _footer.Resize += (s, e) => _footer.Invalidate();

        _lblStatus = new OperationalStatusLabel
        {
            Text = L.T("Pronto", "Ready"),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        Theme.SetTone(_lblStatus, Tone.Muted);
        _btnSave = PrimaryButton(L.T("Salva", "Save"));
        _btnSave.Click += async (s, e) =>
        {
            ApplyProfileIdChange();
            await SaveActiveConfiguration();
        };
        Tip(_btnSave, L.T("Controlla e salva le impostazioni per tutti gli utenti di questo PC (config.json e chiavi cifrate in %ProgramData%\\OnlyWorkspace). ", "Checks and saves the settings for every user of this PC (config.json and encrypted keys in %ProgramData%\\OnlyWorkspace). ") +
            L.T("Serve un amministratore (richiesta UAC). Il riquadro di Outlook applica le modifiche entro pochi secondi.", "An administrator is needed (UAC prompt). The Outlook pane applies the changes within a few seconds."));

        _btnUnlock = Metrics.DialogButton(new FlatButton { Text = L.T("Sblocca", "Unlock") });
        _btnUnlock.Click += (s, e) => AdminFlow.Unlock();
        Tip(_btnUnlock, L.T("La configurazione è protetta da password: inseriscila per modificare i campi in questa finestra. Le scelte personali (Le mie cassette) restano sempre modificabili.", "The configuration is protected by a password: enter it to change the fields in this window. Personal choices (My mailboxes) can always be changed."));
        _btnResetPassword = Metrics.DialogButton(new FlatButton { Text = L.T("Reimposta password (UAC)", "Reset password (UAC)") });
        _btnResetPassword.Click += async (s, e) => await AdminFlow.ResetAsync();
        Tip(_btnResetPassword, L.T("Password dimenticata: un amministratore di Windows (richiesta UAC) ne imposta una nuova o la toglie.", "Forgotten password: a Windows administrator (UAC prompt) sets a new one or removes it."));

        var btnClose = SecondaryButton(L.T("Chiudi", "Close"));
        Tip(btnClose, L.T("Chiude la finestra; OnlyWorkspace resta attivo nell'area di notifica. Le modifiche non salvate vengono chieste prima di chiudere.", "Closes the window; OnlyWorkspace stays active in the notification area. Unsaved changes are asked about before closing."));
        Metrics.DialogButton(btnClose);
        btnClose.Click += (s, e) => Close();

        _footer.Controls.Add(_lblStatus, 0, 0);
        _footer.Controls.Add(_btnUnlock, 1, 0);
        _footer.Controls.Add(_btnResetPassword, 2, 0);
        _footer.Controls.Add(_btnSave, 3, 0);
        _footer.Controls.Add(btnClose, 4, 0);

        _sidebar = new Panel { Dock = DockStyle.Left, Width = 176, Padding = new Padding(8, 14, 8, 8) };
        var nav = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        AddStackRow(nav, Ui.SetFont(new SelectableLabel
        {
            Text = "OnlyWorkspace",
            AutoSize = true,
            Margin = new Padding(8, 0, 0, 0)
        }, 11F, family: "Segoe UI Semibold"));
        var lblVersion = Ui.SetFont(new SelectableLabel
        {
            Text = L.T("Configurazione · ", "Configuration · ") + OnlyWorkspace.Core.ProductInfo.Version,
            AutoSize = true,
            Margin = new Padding(9, 0, 0, 14)
        }, 8.25F);
        Theme.SetTone(lblVersion, Tone.Muted);
        AddStackRow(nav, lblVersion);
        _sidebar.Controls.Add(nav);

        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 12, 18, 10) };
        _pageHost = new Panel { Dock = DockStyle.Fill };
        _lblPageTitle = Ui.SetFont(new SelectableLabel
        {
            Dock = DockStyle.Top,
            Height = 40,
            TextAlign = ContentAlignment.TopLeft
        }, 14F, family: "Segoe UI Semibold");
        content.Controls.Add(_pageHost);
        content.Controls.Add(_lblPageTitle);

        // Fill must be added first so the docked sidebar/footer claim their edges before it.
        Controls.Add(content);
        Controls.Add(_sidebar);
        Controls.Add(_footer);
        // Docking follows the add order; Tab goes sidebar, page, footer.
        _sidebar.TabIndex = 0;
        content.TabIndex = 1;
        _footer.TabIndex = 2;

        BuildBatched(() =>
        {
            AddPage(nav, L.T("Profili IA", "AI profiles"), "\uE99A", BuildProfilesPage(),
                L.T("Quali modelli IA usa l'add-in, dove si trovano (sul PC o in cloud), con quale chiave e cosa possono ricevere.", "Which AI models the add-in uses, where they are (on the PC or in the cloud), with which key and what they can receive."));
            AddPage(nav, L.T("Generale", "General"), "\uE713", BuildGeneralPage(),
                L.T("Profilo predefinito, limiti delle ricerche, storico delle chat, password amministrativa, avvio con Windows e stato dell'add-in in Outlook.", "Default profile, search limits, chat history, administrative password, start with Windows and add-in status in Outlook."));
            AddPage(nav, L.T("Archivio email", "Email archive"), "\uE715", BuildArchivePage(),
                L.T("Archivio locale cifrato della posta e, per il tuo utente, quali cassette archiviare.", "Encrypted local mail archive and, for your user, which mailboxes to archive."));
            AddPage(nav, L.T("Manutenzione e backup", "Maintenance and backup"), "\uE74E", BuildBackupPage(),
                L.T("Copia e ripristino di configurazione e chiavi, cartella dei dati e registro delle operazioni di questa sessione.", "Copy and restore of configuration and keys, data folder and log of the operations of this session."));
            _privacyPage = new PrivacyPage(this);
            AddPage(nav, L.T("Privacy e dati", "Privacy and data"), "\uE72E", _privacyPage.View,
                L.T("Informativa sull'uscita dei dati, spazio occupato dai file dell'app, chiavi di registro e server che ricevono dati.", "Notice on data leaving Outlook, space used by the app's files, registry keys and servers that receive data."));
            AddPage(nav, L.T("Informazioni", "About"), "\uE897", BuildAboutPage(),
                L.T("Versione, autore, licenza e componenti di terze parti con le loro licenze.", "Version, author, license and third-party components with their licenses."));
        });
        // Filler row: without it the last entry would take the leftover height.
        nav.RowCount++;
        nav.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        ShowPage(0);
    }

    private readonly List<string> _pageDescriptions = new();
    private PrivacyPage _privacyPage = null!;
    private int _shownPage;

    /// <summary>A window shown again from the tray opens like a new one: page at its top, keyboard on the navigation.</summary>
    internal void ResetViewForReopen()
    {
        if (_pages.Count == 0) return;
        ActiveControl = _navButtons[_shownPage];
        Ui.ShowView(_pages[_shownPage]);
    }

    private void AddPage(TableLayoutPanel nav, string title, string glyph, Control page, string description)
    {
        int index = _pages.Count;
        _pageDescriptions.Add(description);
        var button = new NavButton
        {
            Text = title,
            Glyph = glyph,
            Height = 36,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 1, 0, 1)
        };
        button.Click += (s, e) => ShowPage(index);
        Tip(button, description);
        AddStackRow(nav, button);
        _navButtons.Add(button);

        page.Dock = DockStyle.Fill;
        page.Visible = false;
        _pageHost.Controls.Add(page);
        _pages.Add(page);
    }

    // Area each page was last laid out for: showing a page again at the same size needs no new layout.
    private readonly Dictionary<Control, Size> _laidOutFor = new();
    // Pages built at their first visit, before they show.
    private readonly Dictionary<Control, Func<Action>> _fillOnFirstShow = new();

    /// <summary>
    /// Shows a section. Becoming visible relaid out the whole page, every auto-size grid measuring its labels again:
    /// up to 1.3 s for Informazioni at each visit (measured 26/10/2026). Layout is held back while the page appears
    /// and runs only when the area changed size since the page was last laid out (window resized, DPI changed);
    /// then it runs once per container, innermost first, instead of each grid relaying out its parents as it appears.
    /// </summary>
    private void ShowPage(int index)
    {
        var page = _pages[index];
        Action? afterLayout = null;
        if (_fillOnFirstShow.TryGetValue(page, out var fill))
        {
            _fillOnFirstShow.Remove(page);
            afterLayout = fill();
        }
        bool sameArea = _laidOutFor.TryGetValue(page, out var area) && area == _pageHost.ClientSize;
        var containers = Containers(page).ToList();
        foreach (var container in containers) container.SuspendLayout();
        try
        {
            for (int i = 0; i < _pages.Count; i++)
            {
                if (i != index) _pages[i].Visible = false;
                _navButtons[i].Selected = i == index;
            }
            page.Visible = true;
        }
        finally
        {
            // Pre-order list reversed: children resume before their parents, which are still suspended.
            for (int i = containers.Count - 1; i >= 0; i--) containers[i].ResumeLayout(!sameArea);
        }
        afterLayout?.Invoke();
        _laidOutFor[page] = _pageHost.ClientSize;
        // Every visit starts at the top, also after a deep link scrolled the page (ShowMailboxes) or a visit left it lower.
        Ui.ShowView(page);
        _shownPage = index;

        static IEnumerable<Control> Containers(Control root)
        {
            yield return root;
            foreach (Control child in root.Controls)
                if (child.HasChildren)
                    foreach (var nested in Containers(child)) yield return nested;
        }
        _lblPageTitle.Text = _navButtons[index].Text;
        if (page == _privacyPage.View) _privacyPage.Refresh();
        Tip(_lblPageTitle, _pageDescriptions[index]);
    }

    private void ApplyTheme()
    {
        var c = Theme.Colors;
        BackColor = c.Window;
        ForeColor = c.Text;
        _sidebar.BackColor = c.Sidebar;
        Theme.Apply(this);
        Theme.ApplyWindowChrome(this);
        Invalidate(true);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(new Action(ApplyTheme));
        else ApplyTheme();
    }

    /// <summary>Keeps the window inside the working area (small screens, high scaling).</summary>
    private void FitToScreen(bool center)
    {
        if (WindowState != FormWindowState.Normal) return;

        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        var bounds = new Rectangle(Location, new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height)));
        if (center)
        {
            bounds.X = area.X + (area.Width - bounds.Width) / 2;
            bounds.Y = area.Y + (area.Height - bounds.Height) / 2;
        }
        else if (bounds.Size == Size)
        {
            return;
        }
        else
        {
            bounds.X = Math.Max(area.X, Math.Min(bounds.X, area.Right - bounds.Width));
            bounds.Y = Math.Max(area.Y, Math.Min(bounds.Y, area.Bottom - bounds.Height));
        }
        Bounds = bounds;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(this);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitToScreen(center: true);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated) BeginInvoke(new Action(() => FitToScreen(center: false)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _diagnosis.CancelAll();
            // Dispose can run twice (tray exit, then the form's own close): cancel only once.
            if (!_archiveLifetime.IsCancellationRequested) _archiveLifetime.Cancel();
            Theme.Changed -= OnThemeChanged;
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class ExposureItem
    {
        public ExposureItem(ExposureLevel level) => Level = level;
        public ExposureLevel Level { get; }
        public override string ToString() => ExposurePolicy.Label(Level);
    }

    private ExposureLevel SelectedExposure => _cmbExposure.SelectedItem is ExposureItem item ? item.Level : ExposureLevel.Minimal;

    private sealed class RegionItem
    {
        public RegionItem(ServiceRegion region) => Region = region;
        public ServiceRegion Region { get; }
        public override string ToString() => ServiceRegions.Label(Region);
    }

    private ServiceRegion SelectedRegion => _cmbRegion.SelectedItem is RegionItem item ? item.Region : ServiceRegion.Unspecified;

    private static readonly Dictionary<string, string> WebActionTips = new()
    {
        [WebSearchAction.Chat] = L.T("Chat: la risposta può includere notizie e fatti recenti trovati sul web.", "Chat: the answer can include recent news and facts found on the web."),
        [WebSearchAction.Reply] = L.T("Bozze di risposta: la bozza può tenere conto di informazioni pubbliche aggiornate.", "Reply drafts: the draft can take updated public information into account."),
        [WebSearchAction.FollowUp] = L.T("Follow-up: verifica sul web novità utili prima di proporre il sollecito.", "Follow-up: checks the web for useful news before proposing the reminder."),
        [WebSearchAction.Security] = L.T("Verifica sicurezza: la ricerca web riceve l'intera richiesta pseudonimizzata, con il testo dell'email (solo a Esteso).", "Security check: the web search receives the whole pseudonymized request, with the email text (Extended only)."),
        [WebSearchAction.Actions] = L.T("Attività e scadenze: aggiunge, a parte, avvisi e scadenze pubbliche delle aziende dei mittenti.", "Tasks and deadlines: adds, separately, public notices and deadlines of the senders' companies."),
        [WebSearchAction.Briefing] = L.T("Briefing: aggiunge notizie recenti sugli interlocutori e sugli argomenti della giornata.", "Briefing: adds recent news about the contacts and the topics of the day."),
        [WebSearchAction.Analysis] = L.T("Analisi della posta (Cerca e analizza): integra la risposta con fonti web, citate come [W1], [W2]…", "Mail analysis (Search and analyze): adds web sources to the answer, cited as [W1], [W2]…")
    };

    private Control BuildGeneralPage()
    {
        var page = ScrollPage(out var stack);

        var behavior = AddGroup(stack, "Add-in Outlook");

        _cmbDefaultProfile = AddRow(behavior, L.T("Profilo predefinito:", "Default profile:"), Combo(240),
            L.T("Modello IA usato da tutti gli utenti nel riquadro di Outlook.", "AI model every user gets in the Outlook pane."));
        _cmbDefaultProfile.SelectedIndexChanged += (s, e) =>
        {
            if (!_refreshingList && _cmbDefaultProfile.SelectedItem is DefaultChoice choice)
            {
                _config.DefaultProfile = choice.Profile.Id;
                RefreshProfileNames(combo: false);
                MarkDirty();
            }
        };

        AddSubheading(behavior, L.T("Allegati nell'archivio", "Attachments in the archive"));
        _chkIndexAttachments = AddWide(behavior, new ThemedCheckBox { Text = L.T("Testo degli allegati nell'indice dell'archivio", "Attachment text in the archive index"), AutoSize = true },
            L.T("Rende cercabile anche il testo degli allegati (PDF, Office, testo); i file non vengono copiati. Spegnendola si cancellano quelle parole e i fatti derivati (i nomi dei file restano); riaccendendola Outlook le rilegge.", "Makes the attachment text searchable too (PDF, Office, text); the files are not copied. Turning it off deletes those words and the derived facts (file names stay); turning it on again makes Outlook read them again."));
        _chkIndexAttachments.CheckedChanged += (s, e) =>
        {
            _config.Archive.IndexAttachmentText = _chkIndexAttachments.Checked;
            MarkDirty();
        };

        _chkAttachmentOcr = AddWide(behavior, new ThemedCheckBox { Text = L.T("OCR di scansioni e immagini allegate", "OCR of scans and attached images"), AutoSize = true },
            L.T("Legge sul PC, con l'OCR di Windows, PDF scansionati e immagini allegate. Spenta: restano non letti e i testi già riconosciuti restano; riaccendendola vengono riletti.", "Reads on the PC, with Windows OCR, scanned PDFs and attached images. Off: they stay unread and the texts already recognized stay; turning it on again reads them again."));
        _chkAttachmentOcr.CheckedChanged += (s, e) => { _config.AttachmentOcr = _chkAttachmentOcr.Checked; MarkDirty(); };

        AddSubheading(behavior, L.T("Protezione della configurazione", "Configuration protection"));
        _btnManagePassword = AddRow(behavior, L.T("Password amministrativa:", "Administrative password:"), SecondaryButton(L.T("Imposta / cambia / disattiva…", "Set / change / turn off…")),
            L.T("Facoltativa: chi apre questa finestra vede le impostazioni ma può cambiarle solo con la password. Se la dimentichi, «Reimposta password» la reimposta con i diritti di amministratore.", "Optional: whoever opens this window sees the settings but can change them only with the password. If you forget it, «Reset password» resets it with administrator rights."));
        _btnManagePassword.Click += async (s, e) => await AdminFlow.ManageAsync();

        AddSubheading(behavior, L.T("Limiti e registro", "Limits and log"));
        _numMaxSearch = Numeric(10, 200, 50, 10);
        _numMaxSearch.ValueChanged += (s, e) => { _config.Limits.MaxSearchItems = (int)_numMaxSearch.Value; MarkDirty(); };
        _numFollowUpDays = Numeric(1, 30, 5, 1);
        _numFollowUpDays.ValueChanged += (s, e) => { _config.Limits.FollowUpDays = (int)_numFollowUpDays.Value; MarkDirty(); };
        AddPair(behavior,
            L.T("Max agenda/contatti:", "Max calendar/contacts:"), _numMaxSearch, L.T("Quanti appuntamenti o contatti al massimo mostra una ricerca nel riquadro. Non limita la ricerca nella posta.", "How many appointments or contacts at most a search in the pane shows. It does not limit the mail search."),
            L.T("Giorni per follow-up:", "Days for follow-up:"), _numFollowUpDays, L.T("In Cerca e analizza → Email senza risposta: dopo quanti giorni senza risposta un'email inviata viene proposta per un sollecito.", "In Search and analyze → Unanswered emails: after how many days without a reply a sent email is proposed for a reminder."));

        _numMaxAnalysis = Numeric(50, 2000, 300, 50);
        _numMaxAnalysis.ValueChanged += (s, e) => { _config.Limits.MaxAnalysisEmails = (int)_numMaxAnalysis.Value; MarkDirty(); };
        _cmbLogLevel = Combo(130);
        _cmbLogLevel.Items.AddRange(new object[] {
            new LogLevelItem("Verbose", L.T("Traccia dettagliata", "Detailed trace")), new LogLevelItem("Debug", L.T("Diagnostica", "Diagnostics")),
            new LogLevelItem("Information", L.T("Informazioni", "Information")), new LogLevelItem("Warning", L.T("Avvisi", "Warnings")),
            new LogLevelItem("Error", L.T("Errori", "Errors")), new LogLevelItem("Fatal", L.T("Errori critici", "Critical errors")) });
        _cmbLogLevel.SelectedIndexChanged += (s, e) =>
        {
            if (_cmbLogLevel.SelectedItem != null)
            {
                _config.Logging.Level = ((LogLevelItem)_cmbLogLevel.SelectedItem).Value;
                MarkDirty();
            }
        };
        // Own rows: with a «?» the log level did not fit the pair's second column and its button was cut at the card edge.
        AddRow(behavior, L.T("Lotto analisi email:", "Email analysis batch:"), _numMaxAnalysis,
            L.T("In Cerca e analizza: quante email leggere a ogni passaggio prima di chiedere se continuare. Non limita la ricerca. Con un modello locale ogni email può richiedere alcuni secondi.", "In Search and analyze: how many emails to read at each pass before asking whether to go on. It does not limit the search. With a local model each email can take a few seconds."));
        AddRow(behavior, L.T("Livello di log:", "Log level:"), _cmbLogLevel,
            L.T("Quanto scrive il registro tecnico dell'add-in. Informazioni per l'uso normale; Diagnostica o Traccia dettagliata solo per cercare un problema: scrivono molto di più.", "How much the add-in's technical log writes. Information for normal use; Diagnostics or Detailed trace only to look for a problem: they write much more."));

        var history = AddGroup(stack, L.T("Storico chat", "Chat history"));

        _chkHistoryEnabled = AddWide(history, new ThemedCheckBox { Text = L.T("Abilita memorizzazione locale dello storico chat (%LOCALAPPDATA%, cifrato)", "Enable local storage of the chat history (%LOCALAPPDATA%, encrypted)"), AutoSize = true },
            L.T("Conserva chat e risultati delle azioni per riaprirli dallo Storico del riquadro. Sono cifrati e leggibili solo dall'utente Windows che li ha creati.", "Keeps chats and action results to open them again from the pane's History. They are encrypted and readable only by the Windows user who created them."));
        _chkHistoryEnabled.CheckedChanged += (s, e) => { _config.History.Enabled = _chkHistoryEnabled.Checked; MarkDirty(); };

        _numRetentionDays = Numeric(1, 365, 90, 1);
        _numRetentionDays.ValueChanged += (s, e) => { _config.History.RetentionDays = (int)_numRetentionDays.Value; MarkDirty(); };
        _numMaxConversations = Numeric(10, 1000, 200, 10);
        _numMaxConversations.ValueChanged += (s, e) => { _config.History.MaxConversations = (int)_numMaxConversations.Value; MarkDirty(); };
        AddPair(history,
            L.T("Giorni di ritenzione:", "Retention days:"), _numRetentionDays, L.T("Dopo quanti giorni le conversazioni salvate si cancellano da sole.", "After how many days the saved conversations are deleted automatically."),
            L.T("Max conversazioni:", "Max conversations:"), _numMaxConversations, L.T("Quante conversazioni tenere al massimo per utente: oltre, le più vecchie si cancellano.", "How many conversations to keep at most per user: beyond that, the oldest are deleted."));

        var setup = AddGroup(stack, L.T("Primo avvio", "First start"));
        var btnWizard = AddRow(setup, L.T("Procedura guidata:", "Setup wizard:"), SecondaryButton(L.T("Configurazione guidata…", "Guided setup…")),
            L.T("Riapre la procedura guidata del primo avvio, in cinque passi: modello IA, archivio, avvio con Windows e controllo dell'add-in in Outlook.", "Opens again the first-start wizard, in five steps: AI model, archive, start with Windows and the add-in check in Outlook."));
        btnWizard.Click += (s, e) => RunSetupWizard();
        _lblAddinState = AddRow(setup, "Add-in Outlook:", new SelectableLabel { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthMedium, 0), Margin = new Padding(3, 6, 3, 6) },
            L.T("Se Outlook carica OnlyWorkspace per il tuo utente, letto dalle impostazioni di Windows.", "Whether Outlook loads OnlyWorkspace for your user, read from the Windows settings."));
        _btnRepairAddin = AddRow(setup, "", SecondaryButton(L.T("Ripara add-in", "Repair add-in")),
            L.T("Se la scheda OnlyWorkspace non compare in Outlook: la riattiva per il tuo utente e chiede a Outlook di non disattivarla più. Poi chiudi e riapri Outlook.", "If the OnlyWorkspace tab does not appear in Outlook: turns it on again for your user and asks Outlook not to turn it off again. Then close and reopen Outlook."));
        _btnRepairAddin.Click += (s, e) =>
        {
            try { AddinRegistration.Repair(); }
            catch (Exception ex) { LogActivity(L.T("Riparazione dell'add-in non riuscita: ", "Repairing the add-in failed: ") + ex.Message); CopyableMessageBox.Show(this, L.T("Riparazione non riuscita: ", "Repair failed: ") + ErrorText.For(ex), "Add-in Outlook", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            RefreshAddinState();
        };

        var tray = AddGroup(stack, L.T("Area di notifica (utente corrente)", "Notification area (current user)"));
        _chkAutostart = AddWide(tray, new ThemedCheckBox
        {
            Text = L.T("Avvia OnlyWorkspace all'accesso a Windows, ridotto nell'area di notifica", "Start OnlyWorkspace when signing in to Windows, minimized to the notification area"),
            AutoSize = true,
            Checked = StartupManager.IsRunAtStartupEnabled()
        }, L.T("L'icona nell'area di notifica ospita il motore dell'archivio: ricerca e avvisi di spazio senza aprire questa finestra. Scrive OnlyWorkspaceTray in HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run (solo utente corrente); si applica subito, senza Salva. Chiudere la finestra la nasconde nell'area di notifica.", "The notification area icon hosts the archive engine: search and space warnings without opening this window. Writes OnlyWorkspaceTray in HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run (current user only); applies at once, without Save. Closing the window hides it in the notification area."));
        _chkAutostart.CheckedChanged += (s, e) =>
        {
            if (!_isLoading && !StartupManager.SetRunAtStartup(_chkAutostart.Checked)) SyncAutostart();
        };

        return page;
    }

    private Control BuildArchivePage()
    {
        var page = ScrollPage(out var stack);
        _archivePage = page;

        var archive = AddGroup(stack, L.T("Archivio locale", "Local archive"));

        _chkArchiveEnabled = AddWide(archive, new ThemedCheckBox { Text = L.T("Archivio locale delle email", "Local email archive"), AutoSize = true },
            L.T("Attiva l'archivio cifrato per utente; ognuno sceglie le cassette\nin «Le mie cassette».\nConserva corpi integrali e testi degli allegati consentiti, con ricerca\nsull'intero testo, non i file originali.\nLa raccolta richiede Outlook aperto e PC inattivo.\nLa modifica richiede Salva.", "Turns on the archive encrypted per user; each user chooses the mailboxes\nin «My mailboxes».\nKeeps full bodies and the allowed attachment texts, with search\non the whole text, not the original files.\nCollection needs Outlook open and the PC idle.\nThe change needs Save."));
        _chkArchiveEnabled.CheckedChanged += (s, e) => { _config.Archive.Enabled = _chkArchiveEnabled.Checked; MarkDirty(); };

        var mine = AddGroup(stack, L.T("Le mie cassette", "My mailboxes"));
        _mailboxes = new MailboxAuthorizationPanel(_configService, _tips, _archiveLifetime.Token);
        AddWide(mine, _mailboxes, L.T("Scelte solo per il tuo utente Windows: quali cassette archiviare. Si salvano subito, senza Salva e senza diritti di amministratore.", "Choices only for your Windows user: which mailboxes to archive. They are saved at once, without Save and without administrator rights."));
        page.VisibleChanged += async (s, e) => { if (page.Visible) await _mailboxes.ShowAsync(); };

        return page;
    }

    private readonly System.Threading.CancellationTokenSource _archiveLifetime = new();
    private MailboxAuthorizationPanel _mailboxes = null!;
    private Panel _archivePage = null!;

    /// <summary>Archivio email → Le mie cassette, asked from the pane when no mailbox is authorized.</summary>
    public void ShowMailboxes()
    {
        ShowPage(_pages.IndexOf(_archivePage));
        _archivePage.ScrollControlIntoView(_mailboxes);
    }

    private Control BuildBackupPage()
    {
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var btnExportBackup = PrimaryButton(L.T("Esegui backup…", "Back up…"));
        btnExportBackup.Click += BtnExportBackup_Click;
        Tip(btnExportBackup, L.T("Salva in un file la configurazione e le chiavi API. Le chiavi sono cifrate per questo PC: il file si ripristina solo qui. Non contiene archivio né storico.", "Saves the configuration and the API keys to a file. The keys are encrypted for this PC: the file can be restored only here. It contains no archive or history."));
        layout.Controls.Add(ActionCard(L.T("Backup di configurazione e credenziali", "Backup of configuration and credentials"), L.T("Configurazione e credenziali in un unico archivio, valido solo su questo PC.", "Configuration and credentials in a single archive, valid only on this PC."), btnExportBackup), 0, 0);

        var btnImportRestore = PrimaryButton(L.T("Ripristina backup…", "Restore backup…"));
        btnImportRestore.Kind = ButtonKind.Danger;
        btnImportRestore.Click += BtnImportRestore_Click;
        Tip(btnImportRestore, L.T("Sostituisce configurazione e chiavi attuali con quelle di un backup fatto su questo PC. Serve un amministratore di Windows (richiesta UAC).", "Replaces the current configuration and keys with those of a backup made on this PC. A Windows administrator is needed (UAC prompt)."));
        layout.Controls.Add(ActionCard(L.T("Ripristino da backup", "Restore from backup"), L.T("Sostituisce configurazione e credenziali attuali con quelle di un backup.", "Replaces the current configuration and credentials with those of a backup."), btnImportRestore), 0, 1);

        var btnOpenFolder = _btnOpenDataFolder = SecondaryButton(L.T("Apri cartella dati", "Open data folder"));
        btnOpenFolder.Click += (s, e) =>
        {
            // Never a click that does nothing: a missing folder or a failed start is said in the status bar.
            if (!Directory.Exists(_configDir))
            {
                SetStatus(L.T($"La cartella dei dati non esiste ancora: si crea al primo salvataggio ({_configDir}).", $"The data folder does not exist yet: it is created at the first save ({_configDir})."), Tone.Warning);
                return;
            }
            try { Process.Start(SystemPrograms.Explorer, _configDir); }
            catch (Exception ex)
            {
                SetStatus(L.T("Impossibile aprire la cartella dei dati: ", "Cannot open the data folder: ") + _configDir, Tone.Danger);
                LogActivity(L.T("Apertura della cartella dati non riuscita: ", "Opening the data folder failed: ") + ex.Message);
            }
        };
        Tip(btnOpenFolder, $"Configurazione: {Path.Combine(_configDir, "config.json")}\nVault segreti: {Path.Combine(_configDir, "secrets.bin")}");
        layout.Controls.Add(ActionCard(L.T("Percorsi dei dati", "Data paths"), L.T("Cartella con config.json e il vault cifrato secrets.bin.", "Folder with config.json and the encrypted vault secrets.bin."), btnOpenFolder), 0, 2);

        var logCard = new Card(L.T("Log attività", "Activity log")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _txtLog = Ui.SetFont(new ThemedTextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None
        }, 8.5F, family: "Consolas");
        Tip(_txtLog, L.T("Cosa è successo da quando hai aperto questa finestra: salvataggi, prove, errori. Si può copiare; non viene salvato.", "What happened since you opened this window: saves, tests, errors. It can be copied; it is not saved."));
        logCard.Controls.Add(_txtLog);
        layout.Controls.Add(logCard, 0, 3);

        return layout;
    }


    private static string WindowsUser => Environment.UserDomainName + "\\" + Environment.UserName;

    private DataEgressFlow? _egressFlow;
    private DataEgressFlow EgressFlow => _egressFlow ??= new DataEgressFlow(new DataEgressHost(this));

    private sealed class DataEgressHost : IDataEgressHost
    {
        private readonly MainConfigForm _f;
        public DataEgressHost(MainConfigForm form) { _f = form; }
        public WorkspaceConfig Config => _f._config;
        public string WindowsUser => MainConfigForm.WindowsUser;
        public string Machine => Environment.MachineName;
        public bool IsBusy => _f._isLocked || _f.LoadBlocked || _f._elevationBusy;
        public bool IsLockedOrBlocked => _f._isLocked || _f.LoadBlocked;
        public bool IsDirty => _f._isDirty;
        public string? ResolveSecret(string reference) => _f._vault.GetSecret(reference);
        public void PrepareProfiles() { _f.UpdateSelectedProfileFromUi(); _f.PrepareProfileSecrets(); }
        public IReadOnlyList<string>? ShowNotice(IReadOnlyList<LlmProfileConfig> profiles)
        {
            using var dialog = new DataEgressConsentForm(profiles);
            return dialog.ShowDialog(_f) == DialogResult.OK ? dialog.ConfirmedUnspecifiedRegionProfiles : null;
        }
        public bool Confirm(string message, string title, string? yes = null, string? no = null) =>
            (yes == null
                ? CopyableMessageBox.Show(_f, message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning)
                : CopyableMessageBox.Show(_f, message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, yes, no ?? L.T("Annulla", "Cancel"))) == DialogResult.Yes;
        public Task<bool> SaveAsync() => _f.SaveActiveConfiguration();
        public void MarkDirty() => _f.MarkDirty();
        public void RestoreDirty(bool dirty) { _f._isDirty = dirty; _f.UpdateTitle(); }
        public void RefreshStatus() => _f._privacyPage.RefreshEgress();
        public void LogActivity(string message) => _f.LogActivity(message);
    }

    /// <summary>Author, version, license and the third-party components with their licenses («?» of the ConfigTool).</summary>
    private Control BuildAboutPage()
    {
        // Built on first display: its many selectable rows would add seconds to every ConfigTool start.
        var page = new ScrollPanel();
        _fillOnFirstShow[page] = () =>
        {
            // Filled detached and batched, before the page shows: rows added to a shown page relayout it each time.
            var stack = NewStack();
            BuildBatched(() => FillAboutPage(stack));
            Ui.ScaleDynamic(stack, page);
            Theme.Apply(stack);
            page.Controls.Add(stack);
            // Column widths exist only after the page's first layout.
            return () => AlignLabelColumns(stack);
        };
        return page;
    }

    private void FillAboutPage(TableLayoutPanel stack)
    {
        var about = AddGroup(stack, "OnlyWorkspace");
        AddRow(about, L.T("Autore:", "Author:"), new SelectableLabel { Text = ThirdPartyComponents.Author + " · " + ThirdPartyComponents.Publisher, AutoSize = true, Margin = new Padding(3, 6, 3, 6) }, L.T("Autore e editore.", "Author and publisher."));
        AddRow(about, L.T("Versione:", "Version:"), new SelectableLabel { Text = ProductInfo.Version, AutoSize = true, Margin = new Padding(3, 6, 3, 6) }, L.T("Versione installata.", "Installed version."));
        AddRow(about, L.T("Licenza:", "License:"), new SelectableLabel { Text = ThirdPartyComponents.License, AutoSize = true, Margin = new Padding(3, 6, 3, 6) }, L.T("Le licenze dei componenti di terze parti sono in THIRD-PARTY-NOTICES.txt nella cartella di installazione.", "The licenses of the third-party components are in THIRD-PARTY-NOTICES.txt in the installation folder."));
        AddRow(about, "GitHub:", Link(ThirdPartyComponents.GitHubUrl, ThirdPartyComponents.GitHubUrl), L.T("Apre il profilo GitHub dell'autore nel browser.", "Opens the author's GitHub profile in the browser."));

        var credits = AddGroup(stack, L.T("Contributi", "Contributions"));
        var metas = new List<SelectableLabel>();
        foreach (var component in ThirdPartyComponents.All)
        {
            string meta = (component.Version != "-" ? component.Version + " · " : string.Empty) + component.License +
                          (component.Note.Length > 0 ? " · " + component.Note : string.Empty) + (component.Distributed ? string.Empty : " · solo sviluppo");
            metas.Add(AddRow(credits, component.Name, new SelectableLabel { Text = meta, AutoSize = true, MaximumSize = new Size(Metrics.TextWidthMedium, 0), Margin = new Padding(3, 6, 3, 6) }, component.Url));
        }
        credits.Layout += (_, _) =>
        {
            // Wrapped at the visible width of the value column: the wide name column left less than 520 px at 150% (#224).
            foreach (var label in metas)
            {
                Control cell = label.Parent is FlowLayoutPanel inline && inline.Parent == credits ? inline : label;
                int width = Math.Min(Ui.Px(this, Metrics.TextWidthMedium),
                    Math.Max(Ui.Px(this, 160), credits.ClientSize.Width - cell.Left - cell.Margin.Right - cell.Padding.Horizontal - label.Margin.Horizontal));
                if (label.MaximumSize.Width != width) label.MaximumSize = new Size(width, 0);
            }
        };
    }

    /// <summary>
    /// Component names are wider than the usual label column: every group of the page takes the widest one,
    /// so the values start at the same column in each group.
    /// </summary>
    private static void AlignLabelColumns(Control page)
    {
        var grids = Grids(page).ToList();
        int width = grids.Max(g => g.GetColumnWidths()[0]);
        // One layout at the end: each MinimumSize set on a laid-out page relaid out the whole page (seconds for Informazioni).
        page.SuspendLayout();
        foreach (var grid in grids) grid.SuspendLayout();
        try
        {
            foreach (var grid in grids)
                foreach (Control control in grid.Controls)
                    if (grid.GetColumn(control) == 0 && control is SelectableLabel label)
                        label.MinimumSize = new Size(width - label.Margin.Horizontal, 0);
        }
        finally
        {
            foreach (var grid in grids) grid.ResumeLayout(true);
            page.ResumeLayout(true);
        }

        static IEnumerable<TableLayoutPanel> Grids(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (child is TableLayoutPanel { ColumnCount: 4 } grid) yield return grid;
                foreach (var nested in Grids(child)) yield return nested;
            }
        }
    }

    private LinkLabel Link(string text, string url)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 6), LinkColor = Theme.Colors.Accent, ActiveLinkColor = Theme.Colors.Accent };
        link.LinkClicked += (s, e) =>
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { LogActivity(L.T("Apertura collegamento non riuscita: ", "Opening the link failed: ") + ex); SetStatus(L.T("Impossibile aprire il collegamento: ", "Cannot open the link: ") + ErrorText.For(ex), Tone.Danger); }
        };
        return link;
    }

    private static Card ActionCard(string title, string note, Button action)
    {
        var card = new Card(title) { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var text = new SelectableLabel { Text = note, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 12, 0) };
        Theme.SetTone(text, Tone.Muted);
        grid.Controls.Add(text, 0, 0);
        action.Anchor = AnchorStyles.Right;
        action.Margin = new Padding(8, 0, 0, 0);
        grid.Controls.Add(action, 1, 0);
        card.Controls.Add(grid);
        return card;
    }

    private string ConfigFileDigest()
    {
        try { return ConfigurationBackupService.StagedDigest(Path.Combine(_configDir, "config.json")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "?"; }
    }

    /// <summary>
    /// A window shown again from the tray keeps what it loaded earlier: without unsaved edits it reads the file again
    /// when another writer changed it (for example a consent withdrawn elsewhere), so a later save cannot undo that (#57).
    /// </summary>
    internal bool ReloadIfChangedOnDisk()
    {
        if (_isDirty || _elevationBusy || ConfigFileDigest() == _loadedDigest) return false;
        LoadActiveConfiguration();
        LogActivity(L.T("Configurazione ricaricata: il file era cambiato mentre la finestra era nascosta.", "Configuration reloaded: the file changed while the window was hidden."));
        return true;
    }

    private void LoadActiveConfiguration()
    {
        // Read before the load: a change made while loading also counts as a change at save time.
        _loadedDigest = ConfigFileDigest();
        _loadProblem = null;
        _fileShown = false;
        _inMemorySecrets.Clear();
        _inMemoryWebSecrets.Clear();
        _modelInfo = null;
        _modelLimitsKey = null;
        try
        {
            _config = _configService.LoadConfiguration();
            LogActivity(L.T("Configurazione caricata con successo da: ", "Configuration loaded successfully from: ") + Path.Combine(_configDir, "config.json"));
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            // The service reads the vault together with the configuration.
            _loadProblem = L.T("secrets.bin (chiavi API cifrate) non è leggibile su questo PC: ", "secrets.bin (encrypted API keys) is not readable on this PC: ") + ErrorText.For(ex);
            LogActivity(_loadProblem + "\r\nDettaglio tecnico: " + ex);
            _config = FileOrDefaultConfiguration();
        }
        catch (FileNotFoundException)
        {
            LogActivity(L.T("config.json assente: proposta una configurazione iniziale con Ollama locale.", "config.json missing: an initial configuration with local Ollama is proposed."));
            _config = DefaultConfiguration();
        }
        catch (Exception ex)
        {
            _loadProblem = L.T("config.json non è leggibile o non è valido: ", "config.json is not readable or not valid: ") + ErrorText.For(ex);
            LogActivity(_loadProblem + "\r\nDettaglio tecnico: " + ex);
            _config = FileOrDefaultConfiguration();
        }

        string secretsFile = Path.Combine(AppPaths.SecretsDirectoryFor(_configDir), "secrets.bin");
        try
        {
            ConfigurationBackupService.LoadVault(_vault, secretsFile, AppPaths.IsStandardConfigDirectory(_configDir) ? _config.UserVaultRevision : null);
            foreach (var p in _config.Profiles)
            {
                if (!string.IsNullOrEmpty(p.SecretRef))
                {
                    var sec = _vault.GetSecret(p.SecretRef);
                    if (sec != null) _inMemorySecrets[p.Id] = sec;
                }
                if (!string.IsNullOrEmpty(p.WebSearchSecretRef))
                {
                    var webSecret = _vault.GetSecret(p.WebSearchSecretRef);
                    if (webSecret != null) _inMemoryWebSecrets[p.Id] = webSecret;
                }
            }
        }
        catch (Exception ex)
        {
            _loadProblem ??= L.T("secrets.bin (chiavi API cifrate) non è leggibile su questo PC: ", "secrets.bin (encrypted API keys) is not readable on this PC: ") + ErrorText.For(ex);
            LogActivity(L.T("Vault non leggibile: ", "Vault not readable: ") + ex.Message);
        }

        PopulateUiFromConfig();
        SetLocked(_adminPassword.Enabled);
        // What is on screen is the file again: no pending edits (discarded on close, replaced by a restore).
        _isDirty = false;
        UpdateTitle();

        _requiresElevation = !ElevatedConfigWriter.CanWriteConfig(_configDir);
        if (_requiresElevation) _btnSave.Text = L.T("Salva (Amministratore)", "Save (Administrator)");
        if (LoadBlocked)
        {
            SetStatus(L.T("Configurazione non leggibile: salvataggio bloccato per non sovrascriverla. ", "Configuration not readable: saving blocked so as not to overwrite it. ") +
                (_fileShown ? L.T("I valori mostrati sono quelli del file.", "The values shown are those of the file.") : L.T("Nessun valore del file è leggibile: quelli mostrati sono predefiniti.", "No value of the file is readable: those shown are the defaults.")), Tone.Danger);
        }
        else if (!_isLocked)
        {
            SetStatus(_requiresElevation ? L.T("Configurazione caricata. Il salvataggio richiede l'autorizzazione di amministratore (UAC).", "Configuration loaded. Saving needs administrator authorization (UAC).") : L.T("Configurazione caricata.", "Configuration loaded."));
        }
    }

    /// <summary>After a failed load: the file's own values when it still parses, so read-only never shows defaults as the configuration.</summary>
    private WorkspaceConfig FileOrDefaultConfiguration()
    {
        var shown = _configService.ReadForDisplay();
        _fileShown = shown != null;
        return shown ?? DefaultConfiguration();
    }

    private static WorkspaceConfig DefaultConfiguration() => new()
    {
        Profiles = new List<LlmProfileConfig> { new() { Id = "ollama-lan", DisplayName = L.T("Ollama locale", "Local Ollama") } }
    };

    /// <summary>preferences.json of the Windows user: the guided setup was completed or closed once.</summary>
    private const string GuidedSetupDone = "guidedSetupDone";

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (LoadBlocked) BeginInvoke(new Action(ResolveLoadProblem));
        else if (!_isLocked && !SetupAlreadyOffered()) BeginInvoke(new Action(RunSetupWizard));
    }

    private bool SetupAlreadyOffered()
    {
        try { return _configService.GetUserFlag(GuidedSetupDone); }
        catch (Exception) { return true; }
    }

    /// <summary>Guided first setup; also reachable from the tray and from Generale.</summary>
    public async void RunSetupWizard()
    {
        if (IsDisposed) return;
        if (SetupWizardApplier.BlockedReason(LoadBlocked, _isLocked) is { } blocked)
        {
            CopyableMessageBox.Show(this, blocked, L.T("Configurazione guidata", "Guided setup"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var profile = SetupWizardApplier.StartingProfile(_config, Profiles);
        using var wizard = new SetupWizardForm(profile, _inMemorySecrets.TryGetValue(profile.Id, out var secret) ? secret : null,
            _config.Archive.Enabled, _config.Archive.IndexAttachmentText);
        var result = wizard.ShowDialog(this);
        try { _configService.SetUserFlag(GuidedSetupDone, true); }
        catch (Exception ex) { LogActivity(L.T("Preferenza della procedura guidata non salvata: ", "Wizard preference not saved: ") + ex.Message); }
        SyncAutostart();
        if (result != DialogResult.OK) return;

        SetupWizardApplier.Apply(_config, _inMemorySecrets, profile, new SetupWizardResult
        {
            Profile = wizard.Profile,
            Secret = wizard.Secret,
            ArchiveEnabled = wizard.ArchiveEnabled,
            IndexAttachments = wizard.IndexAttachments
        });
        PopulateUiFromConfig();
        MarkDirty();
        LogActivity(L.T("Procedura guidata completata: profilo '", "Wizard completed: profile '") + wizard.Profile.Id + "' su " + wizard.Profile.BaseUrl + ".");
        if (!await SaveActiveConfiguration())
        {
            SetStatus(L.T("Procedura guidata applicata ma non salvata: l'avvio automatico di Windows resta invariato. Premi Salva quando pronto.", "Wizard applied but not saved: Windows automatic start stays unchanged. Press Save when ready."), Tone.Warning);
            return;
        }
        if (!StartupManager.SetRunAtStartup(wizard.RunAtStartup))
            CopyableMessageBox.Show(this, L.T("Impossibile modificare l'avvio automatico di Windows.", "Cannot change Windows automatic start."), L.T("Avvio automatico", "Automatic start"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        SyncAutostart();
    }

    /// <summary>Unreadable config or vault: the user chooses; nothing is overwritten silently.</summary>
    private void ResolveLoadProblem()
    {
        if (!LoadBlocked || IsDisposed) return;
        var choice = CopyableMessageBox.Show(this,
            _loadProblem + L.T("\n\nPer non perdere la configurazione esistente il salvataggio è bloccato. Cartella: ", "\n\nTo avoid losing the existing configuration, saving is blocked. Folder: ") + _configDir +
            L.T("\n\n• Ripristina backup: sostituisce i file con un backup valido.\n• Nuova configurazione: copia i file attuali in ", "\n\n• Restore backup: replaces the files with a valid backup.\n• New configuration: copies the current files to ") + InvalidCopyRoot() +
            L.T(" e consente di salvarne una nuova (le chiavi API vanno reinserite).\n• Sola lettura: lascia tutto invariato.", " and lets you save a new one (the API keys must be entered again).\n• Read-only: leaves everything unchanged."),
            L.T("Configurazione non leggibile", "Configuration not readable"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning,
            L.T("Ripristina backup…", "Restore backup…"), L.T("Nuova configurazione", "New configuration"), L.T("Sola lettura", "Read-only"));
        if (choice == DialogResult.Yes) BtnImportRestore_Click(this, EventArgs.Empty);
        else if (choice == DialogResult.No) StartNewConfiguration();
    }

    private static string InvalidCopyRoot() =>
        AppPaths.UnreadableConfigDirectory;

    private void StartNewConfiguration()
    {
        try
        {
            var copy = Path.Combine(InvalidCopyRoot(), DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(copy);
            foreach (var (name, folder) in new[] { ("config.json", _configDir), ("secrets.bin", AppPaths.SecretsDirectoryFor(_configDir)) })
            {
                var source = Path.Combine(folder, name);
                if (File.Exists(source)) File.Copy(source, Path.Combine(copy, name), overwrite: true);
            }
            _loadProblem = null;
            _vault.Clear();
            if (_fileShown)
            {
                _fileShown = false;
                _inMemorySecrets.Clear();
                _inMemoryWebSecrets.Clear();
                _config = DefaultConfiguration();
                PopulateUiFromConfig();
            }
            _btnSave.Enabled = !_isLocked;
            MarkDirty();
            SetStatus(L.T("Nuova configurazione: i file precedenti sono copiati in ", "New configuration: the earlier files are copied to ") + copy + L.T(". Salva per applicarla.", ". Save to apply it."), Tone.Warning);
            LogActivity(L.T("File non leggibili copiati in: ", "Unreadable files copied to: ") + copy);
        }
        catch (Exception ex)
        {
            LogActivity(L.T("Copia configurazione non riuscita: ", "Copying the configuration failed: ") + ex);
            CopyableMessageBox.Show(this, L.T("Impossibile copiare i file attuali: ", "Cannot copy the current files: ") + ErrorText.For(ex), L.T("Nuova configurazione", "New configuration"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void PopulateUiFromConfig()
    {
        _isLoading = true;
        try
        {
            _lstProfiles.Items.Clear();
            foreach (var p in _config.Profiles)
            {
                _lstProfiles.Items.Add(new ProfileItem(p, IsDefaultProfile));
            }

            if (_lstProfiles.Items.Count > 0)
            {
                _lstProfiles.SelectedIndex = 0;
            }

            RefreshProfileNames();
            _numMaxSearch.Value = SaveMessages.MaxSearchItems(_config.Limits.MaxSearchItems);
            SetNumeric(_numFollowUpDays, _config.Limits.FollowUpDays);
            SetNumeric(_numMaxAnalysis, _config.Limits.MaxAnalysisEmails);
            _cmbLogLevel.SelectedItem = _cmbLogLevel.Items.Cast<LogLevelItem>().FirstOrDefault(i => i.Value == _config.Logging.Level)
                ?? _cmbLogLevel.Items.Cast<LogLevelItem>().First(i => i.Value == "Information");

            _chkHistoryEnabled.Checked = _config.History.Enabled;
            _numRetentionDays.Value = SaveMessages.RetentionDays(_config.History.RetentionDays);
            _numMaxConversations.Value = SaveMessages.MaxConversations(_config.History.MaxConversations);

            _config.Archive ??= new WorkspaceArchiveConfig();
            _chkArchiveEnabled.Checked = _config.Archive.Enabled;
            _chkIndexAttachments.Checked = _config.Archive.IndexAttachmentText;
            _chkAttachmentOcr.Checked = _config.AttachmentOcr;
        }
        finally
        {
            _isLoading = false;
            _isDirty = false;
            UpdateTitle();
        }
    }

    private static string WebNotChecked => L.T("Da verificare", "To check");

    private readonly DiagnosisRun _diagnosis = new();
    internal Func<LlmProfileConfig, string?, ILlmClient>? ConnectionClientFactory;

    private async Task<bool> SaveActiveConfiguration()
    {
        if (_isLocked || LoadBlocked || _elevationBusy) return false;
        UpdateSelectedProfileFromUi();

        PrepareProfileSecrets();

        if (!await SaveValidated()) return false;
        _privacyPage.RefreshEgress();
        var blocked = DataEgress.Missing(_config, _vault.GetSecret);
        if (blocked.Count > 0)
            SetStatus(SaveMessages.BlockedUntilNotice(blocked), Tone.Warning);
        return true;
    }


    private void PrepareProfileSecrets() =>
        ProfileSecretSync.Apply(_config, _inMemorySecrets, _inMemoryWebSecrets, _vault, () => _vault.Keys);

    private async Task<bool> SaveValidated()
    {
        var validation = ConfigurationValidator.Validate(_config, _vault.GetSecret);
        if (!validation.IsValid)
        {
            CopyableMessageBox.Show(this, SaveMessages.ValidationFailed(validation.Errors), L.T("Validazione non riuscita", "Validation failed"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ShowIssue(validation.Issues[0]);
            return false;
        }

        foreach (var warning in validation.Warnings) LogActivity("[AVVISO] " + warning);

        string configPath = Path.Combine(_configDir, "config.json");
        if (ConfigFileDigest() != _loadedDigest)
        {
            var choice = ConfigChangedChoice?.Invoke() ?? CopyableMessageBox.Show(this,
                L.T("config.json è stato modificato da un altro programma o da un'altra finestra dopo che questa lo ha letto ", "config.json was changed by another program or another window after this one read it ") +
                L.T("(ad esempio un consenso ritirato). Salvando ora quelle modifiche andrebbero perse.\n\n", "(for example a withdrawn consent). Saving now would lose those changes.\n\n") +
                L.T("• Ricarica: mostra il file attuale e scarta le modifiche di questa finestra.\n", "• Reload: shows the current file and discards the changes of this window.\n") +
                L.T("• Sovrascrivi: salva comunque i valori di questa finestra.\n• Annulla: non salva.", "• Overwrite: saves the values of this window anyway.\n• Cancel: does not save."),
                L.T("Configurazione cambiata", "Configuration changed"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, L.T("Ricarica", "Reload"), L.T("Sovrascrivi", "Overwrite"), L.T("Annulla", "Cancel"));
            if (choice == DialogResult.Yes)
            {
                LoadActiveConfiguration();
                LogActivity(L.T("Salvataggio annullato: ricaricata la configurazione modificata altrove.", "Save cancelled: reloaded the configuration changed elsewhere."));
                return false;
            }
            if (choice != DialogResult.No) return false;
            LogActivity(L.T("[AVVISO] config.json era cambiato altrove: sovrascritto su scelta dell'utente.", "[WARNING] config.json had changed elsewhere: overwritten by the user's choice."));
        }
        try
        {
            if (!_requiresElevation)
            {
                try
                {
                    ConfigurationBackupService.SaveConfiguration(_configDir, _config, _vault);
                }
                catch (UnauthorizedAccessException)
                {
                    _requiresElevation = true;
                    _btnSave.Text = L.T("Salva (Amministratore)", "Save (Administrator)");
                }
            }

            if (_requiresElevation && !await SaveWithElevation())
            {
                return false;
            }

            _isDirty = false;
            _loadedDigest = ConfigFileDigest();
            UpdateTitle();
            _trayContext?.UpdateProfileStatus();

            var saved = SaveMessages.Saved(validation.Warnings, DateTime.Now);
            SetStatus(saved.Text, saved.Tone);
            LogActivity(L.T("Configurazione salvata con successo in: ", "Configuration saved successfully to: ") + configPath);
            return true;
        }
        catch (Exception ex)
        {
            CopyableMessageBox.Show(this, L.T("Salvataggio non riuscito: ", "Saving failed: ") + ErrorText.For(ex), L.T("Salvataggio", "Saving"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetStatus(L.T("Salvataggio non riuscito.", "Saving failed."), Tone.Danger);
            LogActivity(L.T("Errore salvataggio: ", "Save error: ") + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// %ProgramData%\OnlyWorkspace is admin-only: stage the files and apply them from an elevated instance (UAC).
    /// </summary>
    private async Task<bool> SaveWithElevation()
    {
        string? stagingDir = null;
        string? pendingVault = null;
        bool configurationApplied = false;
        bool cancelled = false;
        string vaultPath = Path.Combine(AppPaths.SecretsDirectoryFor(_configDir), "secrets.bin");
        try
        {
            stagingDir = ElevatedConfigWriter.CreateStagingDirectory();
            if (AppPaths.IsStandardConfigDirectory(_configDir))
                pendingVault = ConfigurationBackupService.StageStandardSave(stagingDir, _config, _vault, vaultPath);
            else
                ConfigurationBackupService.SaveConfiguration(stagingDir, _config, _vault);

            SetStatus(L.T("In attesa dell'autorizzazione di amministratore...", "Waiting for administrator authorization..."));
            var result = await RunElevatedAsync(
                "apply-staged " + ElevatedConfigWriter.Quote(stagingDir) + " " + ElevatedConfigWriter.Quote(_configDir) + " " +
                ConfigurationBackupService.StagedDigest(Path.Combine(stagingDir, "config.json")) + " " +
                ConfigurationBackupService.StagedDigest(Path.Combine(stagingDir, "secrets.bin")),
                stagingDir);

            if (result.Success)
            {
                configurationApplied = true;
                if (pendingVault != null && ConfigurationBackupService.IsSelectedVault(pendingVault, vaultPath, _configService.ReadForDisplay()?.UserVaultRevision))
                {
                    try { ConfigurationBackupService.PublishStandardVault(pendingVault, vaultPath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        LogActivity(L.T("Le chiavi aggiornate restano attive nella copia cifrata associata alla configurazione: ", "The updated keys stay active in the encrypted copy tied to the configuration: ") + pendingVault +
                            ". Dettaglio: " + ErrorText.For(ex));
                    }
                }
                return true;
            }

            if (result.Cancelled)
            {
                cancelled = true;
                SetStatus(L.T("Salvataggio annullato: autorizzazione amministratore non concessa.", "Save cancelled: administrator authorization not granted."), Tone.Warning);
                LogActivity(L.T("Salvataggio annullato dall'utente (UAC).", "Save cancelled by the user (UAC)."));
            }
            else
            {
                CopyableMessageBox.Show(this, L.T("Errore durante il salvataggio:\n", "Error while saving:\n") + result.Message, L.T("Errore", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatus(L.T("Salvataggio non riuscito.", "Saving failed."), Tone.Danger);
                LogActivity(L.T("Errore salvataggio elevato: ", "Elevated save error: ") + result.Message);
            }
            return false;
        }
        finally
        {
            if (!configurationApplied && pendingVault != null)
            {
                // The elevated process may have written config.json before an interrupted return.
                var installed = _configService.ReadForDisplay();
                if (cancelled || (installed != null && !ConfigurationBackupService.IsSelectedVault(pendingVault, vaultPath, installed.UserVaultRevision)))
                    ConfigurationBackupService.DiscardStandardVault(pendingVault);
            }
            ElevatedConfigWriter.DeleteStagingDirectory(stagingDir);
        }
    }

    private sealed class LogLevelItem
    {
        public string Value { get; }
        private readonly string _label;
        public LogLevelItem(string value, string label) { Value = value; _label = label; }
        public override string ToString() => _label;
    }

    private bool _elevationBusy;
    private bool _closeSavePending;
    private Func<string, string?, Task<ElevatedConfigWriter.ElevationResult>> _elevatedWriter = ElevatedConfigWriter.RunElevatedAsync;

    private async Task<ElevatedConfigWriter.ElevationResult> RunElevatedAsync(string arguments, string? resultDir)
    {
        if (_elevationBusy) return new ElevatedConfigWriter.ElevationResult { Message = L.T("Un'operazione amministrativa è già in corso.", "An administrative operation is already in progress.") };
        _elevationBusy = true;
        var enabled = new Dictionary<Control, bool>();
        void Disable(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is ButtonBase || child is TextBoxBase || child is ComboBox || child is ListBox || child is NumericUpDown)
                { enabled[child] = child.Enabled; child.Enabled = false; }
                else Disable(child);
            }
        }
        Disable(this);
        UseWaitCursor = true;
        SetStatus(L.T("In attesa dell'autorizzazione di amministratore…", "Waiting for administrator authorization…"), Tone.Warning, StatusLight.Waiting);
        try
        {
            var result = await _elevatedWriter(arguments, resultDir);
            if (!IsDisposed && !string.IsNullOrEmpty(result.TechnicalDetail))
                LogActivity(L.T("Dettaglio tecnico dell'operazione amministrativa: ", "Technical detail of the administrative operation: ") + result.TechnicalDetail);
            return result;
        }
        finally
        {
            _elevationBusy = false;
            if (!IsDisposed)
            {
                UseWaitCursor = false;
                foreach (var pair in enabled) if (!pair.Key.IsDisposed) pair.Key.Enabled = pair.Value;
            }
        }
    }

    private void SetLocked(bool locked)
    {
        _isLocked = locked;
        if (locked)
        {
            foreach (var page in _pages) LockInputs(page);
        }
        else
        {
            foreach (var entry in _lockedControls)
                if (!entry.Key.IsDisposed) entry.Key.Enabled = entry.Value;
            _lockedControls.Clear();
        }
        _btnSave.Enabled = !locked && !LoadBlocked;
        _btnUnlock.Visible = locked;
        _btnResetPassword.Visible = _adminPassword.Enabled;
        if (locked) SetStatus(L.T("Configurazione in sola lettura: inserire la password amministrativa.", "Configuration read-only: enter the administrative password."), Tone.Warning);
    }

    private void LockInputs(Control root)
    {
        // Per-user choices: the administrator password protects config.json, not the user's own archive.
        if (root is SelectableLabel || root is TextBoxBase { ReadOnly: true } || root is MailboxAuthorizationPanel) return;
        // Browsing stays possible: profile list and section tabs only change what is shown.
        if (root is NavButton || root == _lstProfiles) return;
        // Read-only actions and per-user settings: the PDF export of the notice, the user's own autostart and add-in repair
        // (HKCU), storage figures and the data folder write nothing the password protects.
        if (_privacyPage.AllowsReadOnlyAction(root) || root == _chkAutostart || root == _btnRepairAddin || root == _btnOpenDataFolder) return;
        if (root is TextBoxBase || root is ButtonBase || root is ComboBox || root is ListBox || root is NumericUpDown)
        {
            if (!_lockedControls.ContainsKey(root)) _lockedControls[root] = root.Enabled;
            root.Enabled = false;
            return;
        }
        foreach (Control child in root.Controls) LockInputs(child);
    }

    private AdminPasswordFlow? _adminFlow;
    private AdminPasswordFlow AdminFlow => _adminFlow ??= new AdminPasswordFlow(_adminPassword, new AdminPasswordHost(this));

    /// <summary>The window as seen by the administrator-password flow (#177).</summary>
    private sealed class AdminPasswordHost : IAdminPasswordHost
    {
        private readonly MainConfigForm _f;
        public AdminPasswordHost(MainConfigForm form) { _f = form; }
        public string ConfigDirectory => _f._configDir;
        public bool IsLocked => _f._isLocked;
        public string? AskPassword(string title, string label) => AdminPasswordFlow.ShowPasswordDialog(_f, title, label);
        public void Warn(string message, string title) => CopyableMessageBox.Show(_f, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        public void ShowError(string message, string title) => CopyableMessageBox.Show(_f, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        public Task<ElevatedConfigWriter.ElevationResult> RunElevatedAsync(string arguments, string? resultDir) => _f.RunElevatedAsync(arguments, resultDir);
        public void SetLocked(bool locked) => _f.SetLocked(locked);
        public void SetStatus(string message, Tone tone) => _f.SetStatus(message, tone);
        public void LogActivity(string message) => _f.LogActivity(message);
    }

    private bool _closingForExit;

    /// <summary>Exit from the tray: asks about unsaved changes; false when the user cancels.</summary>
    public bool TryCloseForExit()
    {
        _closingForExit = true;
        Close();
        // A modeless form disposes itself once closed; a cancelled close leaves it alive.
        if (IsDisposed || !IsHandleCreated) return true;
        _closingForExit = false;
        return false;
    }

    /// <summary>The tray menu can change the same Run entry.</summary>
    public void SyncAutostart()
    {
        bool loading = _isLoading;
        _isLoading = true;
        _chkAutostart.Checked = StartupManager.IsRunAtStartupEnabled();
        _isLoading = loading;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        SyncAutostart();
        RefreshAddinState();
    }

    private void RefreshAddinState()
    {
        var (state, message) = AddinRegistration.Evaluate(AddinRegistration.Read());
        _lblAddinState.Text = message;
        Theme.SetTone(_lblAddinState, state == AddinState.Ready ? Tone.Success : Tone.Warning);
        _btnRepairAddin.Visible = state is AddinState.DisabledByOutlook or AddinState.DisabledByUser;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        var action = ClosePolicy.Decide(_elevationBusy || _closeSavePending, _isDirty, _trayContext != null, _closingForExit, e.CloseReason);
        if (action == CloseAction.Block) { e.Cancel = true; return; }
        if (action == CloseAction.AskUnsaved)
        {
            var res = CopyableMessageBox.Show(
                this,
                L.T("Ci sono modifiche non salvate alla configurazione.\n\nVuoi salvarle prima di chiudere la finestra? «Non salvare» le annulla.", "There are unsaved changes to the configuration.\n\nDo you want to save them before closing the window? «Don't save» discards them."),
                L.T("Modifiche non salvate", "Unsaved changes"),
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question, L.T("Salva", "Save"), L.T("Non salvare", "Don't save"), L.T("Annulla", "Cancel"));

            if (res == DialogResult.Yes)
            {
                e.Cancel = true;
                _closeSavePending = true;
                // Observed task, not an async void: the close is repeated only after persistence, outside this callback.
                _ = SaveThenCloseAsync(_closingForExit);
                return;
            }
            if (res == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            // The window only hides in the tray and is shown again later: discarded edits must not come back with it.
            if (_trayContext != null && !_closingForExit) LoadActiveConfiguration();
            action = ClosePolicy.Decide(false, false, _trayContext != null, _closingForExit, e.CloseReason);
        }

        if (action == CloseAction.HideToTray)
        {
            e.Cancel = true;
            Hide();
            _trayContext!.NotifyMinimizedToTray();
            return;
        }

        base.OnFormClosing(e);
    }

    private async Task SaveThenCloseAsync(bool exiting)
    {
        bool saved = false;
        try { saved = await SaveActiveConfiguration(); }
        catch (Exception ex)
        {
            // Nothing may escape a fire-and-forget task: the window stays open with its edits and the reason is logged.
            if (!IsDisposed) { SetStatus(L.T("Salvataggio non riuscito.", "Saving failed."), Tone.Danger); LogActivity(L.T("Errore salvataggio alla chiusura: ", "Error saving on close: ") + ex.Message); }
        }
        finally { _closeSavePending = false; }
        if (saved && !IsDisposed)
            BeginInvoke(new Action(() => { if (exiting && _trayContext != null) _trayContext.ExitApplication(); else Close(); }));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_trayContext != null && WindowState == FormWindowState.Minimized)
        {
            // A form hidden while minimized comes back "Normal" at the minimized placeholder position, far outside every screen.
            _boundsBeforeHide = RestoreBounds;
            Hide();
            _trayContext.NotifyMinimizedToTray();
        }
    }

    private Rectangle _boundsBeforeHide = Rectangle.Empty;

    /// <summary>
    /// After the tray shows the window again: if it is not on any screen (restored from minimized-and-hidden, or a monitor that
    /// is gone), it goes back to where it was, or to the centre of the screen it is nearest to.
    /// </summary>
    public void EnsureOnScreen()
    {
        if (WindowState != FormWindowState.Normal) return;
        static bool OnAScreen(Rectangle r)
        {
            foreach (var screen in Screen.AllScreens)
            {
                var overlap = Rectangle.Intersect(r, screen.WorkingArea);
                if (overlap.Width >= 100 && overlap.Height >= 50) return true;
            }
            return false;
        }
        if (OnAScreen(Bounds)) return;
        if (_boundsBeforeHide != Rectangle.Empty && OnAScreen(_boundsBeforeHide)) { Bounds = _boundsBeforeHide; return; }
        FitToScreen(center: true);
    }

    /// <summary>PDF and backup read the saved files: with edits pending, say they are left out.</summary>
    private bool ConfirmSavedFilesOnly(string what) => !_isDirty || CopyableMessageBox.Show(this,
        what + L.T(" usa i file salvati: le modifiche non ancora salvate non sono incluse.\n\nProseguire comunque?", " uses the saved files: changes not saved yet are not included.\n\nContinue anyway?"),
        L.T("Modifiche non salvate", "Unsaved changes"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private void BtnExportBackup_Click(object? sender, EventArgs e)
    {
        if (!ConfirmSavedFilesOnly(L.T("Il backup", "The backup"))) return;
        try
        {
            using var sfd = new SaveFileDialog
            {
                Title = L.T("Esporta il backup della configurazione OnlyWorkspace", "Export the OnlyWorkspace configuration backup"),
                Filter = L.T("Archivio Backup OnlyWorkspace (*.owbak)|*.owbak|Archivio ZIP (*.zip)|*.zip|Tutti i file (*.*)|*.*", "OnlyWorkspace backup archive (*.owbak)|*.owbak|ZIP archive (*.zip)|*.zip|All files (*.*)|*.*"),
                FileName = $"OnlyWorkspace_Backup_{DateTime.Now:yyyyMMdd_HHmm}.owbak",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                RestoreDirectory = true,
                AutoUpgradeEnabled = true,
                OverwritePrompt = true
            };

            if (sfd.ShowDialog(this) == DialogResult.OK)
            {
                ConfigurationBackupService.CreateBackup(_configDir, sfd.FileName);
                LogActivity(L.T("Backup esportato con successo in: ", "Backup exported successfully to: ") + sfd.FileName);
                CopyableMessageBox.Show(this, L.T("Backup completato con successo!\n\nFile: ", "Backup completed successfully!\n\nFile: ") + sfd.FileName, L.T("Backup completato", "Backup completed"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception ex)
        {
            CopyableMessageBox.Show(this, L.T("Backup non riuscito: ", "Backup failed: ") + ErrorText.For(ex), "Backup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            LogActivity(L.T("Errore creazione backup: ", "Error creating the backup: ") + ex.Message);
        }
    }

    private async void BtnImportRestore_Click(object? sender, EventArgs e)
    {
        try
        {
            using var ofd = new OpenFileDialog
            {
                Title = L.T("Seleziona Archivio Backup OnlyWorkspace", "Select OnlyWorkspace backup archive"),
                Filter = L.T("Archivio Backup (*.owbak;*.zip)|*.owbak;*.zip|Tutti i file (*.*)|*.*", "Backup archive (*.owbak;*.zip)|*.owbak;*.zip|All files (*.*)|*.*"),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                RestoreDirectory = true,
                AutoUpgradeEnabled = true,
                CheckFileExists = true
            };

            if (_isDirty && CopyableMessageBox.Show(this, L.T("Le modifiche non salvate andranno perse con il ripristino. Continuare?", "Unsaved changes will be lost with the restore. Continue?"),
                    L.T("Modifiche non salvate", "Unsaved changes"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            if (ofd.ShowDialog(this) == DialogResult.OK)
            {
                // Checked here so the reason is shown even when the restore runs elevated.
                ConfigurationBackupService.ValidateBackup(ofd.FileName, _configDir);

                var confirm = CopyableMessageBox.Show(
                    this,
                    L.T("Il ripristino sovrascriverà la configurazione e i segreti attuali.\nVuoi procedere?", "The restore will overwrite the current configuration and secrets.\nDo you want to proceed?"),
                    L.T("Conferma ripristino", "Confirm restore"),
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (confirm == DialogResult.Yes)
                {
                    var restore = await BackupRestoreFlow.Create(_configDir, RunElevatedAsync).RestoreAsync(ofd.FileName);
                    if (restore.Outcome != RestoreOutcome.Completed)
                    {
                        if (restore.Outcome == RestoreOutcome.Cancelled)
                            SetStatus(L.T("Ripristino annullato: autorizzazione amministratore non concessa.", "Restore cancelled: administrator authorization not granted."), Tone.Warning);
                        else
                            CopyableMessageBox.Show(this, L.T("Ripristino non riuscito: ", "Restore failed: ") + restore.Message, L.T("Ripristino", "Restore"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                        LogActivity(L.T("Ripristino non eseguito: ", "Restore not run: ") + restore.Message);
                        return;
                    }
                    LogActivity(L.T("Ripristino completato con successo da: ", "Restore completed successfully from: ") + ofd.FileName);
                    LoadActiveConfiguration();
                    CopyableMessageBox.Show(this, L.T("Ripristino completato con successo!\nLa configurazione attiva è stata aggiornata.", "Restore completed successfully!\nThe active configuration was updated."), L.T("Ripristino completato", "Restore completed"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }
        catch (Exception ex)
        {
            CopyableMessageBox.Show(this, L.T("Ripristino non riuscito: ", "Restore failed: ") + ErrorText.For(ex), L.T("Ripristino", "Restore"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            LogActivity(L.T("Errore ripristino backup: ", "Error restoring the backup: ") + ex.Message);
        }
    }

    private static StatusLight StateForTone(Tone tone) => tone == Tone.Success ? StatusLight.Ok : tone == Tone.Danger ? StatusLight.Error : tone == Tone.Warning ? StatusLight.Paused : StatusLight.Off;

    private void SetStatus(string msg, Tone tone = Tone.Muted, StatusLight? light = null)
    {
        _lblStatus.SetState(light ?? StateForTone(tone));
        _lblStatus.Text = msg;
        Theme.SetTone(_lblStatus, tone);
    }

    private void SetTestResult(string text, Tone tone, StatusLight? light = null)
    {
        _lblTestResult.SetState(light ?? StateForTone(tone));
        _lblTestResult.Text = text;
        Theme.SetTone(_lblTestResult, tone);
        // The edit surface retains the complete message even in a narrow layout.
        Tip(_lblTestResult, text);
    }

    private void LogActivity(string msg)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {msg}\r\n";
        _txtLog.AppendText(entry);
    }

    private void Tip(Control control, string text)
    {
        _tips.SetToolTip(control, text);
        if (control is SelectableLabel)
            foreach (Control child in control.Controls) _tips.SetToolTip(child, text);
    }

    /// <summary>Single-column auto-height stack of cards; lives in a scrolling panel.</summary>
    private static TableLayoutPanel NewStack()
    {
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        return stack;
    }

    /// <summary>Page that scrolls only when the window is too short for its cards.</summary>
    private static Panel ScrollPage(out TableLayoutPanel stack)
    {
        var page = new ScrollPanel();
        stack = NewStack();
        page.Controls.Add(stack);
        return page;
    }

    private static void AddStackRow(TableLayoutPanel stack, Control control)
    {
        int row = stack.RowCount++;
        stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        stack.Controls.Add(control, 0, row);
    }

    /// <summary>Grid of label | field | label | field: a row holds one field (spanning) or a pair.</summary>
    private TableLayoutPanel NewGrid()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 4 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        if (_batchGrids != null) { grid.SuspendLayout(); _batchGrids.Add(grid); }
        return grid;
    }

    /// <summary>Lays out the grids created by <paramref name="build"/> once at the end: each added row would otherwise relayout its whole grid (seconds per page).</summary>
    private void BuildBatched(Action build)
    {
        _batchGrids = new List<TableLayoutPanel>();
        try { build(); }
        finally
        {
            var grids = _batchGrids;
            _batchGrids = null;
            foreach (var grid in grids) grid.ResumeLayout(true);
        }
    }

    /// <summary>Titled card with a field grid, appended to the stack; returns the grid.</summary>
    private TableLayoutPanel AddGroup(TableLayoutPanel stack, string title)
    {
        var card = new Card(title) { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var grid = NewGrid();
        card.Controls.Add(grid);
        AddStackRow(stack, card);
        return grid;
    }

    /// <summary>
    /// Keeps a long description behind a «?» but never alone: the first sentence stays visible beside it
    /// (same pattern as the notes of the guided setup). A description that is one short sentence needs no «?».
    /// </summary>
    private void DescriptionHelp(Control description, string title)
    {
        var parent = description.Parent;
        if (parent == null) return;
        description.Visible = false;
        var lead = new SelectableLabel { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 6, 3) };
        Theme.SetTone(lead, Tone.Muted);
        var button = ContextHelp.Button(this, title, () => description.Text, _tips);
        void Refresh()
        {
            lead.Text = LeadOf(description.Text);
            lead.Visible = lead.Text.Length > 0;
            button.Visible = description.Text.Trim().Length > lead.Text.Length;
        }
        description.TextChanged += (_, _) => Refresh();
        Refresh();
        Tip(lead, description.Text.Length > 0 ? description.Text : title);
        parent.Controls.Add(lead);
        parent.Controls.Add(button);
        FitLead(parent, lead, button);
    }

    /// <summary>First sentence of a text, cut at a word when still long: the visible line beside a «?».</summary>
    internal static string LeadOf(string text)
    {
        text = text.Trim();
        int end = text.IndexOf(". ", StringComparison.Ordinal);
        string first = end > 0 ? text.Substring(0, end + 1) : text;
        if (first.Length <= 90) return first;
        int cut = first.LastIndexOf(' ', 87);
        return first.Substring(0, cut > 40 ? cut : 87).TrimEnd(',', ';', ':', ' ') + "…";
    }

    /// <summary>A visible lead with its «?» in one row: <paramref name="lead"/> wraps in what the grid leaves beside the button.</summary>
    private FlowLayoutPanel LeadWithHelp(string lead, string title, Func<string> detail)
    {
        var label = new SelectableLabel { Text = lead, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 6, 3) };
        Theme.SetTone(label, Tone.Muted);
        var button = ContextHelp.Button(this, title, detail, _tips);
        var row = Inline(label, button);
        Tip(label, detail());
        FitLead(row, label, button);
        return row;
    }

    private void FitLead(Control row, Label lead, Control button)
    {
        void Fit(object? sender, LayoutEventArgs e)
        {
            if (row.Parent is not TableLayoutPanel grid) return;
            int room = Math.Max(Ui.Px(this, 120), grid.ClientSize.Width - row.Left - row.Margin.Horizontal
                - (button.Visible ? button.Width + button.Margin.Horizontal : 0) - lead.Margin.Horizontal - Ui.Px(this, 8));
            if (lead.MaximumSize.Width != room) lead.MaximumSize = new Size(room, 0);
        }
        if (row.Parent is TableLayoutPanel now) now.Layout += Fit;
        else row.ParentChanged += (_, _) => { if (row.Parent is TableLayoutPanel grid) grid.Layout += Fit; };
    }

    private T AddRow<T>(TableLayoutPanel grid, string label, T field, string tip) where T : Control
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        AddCell(grid, label, field, tip, 0, row, 3);
        return field;
    }

    /// <summary>Two short fields on one row.</summary>
    private void AddPair(TableLayoutPanel grid, string label1, Control field1, string tip1, string label2, Control field2, string tip2)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        AddCell(grid, label1, field1, tip1, 0, row, 1);
        AddCell(grid, label2, field2, tip2, 2, row, 1);
    }

    /// <summary>Shows or hides a grid row made by AddRow: its label and its field cell.</summary>
    private static void SetRowVisible(Control field, bool visible)
    {
        Control cell = field;
        while (cell.Parent is not TableLayoutPanel && cell.Parent != null) cell = cell.Parent;
        if (cell.Parent is not TableLayoutPanel grid) return;
        int row = grid.GetRow(cell);
        foreach (Control control in grid.Controls)
            if (grid.GetRow(control) == row) control.Visible = visible;
    }

    private void AddCell(TableLayoutPanel grid, string label, Control field, string tip, int column, int row, int span)
    {
        // An empty label is a note under the field above: no label cell, so a hidden note leaves no gap.
        if (label.Length > 0)
        {
            var lbl = new SelectableLabel { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(column == 0 ? 0 : 24, 6, 10, 3) };
            // Same minimum label width in every group keeps the field column aligned across groups.
            // The second label of a pair gets one too: its field then lines up across groups as well.
            lbl.MinimumSize = new Size(column == 0 ? Metrics.ColumnLabelWide : Metrics.ColumnLabelNarrow, 0);
            grid.Controls.Add(lbl, column, row);
            Tip(lbl, tip);
        }
        Tip(field, tip);

        Control cell = field is ThemedTextBox box ? new InputFrame(box) : field;
        // A fixed-width field placed directly in the cell is clamped to the cell width, which is 0 while
        // the AutoSize grid is measured, and never grows back: an AutoSize flow wrapper keeps its width.
        bool stretches = (cell.Anchor & AnchorStyles.Right) != 0;
        if (!stretches && cell is not FlowLayoutPanel) cell = Inline(cell);
        if (cell is FlowLayoutPanel helpCell && label.Length > 0 && tip.Length > 100)
            helpCell.Controls.Add(ContextHelp.Button(this, label.TrimEnd(':').Length > 0 ? label.TrimEnd(':') : L.T("Dettagli", "Details"), () => tip, _tips));
        grid.Controls.Add(cell, column + 1, row);
        if (span > 1) grid.SetColumnSpan(cell, span);
    }

    /// <summary>A heading inside a card, so each set of tick boxes reads as its own group.</summary>
    private static void AddSubheading(TableLayoutPanel grid, string text)
    {
        var label = new SelectableLabel { Text = text, AutoSize = true, Margin = new Padding(0, Metrics.GroupSpacing, 3, 4), AccessibleRole = AccessibleRole.StaticText };
        Ui.SetFont(label, 9F, family: "Segoe UI Semibold");
        Theme.SetTone(label, Tone.Muted);
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(label, 0, row);
        grid.SetColumnSpan(label, grid.ColumnCount);
    }

    private T AddWide<T>(TableLayoutPanel grid, T field, string tip, string? lead = null) where T : Control
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Control shown = field;
        // A long label stays behind a «?», with a short line visible beside it.
        if (field is SelectableLabel && field.Text.Length > 100)
            shown = LeadWithHelp(lead ?? LeadOf(field.Text), L.T("Informazioni", "About"), () => field.Text);
        grid.Controls.Add(shown, 0, row);
        grid.SetColumnSpan(shown, grid.ColumnCount);
        Tip(field, tip);
        return field;
    }

    private static FlowLayoutPanel Inline(params Control[] controls)
    {
        var flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Left
        };
        flow.Controls.AddRange(controls);
        return flow;
    }

    /// <summary>Row whose first control takes the free width, with a fixed control at its right.</summary>
    private static TableLayoutPanel FillRow(Control fill, Control right)
    {
        var row = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = Padding.Empty, Anchor = AnchorStyles.Left | AnchorStyles.Right };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(fill, 0, 0);
        row.Controls.Add(right, 1, 0);
        return row;
    }

    private static ThemedTextBox StretchTextBox() => new() { Width = 320, Anchor = AnchorStyles.Left | AnchorStyles.Right };

    private static ThemedComboBox Combo(int width) => new() { Width = width, Anchor = AnchorStyles.Left };

    private static ThemedNumeric Numeric(int min, int max, int value, int increment) =>
        new() { Width = 100, Minimum = min, Maximum = max, Value = value, Increment = increment, ThousandsSeparator = true, Anchor = AnchorStyles.Left };

    private static void SetNumeric(NumericUpDown numeric, decimal value) =>
        numeric.Value = Math.Max(numeric.Minimum, Math.Min(numeric.Maximum, value));

    /// <summary>The main command of a card or of the footer: the common size, a gap on its left.</summary>
    private static FlatButton PrimaryButton(string text) => Metrics.DialogButton(new FlatButton { Text = text, Kind = ButtonKind.Primary });

    /// <summary>A command in a page, in a row read left to right: the common size, gaps on its right and below.</summary>
    private static FlatButton SecondaryButton(string text) => Metrics.CommandButton(new FlatButton { Text = text });

    private sealed class ProfileItem
    {
        private readonly Func<LlmProfileConfig, bool> _isDefault;
        public LlmProfileConfig Profile { get; }

        public ProfileItem(LlmProfileConfig profile, Func<LlmProfileConfig, bool> isDefault)
        {
            Profile = profile;
            _isDefault = isDefault;
        }

        public string Name => string.IsNullOrWhiteSpace(Profile.DisplayName) ? Profile.Id : Profile.DisplayName;
        public bool IsDefault => _isDefault(Profile);

        // Read by screen readers; the list draws Name and a star.
        public override string ToString() => Name + (IsDefault ? "  ★ predefinito" : "");
    }

    /// <summary>Entry of the default-profile combo: "Name (id)".</summary>
    private sealed class DefaultChoice
    {
        public LlmProfileConfig Profile { get; }
        public DefaultChoice(LlmProfileConfig profile) => Profile = profile;
        public override string ToString() =>
            string.IsNullOrWhiteSpace(Profile.DisplayName) || Profile.DisplayName == Profile.Id ? Profile.Id : $"{Profile.DisplayName} ({Profile.Id})";
    }
}
