using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OnlyWorkspace.ConfigTool.Services;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Infrastructure.Archive;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

/// <summary>
/// Choices of the current Windows user for one Outlook profile: which mailboxes enter the archive.
/// Written straight into that archive (no administrator
/// rights, no save button); the Outlook indexer applies them at its next step.
/// </summary>
internal sealed class MailboxAuthorizationPanel : TableLayoutPanel
{
    private const string AllRowId = "*";

    private readonly IConfigurationService _config;
    private readonly ToolTip _tips;
    private readonly CancellationToken _lifetime;
    private readonly ThemedComboBox _profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Anchor = AnchorStyles.Left };
    // GrowAndShrink like the other buttons: GrowOnly keeps the size of an intermediate DPI layout (twice as tall at 150%).
    private readonly FlatButton _refresh = Metrics.CommandButton(new FlatButton { Text = L.T("Aggiorna", "Refresh") });
    private readonly ThemedCheckBox _mine = new() { Text = L.T("Archivio attivo per me", "Archive on for me"), AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
    private readonly TableLayoutPanel _grid = new() { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 4, 0, 4) };
    private readonly SelectableLabel _status = new() { AutoSize = true, MaximumSize = new Size(Metrics.TextWidthPage, 0), Margin = new Padding(3, 4, 3, 0) };
    private readonly Dictionary<string, CheckBox> _rows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    // Profiles with an archive; the combo may instead show the Outlook profile whose archive does not exist yet.
    private readonly HashSet<string> _archived = new(StringComparer.Ordinal);
    private readonly Func<CancellationToken, Task<IReadOnlyList<string>>> _archives;
    private readonly Func<OutlookProfiles> _outlook;
    // While mailboxes are missing and the page is shown: read again, so they appear once Outlook has created the archive.
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 5000 };
    private bool _building;
    private bool _scopeUnknown;
    private StoreScope _persistedStores = StoreScope.All();
    internal Func<ArchiveClient, string, CancellationToken, Task>? WriteStores;
    internal Func<ArchiveClient, CancellationToken, Task<string?>>? ReadStores;
    // Defaults: the engine's coverage and a message box; tests replace them (#207).
    internal Func<ArchiveClient, CancellationToken, Task<IReadOnlyList<ArchiveStoreCoverage>>>? ReadCoverage;
    internal Func<string, bool>? ConfirmExclusion;
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    private static StoreScope ParseSavedStores(string? json) => StoreScope.ParseStrict(json);

    private void ApplySavedStores(StoreScope chosen)
    {
        _building = true;
        try
        {
            _persistedStores = chosen;
            _scopeUnknown = false;
            bool all = chosen.IsAll;
            foreach (var row in _rows) { row.Value.ThreeState = false; row.Value.Checked = row.Key == AllRowId ? all : chosen.Allows(row.Key); }
            SyncAllRow();
        }
        finally { _building = false; }
    }

    private void MarkStoresUnknown()
    {
        _scopeUnknown = true;
        _building = true;
        try
        {
            foreach (var box in _rows.Values) { box.ThreeState = true; box.CheckState = CheckState.Indeterminate; }
            _grid.Enabled = false;
        }
        finally { _building = false; }
    }

    public MailboxAuthorizationPanel(IConfigurationService config, ToolTip tips, CancellationToken lifetime)
        : this(config, tips, lifetime, null, null) { }

    /// <param name="archives">Profiles with an archive (default: the engine); <paramref name="outlook"/> the user's Outlook profiles (default: the registry).</param>
    internal MailboxAuthorizationPanel(IConfigurationService config, ToolTip tips, CancellationToken lifetime,
        Func<CancellationToken, Task<IReadOnlyList<string>>>? archives, Func<OutlookProfiles>? outlook)
    {
        _config = config;
        _tips = tips;
        _lifetime = lifetime;
        _archives = archives ?? (async ct => (await new ArchiveClient(string.Empty, lifetime: _lifetime).ProfilesAsync(ct)).Select(s => s.Profile).ToList());
        _outlook = outlook ?? (() => OutlookProfiles.Read());
        AutoSize = true;
        // No margin of its own: labels and boxes line up with the other groups of the page.
        Margin = Padding.Empty;
        ColumnCount = 1;
        Dock = DockStyle.Fill;

        var top = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        top.Controls.Add(new SelectableLabel { Text = L.T("Profilo Outlook:", "Outlook profile:"), AutoSize = true, Margin = new Padding(0, 8, 6, 3) });
        top.Controls.Add(_profiles);
        top.Controls.Add(_refresh);
        Controls.Add(top);
        Controls.Add(_mine);
        Controls.Add(_grid);
        Controls.Add(_status);
        for (int i = 0; i < 2; i++) _grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _tips.SetToolTip(_profiles, L.T("Ogni profilo di Outlook ha un proprio archivio. Le cassette compaiono dopo il primo avvio di Outlook con l'archivio attivo.", "Each Outlook profile has its own archive. The mailboxes appear after the first Outlook start with the archive on."));
        _tips.SetToolTip(_mine, L.T("Vale solo per il tuo utente Windows. Spento: Outlook non crea né aggiorna il tuo archivio; quello esistente resta finché non lo elimini.", "Applies only to your Windows user. Off: Outlook neither creates nor updates your archive; the existing one stays until you delete it."));
        _tips.SetToolTip(_refresh, L.T("Rilegge cassette e scelte dall'archivio.", "Reads mailboxes and choices from the archive again."));

        RefreshUserPreference();
        _mine.CheckStateChanged += (_, _) =>
        {
            if (_building) return;
            try
            {
                _config.SetUserFlag(ArchiveScope.UserOffFlag, !_mine.Checked);
                RefreshUserPreference();
                SetStatus(_mine.Checked ? L.T("Archivio attivo: Outlook lo aggiorna quando il PC è inattivo.", "Archive on: Outlook updates it when the PC is idle.") : L.T("Archivio spento per il tuo utente.", "Archive off for your user."), Tone.Success);
            }
            catch (Exception ex)
            {
                RefreshUserPreference();
                OnlyWorkspace.Infrastructure.Logging.OnlyWorkspaceLog.Logger.Warning(ex, "Archive preference save failed");
                SetStatus(L.T("Scelta non salvata: ", "Choice not saved: ") + ErrorText.For(ex), Tone.Danger);
            }
            _grid.Enabled = _mine.CheckState == CheckState.Checked && !_scopeUnknown && _busy == 0;
        };
        _refresh.Click += async (_, _) => await LoadAsync();
        _profiles.SelectedIndexChanged += async (_, _) =>
        {
            if (_building) return;
            await LoadSelectedAsync();
            UpdatePoll();
        };
        // A hidden page (another section, the form closed) stops it: WinForms does not tell a child when its parent hides.
        _poll.Tick += async (_, _) =>
        {
            if (!Visible || Closing) _poll.Stop();
            else await LoadAsync();
        };
    }

    private string? _preferenceError;

    private void RefreshUserPreference()
    {
        bool building = _building;
        _building = true;
        try
        {
            _mine.Checked = !_config.GetUserFlag(ArchiveScope.UserOffFlag);
            _preferenceError = null;
        }
        catch (Exception ex)
        {
            _mine.CheckState = CheckState.Indeterminate;
            OnlyWorkspace.Infrastructure.Logging.OnlyWorkspaceLog.Logger.Warning(ex, "Archive preference read failed");
            _preferenceError = L.T("Scelta archivio non leggibile; raccolta sospesa: ", "Archive choice not readable; collection paused: ") + ErrorText.For(ex);
        }
        finally { _building = building; }
        _grid.Enabled = _mine.CheckState == CheckState.Checked && !_scopeUnknown && _busy == 0;
    }

    private ArchiveClient? Client => _profiles.SelectedItem is string profile && _archived.Contains(profile) ? new ArchiveClient(profile, lifetime: _lifetime) : null;

    /// <summary>
    /// The saved configuration, null when unreadable. Read away from the UI thread: loading decrypts the keys with DPAPI,
    /// and it ran at every visit of the page.
    /// </summary>
    private Task<WorkspaceConfig?> SavedConfigAsync() => Task.Run<WorkspaceConfig?>(() =>
    {
        try { return _config.LoadConfiguration(); }
        catch { return null; }
    });


    // A write or a removal is running: coming back to the page must not rebuild the grid under it.
    private int _busy;
    private bool _loading;
    private DateTime _loadedUtc;
    // The last reading listed the mailboxes: no polling, and a quick return to the page keeps it.
    private bool _complete;

    internal static string ArchiveDisabled => L.T("L'archivio non è abilitato su questo PC: l'amministratore lo attiva qui sopra con «Archivio locale delle email» e Salva.", "The archive is not enabled on this PC: the administrator turns it on above with «Local email archive» and Save.");
    internal static string ArchiveNotCreated => L.T("Archivio non ancora creato: apri Outlook, le cassette compaiono qui da sole.", "Archive not created yet: open Outlook, the mailboxes appear here by themselves.");

    /// <summary>
    /// The page is shown again: read the archive only when nothing runs and the last reading, with its mailboxes, is recent,
    /// so a removal in progress, its messages and the addresses being typed stay as they are («Aggiorna» always reads).
    /// </summary>
    public Task ShowAsync() => _busy > 0 || _complete && DateTime.UtcNow - _loadedUtc < TimeSpan.FromMinutes(1) ? Task.CompletedTask : LoadAsync();

    public async Task LoadAsync()
    {
        if (_busy > 0 || _loading) return;
        _loading = true;
        _loadedUtc = DateTime.UtcNow;
        _complete = false;
        try
        {
            RefreshUserPreference();
            if (Closing) return;
            // The engine refuses every request then: say why instead of «non raggiungibile»; an unreadable file is left to the engine to report.
            var saved = await SavedConfigAsync();
            // Hidden while the configuration was read (another section, a poll's last tick): the engine is not asked.
            if (Closing || !Visible) return;
            if (saved?.Archive.Enabled == false)
            {
                ShowOutlookProfile(ArchiveDisabled, Tone.Warning);
                return;
            }
            var archived = await _archives(_lifetime);
            if (Closing) return;
            string? chosen = _profiles.SelectedItem as string;
            _building = true;
            try
            {
                _profiles.Items.Clear();
                _archived.Clear();
                foreach (var profile in archived)
                {
                    _profiles.Items.Add(profile);
                    _archived.Add(profile);
                }
                if (_profiles.Items.Count > 0) _profiles.SelectedItem = chosen != null && _profiles.Items.Contains(chosen) ? chosen : _profiles.Items[0];
            }
            finally { _building = false; }
            if (_profiles.Items.Count == 0)
            {
                ShowOutlookProfile(ArchiveNotCreated, Tone.Muted);
                return;
            }
            await LoadSelectedAsync(saved);
        }
        catch (Exception ex)
        {
            // Called from async void UI handlers: nothing may escape, or the ConfigTool process ends (closing while loading cancels the request).
            if (!Closing)
            {
                if (_profiles.Items.Count == 0) ShowOutlookProfile(null, Tone.Warning);
                SetStatus(L.T("Motore dell'archivio non raggiungibile: ", "Archive engine not reachable: ") + ErrorText.For(ex), Tone.Warning);
            }
        }
        finally
        {
            _loading = false;
            UpdatePoll();
        }
    }

    /// <summary>
    /// No archive to show: the combo holds the Outlook profile the archive will belong to, read from the registry, so the
    /// page names it before Outlook has run with the add-in. Without any Outlook profile that is what the status says.
    /// </summary>
    private void ShowOutlookProfile(string? status, Tone tone)
    {
        var outlook = _outlook();
        _building = true;
        try
        {
            _profiles.Items.Clear();
            _archived.Clear();
            if ((outlook.Default ?? outlook.Names.FirstOrDefault()) is { } name)
            {
                _profiles.Items.Add(name);
                _profiles.SelectedIndex = 0;
            }
        }
        finally { _building = false; }
        ClearGrid();
        if (status != null) SetStatus(outlook.Names.Count == 0 && status == ArchiveNotCreated ? OutlookProfiles.NotConfigured : status, tone);
    }

    private void ClearGrid()
    {
        // Controls.Clear only detaches: each rebuild of the grid would keep the old rows' windows alive.
        var old = _grid.Controls.Cast<Control>().ToList();
        _grid.Controls.Clear();
        foreach (var control in old) control.Dispose();
        _grid.RowStyles.Clear();
        _grid.RowCount = 0;
        _rows.Clear();
        _open.Clear();
    }

    private void UpdatePoll()
    {
        if (!Closing) _poll.Enabled = !_complete && Visible;
    }

    private bool Closing => _lifetime.IsCancellationRequested || IsDisposed;

    private async Task LoadSelectedAsync(WorkspaceConfig? saved = null)
    {
        if (Client is not { } client) return;
        saved ??= await SavedConfigAsync();
        try
        {
            var stores = ArchiveScope.ParseOpenStores(await client.GetMetaAsync(ArchiveScope.OpenStoresKey, _lifetime)).ToList();
            // A PST taken out of the Outlook profile is no longer listed by Outlook, but its emails stay in the archive.
            var closed = (await client.GetStoreCoverageAsync(_lifetime))
                .Where(c => c.Closed && !stores.Any(s => s.Open && string.Equals(s.Id, c.StoreId, StringComparison.OrdinalIgnoreCase))).ToList();
            stores.AddRange(closed.Where(c => !stores.Any(s => string.Equals(s.Id, c.StoreId, StringComparison.OrdinalIgnoreCase)))
                .Select(c => new ArchiveOpenStore { Id = c.StoreId, Name = c.DisplayName.Length > 0 ? c.DisplayName : c.StoreId, Open = false }));
            var chosen = ParseSavedStores(await client.GetMetaAsync(ArchiveScope.StoresKey, _lifetime));
            var own = StoreOwnAddresses.Parse(await client.GetMetaAsync(StoreOwnAddresses.MetaKey, _lifetime));
            BuildGrid(stores, chosen, own, closed.Select(c => c.StoreId).ToList());
            _complete = stores.Count > 0;
            SetStatus(stores.Count == 0 ? L.T("Cassette non ancora rilevate: apri Outlook, compaiono qui da sole.", "Mailboxes not detected yet: open Outlook, they appear here by themselves.") : string.Empty, Tone.Muted);
        }
        catch (Exception ex)
        {
            if (!Closing)
            {
                MarkStoresUnknown();
                SetStatus(L.T("Archivio non leggibile: ", "Archive not readable: ") + ErrorText.For(ex) + L.T(" Premi Aggiorna prima di modificare le scelte.", " Press Refresh before changing the choices."), Tone.Warning);
            }
        }
    }

    /// <param name="removable">Closed mailboxes with emails in the archive: each gets «Togli dall'archivio».</param>
    private void BuildGrid(IReadOnlyList<ArchiveOpenStore> stores, StoreScope chosen, Dictionary<string, StoreOwnEntry> own, IReadOnlyCollection<string> removable)
    {
        _building = true;
        try
        {
            _grid.SuspendLayout();
            ClearGrid();
            AddRow(Ui.SetFont(new SelectableLabel { Text = L.T("Cassetta", "Mailbox"), AutoSize = true }, 9F, FontStyle.Bold),
                Header(L.T("Archivio", "Archive"), L.T("Le email della cassetta entrano nell'archivio locale cifrato di questo PC.", "The mailbox's emails go into the encrypted local archive of this PC.")));

            _scopeUnknown = false;
            _persistedStores = chosen;
            bool allArchive = chosen.IsAll;
            AddStore(AllRowId, L.T("Tutte le cassette, anche future", "Every mailbox, future ones too"), true, allArchive, null);
            foreach (var store in stores)
            {
                bool archived = chosen.Allows(store.Id);
                AddStore(store.Id, store.Name + (store.Open ? string.Empty : " (chiusa)"), store.Open, archived,
                    !store.Open && removable.Contains(store.Id, StringComparer.OrdinalIgnoreCase) ? store.Name : null);
                if (store.IsDataFileStore && !store.HasAccount) AddOwnAddresses(store, own.TryGetValue(store.Id, out var entry) ? entry : null);
            }
            SyncAllRow();
            _grid.Enabled = _mine.CheckState == CheckState.Checked && !_scopeUnknown && _busy == 0;
        }
        finally
        {
            _grid.ResumeLayout();
            _building = false;
        }
        Theme.Apply(_grid);
    }

    private Label Header(string text, string tip)
    {
        var label = Ui.SetFont(new SelectableLabel { Text = text, AutoSize = true, Margin = new Padding(12, 3, 3, 3) }, 9F, FontStyle.Bold);
        _tips.SetToolTip(label, tip);
        return label;
    }

    private void AddRow(Control a, Control b)
    {
        int row = _grid.RowCount++;
        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _grid.Controls.Add(a, 0, row);
        _grid.Controls.Add(b, 1, row);
    }

    /// <param name="removableName">Name of a closed mailbox that can be taken out of the archive; null otherwise.</param>
    private void AddStore(string id, string name, bool open, bool archived, string? removableName)
    {
        var archive = new ThemedCheckBox { AutoSize = true, Checked = archived, Enabled = open, Margin = new Padding(24, 3, 3, 3), AccessibleName = "Archivio: " + name };
        Control label = new SelectableLabel { Text = name, AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        if (removableName != null)
        {
            var remove = Metrics.CompactButton(new FlatButton { Text = L.T("Togli dall'archivio", "Remove from the archive"), AccessibleName = L.T("Togli dall'archivio: ", "Remove from the archive: ") + name });
            _tips.SetToolTip(remove, L.T("Elimina dall'archivio di questo PC le email della cassetta chiusa, con dati e scelte. Non si possono recuperare.", "Deletes from this PC's archive the emails of the closed mailbox, with data and choices. They cannot be recovered."));
            remove.Click += async (_, _) => await RemoveClosedAsync(id, removableName);
            var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            line.Controls.Add(label);
            line.Controls.Add(remove);
            label = line;
        }
        AddRow(label, archive);
        _tips.SetToolTip(archive, L.T("Sceglie se conservare le email nell’archivio locale. Con Tutte le cassette attivo le singole scelte sono bloccate; le cassette chiuse si modificano riaprendole in Outlook.", "Chooses whether to keep the emails in the local archive. With Every mailbox on, the single choices are locked; closed mailboxes are changed by opening them again in Outlook."));
        _rows[id] = archive;
        _names[id] = name;
        if (open) _open.Add(id);
        archive.CheckedChanged += async (_, _) => { if (!_building) await ApplyAsync(); };
    }

    /// <summary>
    /// A PST without account: the addresses the user sent from in it, guessed by Outlook from its Sent Items. They are the
    /// user's own (never a counterparty); the user corrects the guess here.
    /// </summary>
    private void AddOwnAddresses(ArchiveOpenStore store, StoreOwnEntry? entry)
    {
        var box = new ThemedTextBox { Width = 360, Text = string.Join("; ", entry?.Effective ?? Array.Empty<string>()), AccessibleName = L.T("Indirizzi miei: ", "My addresses: ") + store.Name };
        var save = Metrics.CompactButton(new FlatButton { Text = L.T("Salva", "Save"), AccessibleName = L.T("Salva gli indirizzi miei: ", "Save my addresses: ") + store.Name });
        // Its own Save, unlike the ticks that apply at once: said where the user looks.
        _tips.SetToolTip(save, L.T("Salva subito questi indirizzi per il tuo archivio (non serve il Salva della finestra).", "Saves these addresses for your archive now (the window's Save is not needed)."));
        var line = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(18, 0, 0, 6) };
        line.Controls.Add(new SelectableLabel { Text = L.T("Indirizzi miei:", "My addresses:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        line.Controls.Add(new InputFrame(box));
        line.Controls.Add(save);
        Ui.ScaleDynamic(line, _grid);
        _tips.SetToolTip(box, entry == null
            ? L.T("Outlook non ha ancora letto la Posta inviata di questo file. Separa più indirizzi con «;».", "Outlook has not read the Sent Items of this file yet. Separate several addresses with «;».")
            : L.T("Ipotesi dalla Posta inviata del file, modificabile: aggiungi o togli indirizzi separati da «;». Non diventano mai controparti.", "Guess from the file's Sent Items, editable: add or remove addresses separated by «;». They never become counterparties."));
        int row = _grid.RowCount++;
        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _grid.Controls.Add(line, 0, row);
        _grid.SetColumnSpan(line, 2);
        save.Click += async (_, _) => await SaveOwnAddressesAsync(store.Id, box.Text);
    }

    private async Task SaveOwnAddressesAsync(string storeId, string text)
    {
        if (Client is not { } client) return;
        var mine = text.Split(new[] { ';', ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var invalid = mine.Where(a => CounterpartyResolver.Normalize(a).IndexOf('@') <= 0).ToList();
        if (invalid.Count > 0)
        {
            SetStatus(L.T("Indirizzo non valido: ", "Invalid address: ") + invalid[0], Tone.Warning);
            return;
        }
        _busy++;
        try
        {
            // Read again: Outlook may have written a new guess meanwhile.
            var json = await client.GetMetaAsync(StoreOwnAddresses.MetaKey, _lifetime);
            await client.SetMetaAsync(StoreOwnAddresses.MetaKey, StoreOwnAddresses.WithChoice(json, storeId, mine), _lifetime);
            SetStatus(L.T("Indirizzi salvati: Outlook li applica al prossimo passaggio.", "Addresses saved: Outlook applies them at the next pass."), Tone.Success);
        }
        catch (Exception ex)
        {
            if (!Closing) SetStatus(L.T("Indirizzi non salvati: ", "Addresses not saved: ") + ErrorText.For(ex), Tone.Danger);
        }
        finally { _busy--; }
    }

    /// <summary>
    /// Deletes a closed mailbox's emails from the archive, a slice per call, after a confirmation: under «all» too, which
    /// stays as it is. It also leaves a selection (#55): reopened in Outlook it is archived again under «all», otherwise once selected.
    /// </summary>
    private async Task RemoveClosedAsync(string storeId, string name)
    {
        if (Client is not { } client) return;
        if (CopyableMessageBox.Show(FindForm(), L.T($"Togliere dall'archivio di questo PC le email di «{name}», con i dati e le scelte sulla cassetta?\n\n", $"Remove from this PC's archive the emails of «{name}», with the data and choices on the mailbox?\n\n") +
                L.T("Non si possono recuperare. La cassetta esce anche dalle cassette selezionate: se la riapri in Outlook viene archiviata di nuovo con «Tutte le cassette», altrimenti solo se la selezioni.", "They cannot be recovered. The mailbox also leaves the selected mailboxes: if you open it again in Outlook it is archived again with «Every mailbox», otherwise only if you select it."),
                L.T("Togli dall'archivio", "Remove from the archive"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, L.T("Togli", "Remove"), L.T("Annulla", "Cancel")) != DialogResult.Yes) return;
        _grid.Enabled = false;
        _refresh.Enabled = false;
        _busy++;
        try
        {
            int total = 0, removed;
            do
            {
                total += removed = await client.RemoveClosedStoreAsync(storeId, 500, _lifetime);
                SetStatus(L.T($"Rimozione di «{name}»: {total} elementi tolti…", $"Removing «{name}»: {total} items removed…"), Tone.Muted);
            }
            while (removed > 0);
            _busy--;
            await LoadSelectedAsync();
            _busy++;
            SetStatus(L.T($"«{name}» tolta dall'archivio.", $"«{name}» removed from the archive."), Tone.Success);
        }
        catch (Exception ex)
        {
            if (!Closing) SetStatus(L.T("Rimozione non riuscita: ", "Removal failed: ") + ErrorText.For(ex), Tone.Danger);
        }
        finally
        {
            _busy--;
            if (!Closing)
            {
                _grid.Enabled = _mine.CheckState == CheckState.Checked && !_scopeUnknown && _busy == 0;
                _refresh.Enabled = true;
            }
        }
    }

    /// <summary>With «all» ticked every mailbox follows it and its own box is shown ticked and locked.</summary>
    private void SyncAllRow()
    {
        if (!_rows.TryGetValue(AllRowId, out var all)) return;
        foreach (var row in _rows.Where(r => r.Key != AllRowId))
        {
            if (all.Checked) row.Value.Checked = true;
            row.Value.Enabled = !all.Checked && _open.Contains(row.Key);
            _tips.SetToolTip(row.Value, all.Checked ? L.T("Tutte le cassette è attivo: cambia prima questa riga per scegliere le singole cassette.", "Every mailbox is on: change this row first to choose single mailboxes.") : !_open.Contains(row.Key) ? L.T("Cassetta chiusa in Outlook: riaprila per cambiarne la scelta.", "Mailbox closed in Outlook: open it again to change its choice.") : L.T("Sceglie se conservare le email di questa cassetta nell’archivio locale.", "Chooses whether to keep this mailbox's emails in the local archive."));
        }
    }

    /// <summary>
    /// A mailbox taken out of the scope loses its emails and data in the archive: the user confirms with the mailbox and the
    /// number of emails first (#207). True when nothing is excluded or the user confirms; the scope is saved only then.
    /// </summary>
    private async Task<bool> ConfirmExclusionAsync(ArchiveClient client, IReadOnlyCollection<string> storeIds, bool allChecked, IReadOnlyCollection<string> archived)
    {
        var excluded = MailboxExclusion.Excluded(_persistedStores, storeIds, allChecked, archived);
        if (excluded.Count == 0) return true;
        IReadOnlyList<ArchiveStoreCoverage>? coverage = null;
        try { coverage = ReadCoverage != null ? await ReadCoverage(client, _lifetime) : await client.GetStoreCoverageAsync(_lifetime); }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested && ex is not OutOfMemoryException) { }
        if (Closing) return false;
        var asked = new List<(string Name, int? Emails)>();
        foreach (string id in excluded)
        {
            int? emails = coverage?.FirstOrDefault(c => string.Equals(c.StoreId, id, StringComparison.OrdinalIgnoreCase))?.Emails ?? (coverage != null ? 0 : (int?)null);
            // A mailbox with nothing in the archive loses nothing: no question for it.
            if (emails == 0) continue;
            asked.Add((_names.TryGetValue(id, out var name) ? name : id, emails));
        }
        if (asked.Count == 0) return true;
        string question = MailboxExclusion.Question(asked);
        return ConfirmExclusion != null
            ? ConfirmExclusion(question)
            : CopyableMessageBox.Show(FindForm(), question, L.T("Escludi dall'archivio", "Exclude from the archive"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, L.T("Escludi", "Exclude"), L.T("Annulla", "Cancel")) == DialogResult.Yes;
    }

    private async Task ApplyAsync()
    {
        if (_busy > 0 || _scopeUnknown || Client is not { } client) return;
        _building = true;
        try { SyncAllRow(); }
        finally { _building = false; }

        var all = _rows[AllRowId];
        var stores = _rows.Where(r => r.Key != AllRowId).ToList();
        var archived = stores.Where(r => r.Value.Checked).Select(r => r.Key).ToList();
        if (!all.Checked && archived.Count == 0)
        {
            ApplySavedStores(_persistedStores);
            SetStatus(L.T("Scegli almeno una cassetta oppure spegni l'archivio per il tuo utente.", "Choose at least one mailbox or turn the archive off for your user."), Tone.Warning);
            return;
        }
        if (!await ConfirmExclusionAsync(client, stores.Select(r => r.Key).ToList(), all.Checked, archived))
        {
            ApplySavedStores(_persistedStores);
            SetStatus(L.T("Scelta annullata: cassette e dati dell'archivio invariati.", "Choice cancelled: mailboxes and archive data unchanged."), Tone.Muted);
            return;
        }
        _busy++;
        _grid.Enabled = _profiles.Enabled = _refresh.Enabled = false;
        try
        {
            string json = (all.Checked ? StoreScope.All() : StoreScope.Only(archived)).ToJson();
            if (WriteStores != null) await WriteStores(client, json, _lifetime);
            else await client.SetMetaAsync(ArchiveScope.StoresKey, json, _lifetime);
            if (Closing) return;
            ApplySavedStores(ParseSavedStores(json));
            SetStatus(L.T("Salvato: Outlook applica la scelta al prossimo passaggio.", "Saved: Outlook applies the choice at the next pass."), Tone.Success);
        }
        catch (Exception ex)
        {
            if (Closing) return;
            try
            {
                string? saved = ReadStores != null ? await ReadStores(client, _lifetime) : await client.GetMetaAsync(ArchiveScope.StoresKey, _lifetime);
                if (Closing) return;
                ApplySavedStores(ParseSavedStores(saved));
                SetStatus(L.T("Salvataggio non confermato: ", "Saving not confirmed: ") + ErrorText.For(ex) + L.T(" Sono mostrate le scelte rilette dall'archivio.", " The choices read again from the archive are shown."), Tone.Danger);
            }
            catch (Exception readError)
            {
                if (Closing) return;
                MarkStoresUnknown();
                SetStatus(L.T("Stato delle cassette non verificabile: ", "Mailbox status cannot be verified: ") + ErrorText.For(readError) + L.T(" Premi Aggiorna prima di modificare le scelte.", " Press Refresh before changing the choices."), Tone.Danger);
            }
        }
        finally
        {
            _busy--;
            if (!Closing)
            {
                _profiles.Enabled = _refresh.Enabled = true;
                _grid.Enabled = !_scopeUnknown && _mine.CheckState == CheckState.Checked;
            }
        }
    }

    private void SetStatus(string text, Tone tone)
    {
        if (_preferenceError != null)
        {
            text = _preferenceError + (text.Length > 0 ? "\n" + text : "");
            tone = Tone.Warning;
        }
        _status.Text = text;
        _status.Visible = text.Length > 0;
        Theme.SetTone(_status, tone);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _poll.Dispose();
        base.Dispose(disposing);
    }
}
