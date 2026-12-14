using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Infrastructure.Archive;
using OnlyWorkspace.Infrastructure.Logging;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

public sealed class ArchiveSearchForm : Form
{
    private const int PageSize = 50;
    private readonly ThemedComboBox _profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    // No label precedes it: the cue banner is not a name for screen readers.
    private readonly ThemedTextBox _query = new() { Width = 320, Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = L.T("Cerca nell'archivio", "Search the archive") };
    private readonly ThemedTextBox _amountMin = new() { Width = 105, Name = "FactAmountMin", AccessibleName = L.T("Importo minimo", "Minimum amount") };
    private readonly ThemedTextBox _amountMax = new() { Width = 105, Name = "FactAmountMax", AccessibleName = L.T("Importo massimo", "Maximum amount") };
    private readonly ThemedTextBox _currency = new() { Width = 60, Name = "FactCurrency", AccessibleName = L.T("Valuta", "Currency") };
    private readonly DateFilterBox _dueFrom = new("FactDueFrom", L.T("Scadenza dal", "Deadline from"));
    private readonly DateFilterBox _dueTo = new("FactDueTo", L.T("Scadenza al", "Deadline to"));
    private const int StatusRefreshMs = 5000;
    private readonly DataGridView _results = Grid();
    // Same figures as the Stato screen of the Outlook pane (ArchiveMetrics).
    private readonly DataGridView _metrics = Grid();
    private readonly DataGridView _stores = Grid();
    private readonly Label _status = new SelectableLabel { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, 6) };
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = StatusRefreshMs };
    private readonly ToolTip _tips = new() { AutoPopDelay = 20000, InitialDelay = 400, ReshowDelay = 100 };
    private readonly ThemedTextBox _preview = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, WordWrap = true };
    private readonly FlatButton _next = Command(L.T("Successivi ›", "Next ›"));
    private readonly FlatButton _previous = Command("‹ Precedenti");
    private readonly FlatButton _pause = Command(L.T("Pausa", "Pause"));
    private readonly FlatButton _original = Command(L.T("Recupera testo originale", "Retrieve original text"));
    private readonly FlatButton _flow = Command(L.T("Ricostruisci la pratica", "Rebuild the case"));
    private readonly FlatButton _cancel = Command(L.T("Annulla recupero", "Cancel retrieval"));
    private readonly FlatButton _sync = Command(L.T("Aggiorna da Outlook", "Update from Outlook"));
    private readonly Label _searchStatus = new SelectableLabel { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 4, 0, 6), Text = L.T("Scegli un profilo e cerca nell'archivio.", "Choose a profile and search the archive.") };
    private readonly Label _maintenanceStatus = new SelectableLabel { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 2, 0, 0), Text = L.T("Nessuna manutenzione in corso.", "No maintenance in progress.") };
    // Pages without the system tab strip: the themed bar above switches them.
    private readonly TabControl _tabs = new PageHost { Dock = DockStyle.Fill, Appearance = TabAppearance.Buttons, SizeMode = TabSizeMode.Fixed, ItemSize = new Size(0, 1), TabStop = false, Margin = Padding.Empty };
    private readonly SegmentedBar _sections = new(L.T("Ricerca", "Search"), L.T("Stato e sincronizzazione", "Status and sync"), L.T("Manutenzione", "Maintenance"));
    private readonly SplitContainer _searchSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 8 };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Control> _commands = new();
    private TableLayoutPanel _maintenanceLayout = new();
    private readonly string? _archiveDirectory;
    private bool _disposed;
    private CancellationTokenSource? _retrieval;
    private bool _retrievalCancelled;
    private IReadOnlyList<ArchiveHit> _hits = Array.Empty<ArchiveHit>();
    private int _offset;
    private bool _loadingProfiles;
    private bool _busy;
    private bool _paused;
    private bool _outlookConnected;
    private int _searchVersion;
    private ArchiveClient? Client => _profiles.SelectedItem is string profile ? new ArchiveClient(profile, _archiveDirectory, lifetime: _lifetime.Token) : null;

    public ArchiveSearchForm() : this(true) { }

    public ArchiveSearchForm(bool refreshOnShow) : this(refreshOnShow, null) { }

    internal ArchiveSearchForm(bool refreshOnShow, string? archiveDirectory)
    {
        _archiveDirectory = archiveDirectory;
        Text = L.T("OnlyWorkspace – Ricerca e sincronizzazione archivio", "OnlyWorkspace – Archive search and sync");
        Icon = Services.AppIconHelper.GetAppIcon();
        Font = new Font("Segoe UI", 9F);
        Size = new Size(1000, 720);
        MinimumSize = Metrics.SearchWindowMin;
        _sync.AccessibleDescription = L.T("Avvia un nuovo controllo delle cassette quando Outlook è aperto", "Start a new check of the mailboxes when Outlook is open");
        _cancel.Enabled = false;
        var search = Command(L.T("Cerca", "Search"));
        search.Kind = ButtonKind.Primary;
        search.MinimumSize = new Size(Metrics.ButtonMinWidth, Metrics.ButtonHeight);
        var refresh = Command(L.T("Aggiorna stato", "Refresh status"));
        var optimize = Command(L.T("Ottimizza indice", "Optimize index"));
        // Not destructive (nothing is deleted, the archive only pauses): red is kept for actions that lose data.
        var compact = Command(L.T("Compatta database", "Compact database"));
        _commands.AddRange(new Control[] { _profiles, _query, search, _previous, _next, refresh, _sync, optimize, compact, _pause, _original, _flow, _cancel });
        foreach (var (control, tip) in new (Control, string)[]
        {
            (_profiles, L.T("Ogni profilo di Outlook ha un proprio archivio: scegli quello in cui cercare e di cui vedere lo stato.", "Each Outlook profile has its own archive: choose the one to search and whose status to see.")),
            (_query, L.T("Parole del testo, dell'oggetto o del mittente. Cerca nell'archivio di questo PC, anche con Outlook chiuso; Invio avvia la ricerca.", "Words of the text, the subject or the sender. Searches the archive on this PC, even with Outlook closed; Enter starts the search.")),
            (search, L.T("Cerca le parole nell'archivio del profilo scelto. Non invia nulla a servizi esterni.", "Searches the words in the archive of the chosen profile. Sends nothing to external services.")),
            (_previous, L.T("Risultati precedenti della stessa ricerca.", "Previous results of the same search.")),
            (_next, L.T("Altri risultati della stessa ricerca.", "More results of the same search.")),
            (_results, L.T("Email trovate nell'archivio. Selezionane una per vederne l'anteprima; «Copertura» dice se il testo è stato indicizzato.", "Emails found in the archive. Select one to see its preview; «Coverage» says whether the text was indexed.")),
            (_preview, L.T("Anteprima dell'email selezionata o, dopo «Recupera testo originale», il testo integrale acquisito.", "Preview of the selected email or, after «Retrieve original text», the full acquired text.")),
            (_original, L.T("Mostra il testo acquisito anche a Outlook chiuso; se manca lo richiede a Outlook.", "Shows the acquired text even with Outlook closed; if it is missing, asks Outlook for it.")),
            (_flow, L.T("Mostra in ordine di data le email collegate a quella selezionata (stessa conversazione o risposte).", "Shows in date order the emails linked to the selected one (same conversation or replies).")),
            (_cancel, L.T("Annulla il recupero del testo originale in corso.", "Cancels the retrieval of the original text in progress.")),
            (refresh, L.T("Rilegge subito i numeri dell'archivio (si aggiornano comunque ogni 5 secondi).", "Reads the archive figures again now (they refresh every 5 seconds anyway).")),
            (_sync, L.T("Chiede a Outlook, se aperto, un nuovo controllo delle cassette: email nuove, spostate o eliminate.", "Asks Outlook, if open, for a new check of the mailboxes: new, moved or deleted emails.")),
            (_pause, L.T("Sospende o riprende la lettura delle cassette in background. La ricerca resta disponibile.", "Pauses or resumes reading the mailboxes in the background. Search stays available.")),
            (_metrics, L.T("Numeri dell'archivio: email lette, testi indicizzati, spazio su disco. Gli stessi del pannello Stato del riquadro.", "Archive figures: emails read, texts indexed, disk space. The same as the Status panel of the pane.")),
            (_stores, L.T("Una riga per cassetta di Outlook: quante email sono archiviate, quanto testo è indicizzato e l'ultimo controllo completo.", "One row per Outlook mailbox: how many emails are archived, how much text is indexed and the last full check.")),
            (optimize, L.T("Riorganizza l'indice di ricerca per renderlo più rapido. Non cambia nulla in Outlook; durante l'operazione l'archivio è in pausa.", "Reorganizes the search index to make it faster. Changes nothing in Outlook; during the operation the archive is paused.")),
            (compact, L.T("Recupera lo spazio libero nel database (per esempio dopo aver tolto una cassetta). Richiede su disco circa il doppio del database e può durare minuti; l'archivio resta in pausa.", "Recovers free space in the database (for example after removing a mailbox). Needs about twice the database on disk and can take minutes; the archive stays paused.")),
            (_sections, L.T("Ricerca nell'archivio, stato della raccolta delle email e operazioni di manutenzione.", "Archive search, email collection status and maintenance operations."))
        })
            _tips.SetToolTip(control, tip);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16, 12, 16, 12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var profileBar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
        profileBar.Controls.Add(new SelectableLabel { Text = L.T("Archivio del profilo Outlook", "Outlook profile archive"), AutoSize = true, Margin = new Padding(0, 6, 10, 0) });
        profileBar.Controls.Add(_profiles);
        layout.Controls.Add(profileBar, 0, 0);
        layout.Controls.Add(_sections, 0, 1);
        _sections.SelectedIndexChanged += (_, _) => _tabs.SelectedIndex = _sections.SelectedIndex;
        _tabs.SelectedIndexChanged += (_, _) => { _sections.Select(_tabs.SelectedIndex); Ui.ShowView(_tabs.SelectedTab); };

        var searchPage = new TabPage(L.T("Ricerca", "Search")) { Name = "ArchiveSearchTab", Padding = new Padding(0, 6, 0, 0), AutoScroll = true };
        var searchLayout = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent);
        searchLayout.Dock = DockStyle.Top;
        searchLayout.MinimumSize = new Size(0, Metrics.SearchLayoutMinHeight);
        searchPage.Layout += (_, _) =>
        {
            int height = Math.Max(searchPage.ClientSize.Height - searchPage.Padding.Vertical, searchLayout.MinimumSize.Height);
            if (searchLayout.Height != height) searchLayout.Height = height;
        };
        var searchBar = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6) };
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchBar.Controls.Add(new InputFrame(_query) { Margin = new Padding(0, 2, 8, 0) }, 0, 0);
        searchBar.Controls.Add(search, 1, 0);
        // Not docked: a docked auto-sized flow is measured at the width of its cell and keeps the tall wrap of the first layout.
        var factBar = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Top, WrapContents = true, Margin = Padding.Empty, Name = "FactFilters" };
        foreach (var pair in new (string Text, Control Input)[] { (L.T("Importo da", "Amount from"), _amountMin), (L.T("a", "to"), _amountMax), (L.T("Valuta", "Currency"), _currency), (L.T("Scadenza dal", "Deadline from"), _dueFrom), (L.T("al", "to"), _dueTo) })
        {
            var field = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 10, 6) };
            field.Controls.Add(new SelectableLabel { Text = pair.Text, AutoSize = true, Margin = new Padding(0, 5, 5, 0) });
            field.Controls.Add(pair.Input); factBar.Controls.Add(field);
        }
        var resetFacts = Command(L.T("Azzera filtri", "Clear filters"));
        resetFacts.Click += async (_, _) => { _amountMin.Clear(); _amountMax.Clear(); _currency.Clear(); _dueFrom.Checked = false; _dueTo.Checked = false; await GuardAsync(() => SearchAsync(true)); };
        factBar.Controls.Add(resetFacts);
        _tips.SetToolTip(_amountMin, L.T("Importo esatto o minimo presente nel testo. Per esempio 1000,00. I valori ambigui non sono inclusi.", "Exact or minimum amount in the text. For example 1000.00. Ambiguous values are not included."));
        _tips.SetToolTip(_amountMax, L.T("Importo massimo incluso, nella stessa valuta. Vuoto non imposta un massimo.", "Maximum amount included, in the same currency. Empty sets no maximum."));
        _tips.SetToolTip(_currency, L.T("Codice come EUR, USD o GBP; vuoto cerca anche importi senza valuta determinabile. Nessuna conversione.", "Code such as EUR, USD or GBP; empty also finds amounts without a determinable currency. No conversion."));
        foreach (var (box, tip) in new[] { (_dueFrom, L.T("Prima scadenza cercata nel testo, nel formato gg/mm/aaaa. Vuoto non applica il filtro. Non è la data di ricezione dell'email.", "First deadline searched in the text, in the format dd/mm/yyyy. Empty applies no filter. It is not the date the email was received.")),
                                           (_dueTo, L.T("Ultima scadenza inclusa, nel formato gg/mm/aaaa. Vuoto non applica il filtro.", "Last deadline included, in the format dd/mm/yyyy. Empty applies no filter.")) })
        { _tips.SetToolTip(box, tip); _tips.SetToolTip(box.Input, tip); }
        _tips.SetToolTip(resetFacts, L.T("Toglie i filtri su importi e scadenze e ripete la ricerca locale. Non cambia dati o configurazione.", "Removes the filters on amounts and deadlines and repeats the local search. Changes no data or configuration."));
        _commands.Add(factBar);
        // Amount and due-date filters only matter for invoices: folded away until asked for, with a hint when one is set.
        var factToggle = Command(L.T("Filtri su importi e scadenze ▸", "Filters on amounts and deadlines ▸"));
        factToggle.Name = "FactFiltersToggle";
        factToggle.AccessibleName = L.T("Filtri su importi e scadenze", "Filters on amounts and deadlines");
        _tips.SetToolTip(factToggle, L.T("Mostra o nasconde i filtri su importi, valuta e scadenze trovati nel testo delle email.", "Shows or hides the filters on amounts, currency and deadlines found in the email text."));
        factBar.Visible = false;
        void UpdateFactToggle()
        {
            bool active = _amountMin.Text.Length > 0 || _amountMax.Text.Length > 0 || _currency.Text.Length > 0 || _dueFrom.Checked || _dueTo.Checked;
            factToggle.Text = L.T("Filtri su importi e scadenze", "Filters on amounts and deadlines") + (active ? L.T(" (attivi)", " (active)") : string.Empty) + (factBar.Visible ? " ▾" : " ▸");
            factToggle.AccessibleDescription = factBar.Visible ? L.T("Espanso", "Expanded") : L.T("Compresso", "Collapsed");
        }
        factToggle.Click += (_, _) =>
        {
            factBar.Visible = !factBar.Visible;
            factBar.Tag = factBar.Visible;
            UpdateFactToggle();
            FitFactRow(factBar, searchLayout);
        };
        foreach (var box in new[] { _amountMin, _amountMax, _currency }) box.TextChanged += (_, _) => UpdateFactToggle();
        foreach (var picker in new[] { _dueFrom, _dueTo }) picker.ValueChanged += (_, _) => UpdateFactToggle();
        // The screen reader hears «Compresso» from the first display, not only after a click (INT03).
        UpdateFactToggle();
        _commands.Add(factToggle);
        var searchControls = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize);
        // A Fill-docked table does not grow its parent's AutoSize row when the folded filters open: it sizes itself and the row follows.
        searchControls.Dock = DockStyle.None;
        searchControls.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        searchControls.AutoSize = true;
        searchControls.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        searchControls.Controls.Add(searchBar, 0, 0); searchControls.Controls.Add(factToggle, 0, 1); searchControls.Controls.Add(factBar, 0, 2);
        searchLayout.Controls.Add(searchControls, 0, 0);
        var searchNote = Note(L.T("Cerca nell'indice anche a Outlook chiuso. Seleziona un risultato per l'anteprima; il testo acquisito è disponibile anche a Outlook chiuso.", "Searches the index even with Outlook closed. Select a result for the preview; the acquired text is available even with Outlook closed."));
        searchLayout.Controls.Add(searchNote, 0, 1);
        searchLayout.Layout += (_, _) =>
        {
            int width = Math.Max(1, searchLayout.ClientSize.Width - searchLayout.Padding.Horizontal);
            foreach (Control wrapping in new Control[] { factBar, searchNote, _searchStatus })
                if (wrapping.MaximumSize.Width != width) { wrapping.MaximumSize = new Size(width, 0); if (wrapping == factBar) FitFactRow(factBar, searchLayout); }
        };
        searchLayout.Controls.Add(_searchStatus, 0, 2);
        var resultsCard = new Card(L.T("Risultati nell'indice", "Results in the index")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var paging = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        paging.Controls.AddRange(new Control[] { _next, _previous });
        resultsCard.Controls.Add(_results);
        resultsCard.Controls.Add(paging);
        var previewCard = new Card(L.T("Anteprima o testo originale", "Preview or original text")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var resultActions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 6, 0, 0) };
        resultActions.Controls.AddRange(new Control[] { _original, _flow, _cancel });
        previewCard.Controls.Add(_preview);
        previewCard.Controls.Add(resultActions);
        // The results list is what is read first: it gets most of the height once, then the user's own splitter position stays.
        bool splitPlaced = false;
        _searchSplit.SizeChanged += (_, _) =>
        {
            int room = _searchSplit.Height - _searchSplit.SplitterWidth;
            if (splitPlaced || room < Ui.Px(this, 260)) return;
            splitPlaced = true;
            // Results first, but the preview keeps enough height for several lines and its buttons.
            _searchSplit.SplitterDistance = Math.Min((int)(room * 0.6), room - Ui.Px(this, 130));
        };
        _searchSplit.Panel1.Controls.Add(resultsCard);
        _searchSplit.Panel2.Controls.Add(previewCard);
        searchLayout.Controls.Add(_searchSplit, 0, 3);
        searchPage.Controls.Add(searchLayout);

        var statePage = new TabPage(L.T("Stato e sincronizzazione", "Status and sync")) { Name = "ArchiveStateTab", Padding = new Padding(0, 6, 0, 0) };
        var stateLayout = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.Percent);
        // The figures first: all their rows fit, the mailbox list scrolls if long.
        stateLayout.RowStyles[3] = new RowStyle(SizeType.Percent, 60);
        stateLayout.RowStyles[4] = new RowStyle(SizeType.Percent, 40);
        stateLayout.Controls.Add(Note(L.T("I valori si aggiornano ogni 5 secondi. Aggiorna da Outlook richiede una nuova scansione (Outlook aperto); Pausa sospende la scansione.", "The values refresh every 5 seconds. Update from Outlook asks for a new scan (Outlook open); Pause suspends the scan.")), 0, 0);
        var stateActions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
        stateActions.Controls.AddRange(new Control[] { refresh, _sync, _pause });
        stateLayout.Controls.Add(stateActions, 0, 1);
        stateLayout.Controls.Add(_status, 0, 2);
        var statusCard = new Card(L.T("Stato dell'archivio", "Archive status")) { Dock = DockStyle.Fill };
        statusCard.Controls.Add(_metrics);
        stateLayout.Controls.Add(statusCard, 0, 3);
        var coverageCard = new Card(L.T("Cassette", "Mailboxes")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        coverageCard.Controls.Add(_stores);
        stateLayout.Controls.Add(coverageCard, 0, 4);
        statePage.Controls.Add(stateLayout);

        var maintenancePage = new TabPage(L.T("Manutenzione", "Maintenance")) { Name = "ArchiveMaintenanceTab", Padding = new Padding(0, 6, 0, 0) };
        var maintenanceLayout = _maintenanceLayout = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent);
        maintenanceLayout.AutoScroll = true;
        maintenanceLayout.Controls.Add(ActionCard(L.T("Ottimizza indice", "Optimize index"), L.T("Aggiorna le strutture di ricerca dell'archivio. Le email in Outlook non vengono modificate.", "Updates the archive's search structures. The emails in Outlook are not changed."), optimize), 0, 0);
        maintenanceLayout.Controls.Add(ActionCard(L.T("Compatta database", "Compact database"), L.T("Riduce lo spazio occupato dal database. Può richiedere tempo e spazio temporaneo; nel frattempo l'archivio risulta in pausa.", "Reduces the space used by the database. It can take time and temporary space; meanwhile the archive shows as paused."), compact), 0, 1);
        maintenanceLayout.Controls.Add(_maintenanceStatus, 0, 2);
        maintenancePage.Controls.Add(maintenanceLayout);

        _tabs.TabPages.AddRange(new[] { searchPage, statePage, maintenancePage });
        // Pages create their handle when first shown: the dark scroll bars are applied then, not only at theme changes.
        foreach (var page in new Control[] { searchPage, maintenanceLayout }) page.HandleCreated += (_, _) => Theme.ApplyScrollBars(page);
        layout.Controls.Add(_tabs, 0, 2);
        Controls.Add(layout);
        foreach (var name in new[] { L.T("Data", "Date"), L.T("Oggetto", "Subject"), L.T("Mittente", "Sender"), L.T("Copertura", "Coverage") }) _results.Columns.Add(name, name);
        _results.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        _results.Columns[0].FillWeight = 25;
        _results.Columns[1].FillWeight = 90;
        _results.Columns[2].FillWeight = 50;
        _results.Columns[3].FillWeight = 55;
        Columns(_metrics, (L.T("Voce", "Item"), 70, false), (L.T("Completati", "Done"), 40, true), (L.T("Totale", "Total"), 35, true), ("%", 25, true), (L.T("Restano", "Left"), 35, true), (L.T("Non leggibili", "Not readable"), 50, true));
        // Same headers and tooltips as the pane's progress table (TaskPane.html).
        _metrics.Columns[1].HeaderCell.ToolTipText = L.T("Elementi già completati", "Items already done");
        _metrics.Columns[3].HeaderCell.ToolTipText = L.T("Percentuale sugli elementi leggibili; non include la colonna Non leggibili", "Percentage of readable items; does not include the Not readable column");
        _metrics.Columns[5].HeaderCell.ToolTipText = L.T("Non leggibili, esclusi o falliti", "Not readable, excluded or failed");
        Columns(_stores, (L.T("Cassetta", "Mailbox"), 100, false), (L.T("Stato", "Status"), 65, false), ("Email", 30, true), (L.T("Testi %", "Texts %"), 28, true), (L.T("Restano", "Left"), 30, true), (L.T("Allegati", "Attachments"), 32, true),
            (L.T("Cartelle", "Folders"), 30, true), (L.T("Ultimo controllo", "Last check"), 55, true), (L.T("Errore", "Error"), 55, false));
        EmptyHint(_results, L.T("Nessuna email da mostrare. Scrivi una ricerca e premi Cerca.", "No email to show. Type a search and press Search."));
        EmptyHint(_metrics, L.T("Nessun dato: scegli un profilo con un archivio.", "No data: choose a profile with an archive."));
        EmptyHint(_stores, L.T("Nessuna cassetta archiviata per questo profilo.", "No mailbox archived for this profile."));
        // The reason of a failed mailbox is the point of the column: it wraps (rows grow) and the full text is in the tooltip.
        _stores.Columns[8].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        // Mailbox name and state wrap too (#260): at the minimum size they grow the row instead of ending in an ellipsis.
        _stores.Columns[0].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _stores.Columns[1].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        Ui.ScaleFromDesignDpi(this);
        void MatchMinimumSize() => MinimumSize = new Size(Ui.Px(this, Metrics.SearchWindowMin.Width), Ui.Px(this, Metrics.SearchWindowMin.Height));
        Load += (_, _) => MatchMinimumSize();
        DpiChanged += (_, _) => MatchMinimumSize();
        FontChanged += (_, _) => MatchMinimumSize();
        DisabledControlTips.Attach(this, _tips);
        search.Click += async (_, _) => await GuardAsync(() => SearchAsync(reset: true));
        _query.HandleCreated += (_, _) => SendMessage(_query.Handle, EmSetCueBanner, (IntPtr)1, L.T("Cerca nell'archivio: parole, mittente, oggetto…", "Search the archive: words, sender, subject…"));
        _query.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await GuardAsync(() => SearchAsync(reset: true)); } };
        _profiles.SelectedIndexChanged += async (_, _) => { if (!_loadingProfiles) await GuardAsync(() => SearchAsync(reset: true)); };
        _previous.Click += async (_, _) => { _offset = Math.Max(0, _offset - PageSize); await GuardAsync(() => SearchAsync()); };
        _next.Click += async (_, _) => { _offset += PageSize; await GuardAsync(() => SearchAsync()); };
        refresh.Click += async (_, _) => await GuardAsync(RefreshAsync);
        _sync.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (Client is { } client && _outlookConnected)
            {
                await client.SyncNowAsync();
                await RefreshAsync();
                _status.Text = L.T("Aggiornamento richiesto a Outlook. La copertura cambia quando il nuovo inventario termina.", "Update requested from Outlook. Coverage changes when the new inventory finishes.") + Environment.NewLine + _status.Text;
            }
        });
        optimize.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (Client is { } client)
            {
                _status.Text = L.T("Ottimizzazione indice in corso…", "Optimizing the index…");
                _maintenanceStatus.Text = _status.Text;
                await client.OptimizeIndexAsync(_lifetime.Token);
                await RefreshAsync();
                _maintenanceStatus.Text = L.T("Ottimizzazione completata.", "Optimization completed.");
            }
        });
        compact.Click += async (_, _) => await GuardAsync(async () =>
        {
            // Minutes of work with the archive paused and twice its size on disk: asked first.
            if (CopyableMessageBox.Show(this, L.T("Compattare il database dell'archivio?\n\nPuò richiedere alcuni minuti, durante i quali l'archivio è in pausa, ", "Compact the archive database?\n\nIt can take a few minutes, during which the archive is paused, ") +
                    L.T("e serve spazio libero pari a circa il doppio della sua dimensione.", "and it needs free space of about twice its size."), L.T("Compatta database", "Compact database"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, L.T("Compatta", "Compact"), L.T("Annulla", "Cancel")) != DialogResult.Yes) return;
            if (Client is { } client)
            {
                _status.Text = L.T("Compattazione database in corso…", "Compacting the database…");
                _maintenanceStatus.Text = _status.Text;
                await client.CompactAsync(_lifetime.Token);
                await RefreshAsync();
                _maintenanceStatus.Text = L.T("Compattazione completata.", "Compaction completed.");
            }
        });
        _pause.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (Client is { } client) { await client.SetMetaAsync("paused", _paused ? null : "1"); await RefreshAsync(); }
        });
        _results.SelectionChanged += (_, _) => ShowPreview();
        _original.Click += async (_, _) => await GuardAsync(RetrieveOriginalAsync);
        _flow.Click += async (_, _) => await GuardAsync(ShowFlowAsync);
        // Live figures while the state page is on screen; a running command is never interrupted.
        _statusTimer.Tick += async (_, _) =>
        {
            if (_busy || !Visible || _tabs.SelectedIndex != 1 || Client is not { } client) return;
            try { await ShowStatusAsync(client); }
            catch (Exception ex) { OnlyWorkspaceLog.Logger.Debug(ex, "Archive status refresh failed"); }
        };
        _statusTimer.Start();
        _cancel.Click += (_, _) => { if (_retrieval is { } running) { _retrievalCancelled = true; running.Cancel(); } };
        if (refreshOnShow) Shown += async (_, _) => await GuardAsync(RefreshAsync);
        Theme.Watch();
        Theme.Changed += OnThemeChanged;
        ApplyTheme();
        SetPaging();
    }

    private async Task GuardAsync(Func<Task> action)
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        _busy = true;
        foreach (Control control in _commands) if (!ReferenceEquals(control, _cancel)) control.Enabled = false;
        try { await action(); }
        // Only Annulla of the retrieval says «annullato» (RetrieveOriginalAsync); anything else ran out of time.
        catch (OperationCanceledException) { if (!_lifetime.IsCancellationRequested) { _status.Text = L.T("Operazione non completata in tempo: riprova.", "Operation not completed in time: try again."); _searchStatus.Text = _status.Text; } }
        catch (Exception ex)
        {
            OnlyWorkspaceLog.Logger.Warning(ex, "Archive search operation failed");
            if (!_lifetime.IsCancellationRequested) _status.Text = L.T("Operazione non riuscita: ", "Operation failed: ") + ErrorText.For(ex);
            if (!_lifetime.IsCancellationRequested && _tabs.SelectedIndex == 0) _searchStatus.Text = _status.Text;
            if (!_lifetime.IsCancellationRequested && _tabs.SelectedIndex == 2) _maintenanceStatus.Text = _status.Text;
        }
        finally
        {
            _busy = false;
            if (!_lifetime.IsCancellationRequested)
            {
                foreach (Control control in _commands) if (!ReferenceEquals(control, _cancel)) control.Enabled = true;
                SetPaging();
            }
        }
    }

    private async Task RefreshAsync()
    {
        var statuses = await new ArchiveClient(string.Empty, _archiveDirectory, lifetime: _lifetime.Token).ProfilesAsync();
        if (_lifetime.IsCancellationRequested) return;
        string? chosen = _profiles.SelectedItem as string;
        _loadingProfiles = true;
        try
        {
            _profiles.Items.Clear();
            foreach (var state in statuses.Where(s => s.Phase != "error" || s.LastOutlookUtc.HasValue)) _profiles.Items.Add(state.Profile);
            if (_profiles.Items.Count > 0) _profiles.SelectedItem = chosen != null && _profiles.Items.Contains(chosen) ? chosen : _profiles.Items[0];
        }
        finally { _loadingProfiles = false; }
        if (_profiles.Items.Count == 0)
        {
            _outlookConnected = false;
            _status.Text = statuses.Count == 0 ? L.T("Nessun archivio collegato. Apri Outlook: l'archivio si crea da sé quando è consentito.", "No archive connected. Open Outlook: the archive is created by itself when allowed.") : string.Join(Environment.NewLine, statuses.Select(s => s.Error));
            _searchStatus.Text = _status.Text;
            _hits = Array.Empty<ArchiveHit>();
            _results.Rows.Clear();
            _preview.Clear();
            _metrics.Rows.Clear();
            _stores.Rows.Clear();
            SetPaging();
            return;
        }
        await SearchAsync(reset: chosen != _profiles.SelectedItem as string);
    }

    private async Task SearchAsync(bool reset = false)
    {
        if (Client is not { } client) return;
        if (reset) _offset = 0;
        int version = ++_searchVersion;
        // The profile's saved mailbox choice: an excluded mailbox is not shown before the purge removes it (#53).
        var query = CreateQuery(ArchiveScope.ParseStores(await client.GetMetaAsync(ArchiveScope.StoresKey, _lifetime.Token)));
        _searchStatus.Text = L.T("Ricerca in corso…", "Searching…");
        var hits = await client.SearchAsync(query);
        if (_lifetime.IsCancellationRequested || version != _searchVersion) return;
        _hits = hits;
        _results.Rows.Clear();
        foreach (var hit in hits) _results.Rows.Add(hit.ReceivedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), hit.Subject, hit.SenderAddress, Coverage(hit));
        await ShowStatusAsync(client);
        if (_lifetime.IsCancellationRequested || version != _searchVersion) return;
        var facts = await client.GetFactProgressAsync(_lifetime.Token);
        if (_lifetime.IsCancellationRequested || version != _searchVersion) return;
        _searchStatus.Text = ResultCount(hits.Count, _offset) + " · " + (_outlookConnected ? L.T("Outlook collegato", "Outlook connected") : L.T("Outlook non collegato: cerca nell'archivio locale", "Outlook not connected: searching the local archive")) + FactCoverage(facts);
        ShowPreview();
    }

    /// <summary>Zero results suggest the next step instead of a bare «0 risultati».</summary>
    internal static string ResultCount(int count, int offset) =>
        count > 0 ? count + L.T(" risultati nella pagina", " results on the page")
        : offset > 0 ? L.T("Nessun altro risultato", "No more results")
        : L.T("Nessun risultato: prova con meno parole o togli un filtro", "No results: try fewer words or remove a filter");

    /// <param name="stores">Mailboxes the query may read; none when not given.</param>
    internal ArchiveQuery CreateQuery(StoreScope? stores = null)
    {
        decimal? Amount(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string? normalized = ArchiveFactExtractor.NormalizeAmount(value.Trim());
            if (normalized == null) throw new ArgumentException(L.T("Importo non valido o ambiguo. Usa per esempio 1000,00.", "Invalid or ambiguous amount. Use for example 1000.00."));
            return decimal.Parse(normalized, CultureInfo.InvariantCulture);
        }
        var query = new ArchiveQuery { Text = _query.Text, Max = PageSize, Offset = _offset, IncludeFacts = true, Stores = stores ?? StoreScope.None() };
        decimal? min = Amount(_amountMin.Text), max = Amount(_amountMax.Text);
        if (min > max) throw new ArgumentException(L.T("L'importo minimo supera il massimo.", "The minimum amount exceeds the maximum."));
        string currency = _currency.Text.Trim().ToUpperInvariant();
        if (currency.Length > 0 && (currency.Length != 3 || currency.Any(c => c < 'A' || c > 'Z'))) throw new ArgumentException(L.T("Indica la valuta con tre lettere, per esempio EUR.", "State the currency with three letters, for example EUR."));
        if (min.HasValue || max.HasValue || currency.Length > 0)
            query.FactFilters.Add(new ArchiveFactFilter { Kind = ArchiveFactKind.Amount, AmountMin = min, AmountMax = max, Currency = currency.Length == 0 ? null : currency });
        if (!_dueFrom.IsValid || !_dueTo.IsValid) throw new ArgumentException(L.T("Scadenza non valida: scrivi la data come gg/mm/aaaa, per esempio 30/11/2026.", "Invalid deadline: write the date as dd/mm/yyyy, for example 30/11/2026."));
        if (_dueFrom.Checked && _dueTo.Checked && _dueFrom.Value.Date > _dueTo.Value.Date) throw new ArgumentException(L.T("La prima scadenza supera l'ultima.", "The first deadline is after the last one."));
        if (_dueFrom.Checked || _dueTo.Checked)
            query.FactFilters.Add(new ArchiveFactFilter
            {
                Kind = ArchiveFactKind.Deadline,
                DateFrom = _dueFrom.Checked ? _dueFrom.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
                DateTo = _dueTo.Checked ? _dueTo.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null
            });
        query.Text = ArchiveSearchText.Parse(query.Text, query.FactFilters);
        return query;
    }

    private static string FactCoverage(ArchiveFactProgress progress) => " · Fatti: " + progress.Done + L.T(" email elaborate", " emails processed") +
        (progress.Pending > 0 ? " · recupero incompleto: " + progress.Pending + L.T(" in attesa; ripeti la ricerca al termine", " waiting; repeat the search when it ends") : "") +
        (progress.Failed > 0 ? " · " + progress.Failed + L.T(" email non elaborate", " emails not processed") : "");

    /// <summary>Status page: fixed columns of figures, no sentences.</summary>
    private async Task ShowStatusAsync(ArchiveClient client)
    {
        var state = await client.EngineStatusAsync();
        var coverage = await client.GetStoreCoverageAsync(_lifetime.Token);
        if (_lifetime.IsCancellationRequested) return;
        _paused = state.Paused;
        _outlookConnected = state.OutlookConnected;
        var facts = await client.GetFactProgressAsync(_lifetime.Token);
        if (_lifetime.IsCancellationRequested) return;
        _pause.Text = _paused ? L.T("Riprendi", "Resume") : L.T("Pausa", "Pause");
        var stats = state.Stats;
        // Same reason as the pane and the tray: a failed folder is an error even while the phase is idle.
        string? reason = StatusLights.ArchiveReason(state.Phase, state.Error, stats.FoldersFailed);
        _status.Text = L.T("Fase: ", "Phase: ") + ArchiveMetrics.PhaseLabel(state.Paused ? "paused" : state.Phase) +
            " · Outlook: " + (state.OutlookConnected ? L.T("collegato", "connected") : L.T("non collegato", "not connected")) +
            L.T(" · Ultimo controllo: ", " · Last check: ") + (state.LastCheckUtc.HasValue ? state.LastCheckUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm") : L.T("mai", "never")) +
            (reason == null ? string.Empty : " · Errore: " + reason) + FactCoverage(facts);
        Theme.SetTone(_status, reason == null ? Tone.Normal : Tone.Danger);

        _metrics.Rows.Clear();
        foreach (var m in ArchiveMetrics.Build(stats))
            _metrics.Rows.Add(m.Name, m.Total == null ? Figure(m.Unit, m.Done) : m.Done.ToString("N0"), m.Total?.ToString("N0") ?? string.Empty,
                m.Total == null ? string.Empty : Pct(m.Percent), m.Total == null ? string.Empty : m.Remaining.ToString("N0"), m.Total == null ? string.Empty : m.Excluded.ToString("N0"));

        _stores.Rows.Clear();
        foreach (var c in coverage)
        {
            var s = ArchiveMetrics.Store(StoreLabel(c), !c.Closed, true, c);
            int index = _stores.Rows.Add(s.Name, s.State, s.Emails.ToString("N0"), Pct(s.BodiesPercent), s.BodiesRemaining.ToString("N0"),
                s.AttachmentsDone.ToString("N0") + "/" + s.AttachmentsTotal.ToString("N0"), s.FoldersDone.ToString("N0") + "/" + s.Folders.ToString("N0"),
                s.LastInventoryUtc.HasValue ? s.LastInventoryUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm") : L.T("mai", "never"), s.Error);
            // At the minimum size the name and the state can be cut with an ellipsis: the full text is in the tooltip.
            _stores.Rows[index].Cells[0].ToolTipText = s.Name;
            _stores.Rows[index].Cells[1].ToolTipText = s.State;
            if (!string.IsNullOrEmpty(s.Error)) _stores.Rows[index].Cells[8].ToolTipText = s.Error;
        }
        // Read-only figures: no row looks selected.
        _metrics.ClearSelection();
        _stores.ClearSelection();
    }

    private static string Pct(int? percent) => percent.HasValue ? percent.Value + "%" : "–";

    private static string Figure(string unit, long value) => unit switch
    {
        "bytes" => value >= 1073741824 ? (value / 1073741824.0).ToString("N1") + " GB" : Math.Max(value > 0 ? 1 : 0, value / 1048576).ToString("N0") + " MB",
        _ => value.ToString("N0")
    };

    private static string Coverage(ArchiveHit hit)
    {
        string text = hit.BodyState switch { ArchiveBodyState.Indexed => L.T("Testo indicizzato", "Text indexed"), ArchiveBodyState.Unavailable => L.T("Testo escluso", "Text excluded"), ArchiveBodyState.Retryable => L.T("Testo da riprovare", "Text to retry"), _ => L.T("Solo intestazioni", "Headers only") };
        return text + (hit.TextLimited ? L.T("; testo parziale", "; partial text") : string.Empty) + (hit.RecipientsLimited ? "; destinatari parziali" : string.Empty) + (hit.AttachmentsLimited ? L.T("; allegati parziali", "; partial attachments") : string.Empty);
    }

    private ArchiveHit? Selected => _results.CurrentRow is { Index: >= 0 } row && row.Index < _hits.Count ? _hits[row.Index] : null;

    private void ShowPreview()
    {
        ClearCopyMenu();
        if (Selected is not { } hit) { _preview.Clear(); return; }
        _preview.Text = hit.Subject + Environment.NewLine + hit.SenderAddress + Environment.NewLine + Coverage(hit) + Environment.NewLine +
            string.Join(Environment.NewLine, hit.Attachments.Select(a => a.Name + " · " + ArchiveAttachment.StateLabel(a.State) + (a.TextLimited ? L.T(" · testo indicizzato parziale", " · partial indexed text") : ""))) +
            Environment.NewLine + hit.Preview + Environment.NewLine + Environment.NewLine + L.T("Anteprima dell'indice. Il testo completo acquisito è disponibile con «Recupera testo originale».", "Index preview. The full acquired text is available with «Retrieve original text».") +
            Environment.NewLine + Environment.NewLine + L.T("Fatti locali · valori riconosciuti nel testo, senza attestazione di autenticità", "Local facts · values recognized in the text, with no attestation of authenticity") + Environment.NewLine +
            string.Join(Environment.NewLine + Environment.NewLine, hit.Facts.Select(f => FactLabel(f.Kind) + (f.Label.Length > 0 ? " (" + f.Label + ")" : "") + " · " + f.SourceName + ": " +
                (f.Resolved ? f.Value + (f.Currency == null ? "" : " " + f.Currency) : L.T("non risolto: ", "not resolved: ") + f.Raw) + Environment.NewLine + "«" + f.Context + "»"));
    }

    private static string FactLabel(ArchiveFactKind kind) => kind switch
    {
        ArchiveFactKind.Date => L.T("Data", "Date"),
        ArchiveFactKind.Deadline => L.T("Scadenza", "Deadline"),
        ArchiveFactKind.Amount => L.T("Importo", "Amount"),
        ArchiveFactKind.Order => L.T("Ordine", "Order"),
        ArchiveFactKind.Invoice => L.T("Fattura", "Invoice"),
        ArchiveFactKind.Protocol => L.T("Protocollo", "Registry number"),
        ArchiveFactKind.Iban => "IBAN",
        ArchiveFactKind.Vat => "P.IVA",
        ArchiveFactKind.TaxCode => L.T("Codice fiscale", "Tax code"),
        ArchiveFactKind.PecReceipt => L.T("Ricevuta PEC", "PEC receipt"),
        ArchiveFactKind.Calendar => L.T("Invito", "Invitation"),
        _ => L.T("Parte", "Party")
    };

    private void ClearCopyMenu()
    {
        _preview.ContextMenuStrip?.Dispose(); _preview.ContextMenuStrip = null;
    }

    private async Task ShowFlowAsync()
    {
        if (Selected is not { } hit || Client is not { } client) return;
        var stores = ArchiveScope.ParseStores(await client.GetMetaAsync(ArchiveScope.StoresKey, _lifetime.Token));
        if (!stores.Allows(hit.StoreId)) return;
        var flow = await client.GetFlowAsync(new ArchiveFlowSeed { Id = hit.Id, EntryId = hit.EntryId, StoreId = hit.StoreId, Stores = stores });
        var names = (await client.GetStoreCoverageAsync(_lifetime.Token)).ToDictionary(s => s.StoreId, StoreLabel, StringComparer.OrdinalIgnoreCase);
        string Mailbox(string storeId) => names.TryGetValue(storeId, out var name) ? name : L.T("cassetta non più inventariata", "mailbox no longer inventoried");
        var lines = new List<string>
        {
            L.T($"Cronologia: {flow.Timeline.Count} email", $"Timeline: {flow.Timeline.Count} emails") + (flow.LimitReached ? L.T(" · limite di 20.000 raggiunto: restringi l'ambito", " · limit of 20,000 reached: narrow the scope") : string.Empty),
            L.T("Con Outlook chiuso sono disponibili anche i testi integrali già acquisiti.", "With Outlook closed the full texts already acquired are available too."),
            L.T("Una voce per Message-ID, con tutte le posizioni delle copie. Nelle cassette IMAP/OST le assenze si verificano al controllo completo, con Outlook aperto.", "One item per Message-ID, with every position of the copies. In IMAP/OST mailboxes absences are verified at the full check, with Outlook open."), string.Empty
        };
        if (flow.MetadataIncomplete) lines.Add(L.T("Intestazioni della catena incomplete.", "Chain headers incomplete."));
        if (flow.FactsIncomplete) lines.Add(L.T("Estrazione dei fatti incompleta.", "Fact extraction incomplete."));
        foreach (var mail in flow.Timeline)
        {
            lines.Add($"{(mail.SentUtc ?? mail.ReceivedUtc).ToLocalTime():dd/MM/yyyy HH:mm} · {mail.Subject} · {mail.Sender} · {Mailbox(mail.StoreId)}" +
                (mail.ParentEntryId.Length > 0 ? " · risposta" : string.Empty) +
                (mail.BodyState == ArchiveBodyState.Indexed ? string.Empty : L.T(" · corpo non indicizzato", " · body not indexed")));
            if (mail.Copies.Count > 1) lines.Add("  Copie: " + string.Join(", ", mail.Copies.Select(copy => copy.FolderPath.Length > 0 ? copy.FolderPath : Mailbox(copy.StoreId))));
            foreach (var reason in mail.LinkReasons) lines.Add("  " + reason);
            foreach (var fact in mail.LinkFacts) lines.Add("  " + fact.SourceName + ": " + fact.Context);
            if (mail.Attachments.Count > 0) lines.Add("  Allegati: " + string.Join(", ", mail.Attachments));
        }
        if (flow.PossibleLinks.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add(L.T("Possibili collegamenti (oggetto o mittente entro 30 giorni, non uniti automaticamente):", "Possible links (subject or sender within 30 days, not merged automatically):"));
            lines.AddRange(flow.PossibleLinks.Select(mail => $"{(mail.SentUtc ?? mail.ReceivedUtc).ToLocalTime():dd/MM/yyyy HH:mm} · {mail.Subject} · {Mailbox(mail.StoreId)}"));
        }
        ClearCopyMenu();
        var copies = new ContextMenuStrip();
        foreach (var mail in flow.Timeline)
            foreach (var copy in mail.Copies)
            {
                var chosen = copy;
                var item = copies.Items.Add(L.T("Leggi copia · ", "Read copy · ") + (chosen.FolderPath.Length > 0 ? chosen.FolderPath : Mailbox(chosen.StoreId)) + " · " + mail.Subject);
                item.Click += async (_, _) => await GuardAsync(async () =>
                {
                    var original = await client.GetOriginalAsync(chosen.EntryId, chosen.StoreId, _lifetime.Token);
                    if (!_lifetime.IsCancellationRequested) _preview.Text = original == null ? L.T("Testo non acquisito per questa copia.", "Text not acquired for this copy.") : ArchiveAttachmentReader.ReadableText(original);
                });
            }
        _preview.ContextMenuStrip = copies;
        if (copies.Items.Count > 0) lines.Add(L.T("Tasto destro nell'anteprima: leggi il testo acquisito di una copia.", "Right-click in the preview: read the acquired text of a copy."));
        _preview.Text = string.Join(Environment.NewLine, lines);
    }

    private static string StoreLabel(ArchiveStoreCoverage s) => s.DisplayName.Length > 0 ? s.DisplayName : L.T("Cassetta senza nome", "Mailbox without a name");

    private async Task RetrieveOriginalAsync()
    {
        if (Selected is not { } hit || Client is not { } client) return;
        using var retrieval = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        retrieval.CancelAfter(TimeSpan.FromMinutes(3));
        _retrieval = retrieval;
        _retrievalCancelled = false;
        _cancel.Enabled = true;
        _original.Enabled = false;
        string? requestId = null;
        try
        {
            var stored = await client.GetOriginalAsync(hit.EntryId, hit.StoreId, retrieval.Token);
            if (stored != null)
            {
                _preview.Text = ArchiveAttachmentReader.ReadableText(stored);
                _status.Text = L.T("Testo recuperato dall'archivio cifrato locale.", "Text retrieved from the encrypted local archive.");
                return;
            }
            requestId = await client.RequestOriginalAsync(hit.EntryId, hit.StoreId, retrieval.Token);
            _status.Text = L.T("Recupero del testo originale dalla sorgente tramite Outlook…", "Retrieving the original text from the source through Outlook…");
            while (true)
            {
                retrieval.Token.ThrowIfCancellationRequested();
                var result = await client.OriginalResultAsync(requestId, retrieval.Token);
                if (result.Ready)
                {
                    if (result.Error != null) throw new InvalidOperationException(result.Error);
                    _preview.Text = result.Text ?? string.Empty;
                    _status.Text = L.T("Testo originale recuperato da Outlook.", "Original text retrieved from Outlook.");
                    requestId = null;
                    return;
                }
                await Task.Delay(500, retrieval.Token);
            }
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            _status.Text = _retrievalCancelled ? L.T("Recupero annullato.", "Retrieval cancelled.") : L.T("Recupero non completato entro 3 minuti: riprova.", "Retrieval not completed within 3 minutes: try again.");
        }
        finally
        {
            _retrieval = null;
            if (!_lifetime.IsCancellationRequested) { _cancel.Enabled = false; _original.Enabled = true; }
            if (requestId != null && !_lifetime.IsCancellationRequested)
            {
                try { await client.CancelOriginalAsync(requestId); }
                catch (Exception ex) { OnlyWorkspaceLog.Logger.Warning("Original text cleanup failed: {Kind}", ex.GetType().Name); }
            }
        }
    }

    private void SetPaging()
    {
        _previous.Enabled = _offset > 0;
        _next.Enabled = _hits.Count == PageSize;
        _original.Enabled = _retrieval == null && Selected != null;
        _flow.Enabled = Selected != null;
        _pause.Enabled = Client != null;
        _sync.Enabled = Client != null && _outlookConnected;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(ApplyTheme));
    }

    private void ApplyTheme()
    {
        var c = Theme.Colors;
        BackColor = c.Window;
        ForeColor = c.Text;
        Theme.Apply(this);
        foreach (var grid in new[] { _results, _metrics, _stores })
        {
            grid.BackgroundColor = c.Card;
            grid.DefaultCellStyle.BackColor = c.Card;
            grid.DefaultCellStyle.ForeColor = c.Text;
            grid.GridColor = c.Border;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = c.Card;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = c.Muted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = c.Card;
            grid.DefaultCellStyle.SelectionBackColor = c.Accent;
            grid.DefaultCellStyle.SelectionForeColor = c.OnAccent;
            grid.DefaultCellStyle.Padding = grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 3, 4, 3);
            Theme.ApplyScrollBars(grid);
        }
        _searchSplit.BackColor = c.Window;
        foreach (TabPage page in _tabs.TabPages) { page.BackColor = c.Window; Theme.ApplyScrollBars(page); }
        Theme.ApplyScrollBars(_maintenanceLayout);
        Theme.ApplyWindowChrome(this);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(this);
    }

    private static FlatButton Command(string text) => Metrics.CommandButton(new FlatButton { Text = text });

    private static DataGridView Grid() => new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        RowHeadersVisible = false,
        BorderStyle = BorderStyle.None,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None
    };

    /// <summary>
    /// The row of the folded filters follows the wrapped height at the current width: an auto-sized row of the nested table
    /// keeps the tall wrap of the first layout and leaves a gap under the opened filters.
    /// </summary>
    private static void FitFactRow(FlowLayoutPanel factBar, TableLayoutPanel searchLayout)
    {
        if (factBar.Parent is not TableLayoutPanel table) return;
        int width = Math.Max(1, searchLayout.ClientSize.Width - searchLayout.Padding.Horizontal);
        factBar.MaximumSize = new Size(width, 0);
        // Visible is false while the tab is hidden: the folded state is the one the toggle set.
        int height = factBar.Tag is true ? factBar.GetPreferredSize(new Size(width, 0)).Height + factBar.Margin.Vertical : 0;
        if (table.RowStyles[2].SizeType == SizeType.Absolute && (int)table.RowStyles[2].Height == height) return;
        table.RowStyles[2] = new RowStyle(SizeType.Absolute, height);
        table.PerformLayout();
        searchLayout.PerformLayout();
    }

    /// <summary>A table without rows says why instead of showing only its headers.</summary>
    private static void EmptyHint(DataGridView grid, string text)
    {
        grid.Paint += (_, e) =>
        {
            if (grid.Rows.Count > 0) return;
            var area = new Rectangle(8, grid.ColumnHeadersHeight + 12, Math.Max(1, grid.ClientSize.Width - 16), Math.Max(1, grid.ClientSize.Height - grid.ColumnHeadersHeight - 16));
            TextRenderer.DrawText(e.Graphics, text, grid.Font, area, Theme.Colors.Muted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak);
        };
    }

    /// <summary>Figures right-aligned, text left; each header lines up with its cells.</summary>
    private static void Columns(DataGridView grid, params (string Name, int Weight, bool Figure)[] columns)
    {
        foreach (var (name, weight, figure) in columns)
        {
            int index = grid.Columns.Add(name, name);
            var column = grid.Columns[index];
            column.FillWeight = weight;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.DefaultCellStyle.Alignment = column.HeaderCell.Style.Alignment =
                figure ? DataGridViewContentAlignment.MiddleRight : DataGridViewContentAlignment.MiddleLeft;
        }
        // Fill columns never shrink below the longest word of their header (headers wrap between words):
        // at the minimum window size the grid scrolls instead of cutting «Restano» to «itano».
        void FitHeaders()
        {
            // The grid font: FontChanged fires before the grid copies it into the header style.
            foreach (DataGridViewColumn column in grid.Columns)
                column.MinimumWidth = HeaderWordWidth(column.HeaderText, grid.Font) + Ui.Px(grid, 16);
        }
        FitHeaders();
        grid.FontChanged += (_, _) => FitHeaders();
        grid.DpiChangedAfterParent += (_, _) => FitHeaders();
    }

    /// <summary>Width of the longest word of a header, in pixels of the given font.</summary>
    internal static int HeaderWordWidth(string header, Font font) =>
        header.Split(' ').Max(word => TextRenderer.MeasureText(word, font).Width);

    private static TableLayoutPanel Rows(params SizeType[] rows)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length, Margin = Padding.Empty };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var row in rows) table.RowStyles.Add(row == SizeType.Percent ? new RowStyle(SizeType.Percent, 100) : new RowStyle(row));
        return table;
    }

    /// <summary>Muted help text that wraps to the column width.</summary>
    private static Label Note(string text)
    {
        var note = new SelectableLabel { Text = text, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, 6) };
        Theme.SetTone(note, Tone.Muted);
        return note;
    }

    private static Card ActionCard(string title, string text, Button action)
    {
        var card = new Card(title) { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var note = Note(text);
        note.Margin = new Padding(0, 0, 12, 0);
        grid.Controls.Add(note, 0, 0);
        action.Anchor = AnchorStyles.Right;
        action.Margin = Padding.Empty;
        grid.Controls.Add(action, 1, 0);
        card.Controls.Add(grid);
        return card;
    }

    /// <summary>Tab pages without strip or frame: each page fills the control.</summary>
    private sealed class PageHost : TabControl
    {
        public override Rectangle DisplayRectangle => ClientRectangle;
    }

    private const int EmSetCueBanner = 0x1501;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            Theme.Changed -= OnThemeChanged;
            _statusTimer.Dispose();
            _tips.Dispose();
            ClearCopyMenu();
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
