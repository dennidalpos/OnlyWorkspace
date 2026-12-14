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

    private void ApplyProfileIdChange()
    {
        if (_isLoading || _lstProfiles.SelectedItem is not ProfileItem item) return;

        var profile = item.Profile;
        string oldId = profile.Id;
        string newId = _txtProfileId.Text.Trim();
        switch (Profiles.Rename(profile, newId))
        {
            case RenameOutcome.Unchanged:
                return;
            case RenameOutcome.Invalid:
                CopyableMessageBox.Show(this, L.T("L'ID profilo deve essere univoco e non vuoto.", "The profile ID must be unique and not empty."), L.T("ID non valido", "Invalid ID"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtProfileId.Text = profile.Id;
                return;
        }

        RefreshProfileNames();

        LogActivity(L.T($"Profilo rinominato da '{oldId}' a '{newId}'.", $"Profile renamed from '{oldId}' to '{newId}'."));
        MarkDirty();
        ResetWebSupport();
    }

    private ProviderCapabilities CurrentCaps() => _cmbProvider.SelectedItem as ProviderCapabilities ?? ProviderCatalog.All[0];

    private bool IsDefaultProfile(LlmProfileConfig profile) => Profiles.IsDefault(profile);

    /// <summary>Re-reads names and the default marker in the profile list and in the default-profile combo.</summary>
    private void RefreshProfileNames(bool combo = true)
    {
        _refreshingList = true;
        try
        {
            // Re-assigning an entry is the only way to make a ListBox call ToString() again.
            for (int i = 0; i < _lstProfiles.Items.Count; i++) _lstProfiles.Items[i] = _lstProfiles.Items[i];
            if (!combo) return;

            _cmbDefaultProfile.Items.Clear();
            foreach (var p in _config.Profiles)
            {
                var choice = new DefaultChoice(p);
                _cmbDefaultProfile.Items.Add(choice);
                if (IsDefaultProfile(p)) _cmbDefaultProfile.SelectedItem = choice;
            }

        }
        finally
        {
            _refreshingList = false;
        }
    }

    private static string LimitsKey(LlmProfileConfig p) => p.Id + "|" + p.Type + "|" + p.BaseUrl + "|" + p.Model;

    /// <summary>Limits and capabilities of the selected profile's model when read for exactly that model.</summary>
    private ModelInfo? CurrentModelInfo() =>
        _lstProfiles.SelectedItem is ProfileItem item && _modelLimitsKey == LimitsKey(item.Profile) ? _modelInfo : null;

    /// <summary>Capabilities read in this session, else those saved in the profile for the same model and endpoint.</summary>
    private ModelCapabilities? CurrentCapabilities()
    {
        if (CurrentModelInfo() is { } info) return info.Capabilities;
        return _lstProfiles.SelectedItem is ProfileItem item && item.Profile.ModelCapabilities is { } saved && saved.Matches(item.Profile)
            ? saved.Capabilities : null;
    }

    /// <summary>Limits under the model field; capabilities in «Avanzate».</summary>
    private void ShowModelLimits()
    {
        var caps = CurrentCaps();
        var info = CurrentModelInfo();
        int window = info?.ContextWindow ?? (_lstProfiles.SelectedItem is ProfileItem p && p.Profile.ModelCapabilities is { } saved && saved.Matches(p.Profile) ? saved.ContextWindow : 0);

        Theme.SetTone(_lblModelLimits, Tone.Muted);
        if (window <= 0)
        {
            _lblModelLimits.Text = "";
        }
        else if (caps.SupportsNumCtx)
        {
            bool over = (int)_numNumCtx.Value > window;
            Theme.SetTone(_lblModelLimits, over ? Tone.Danger : Tone.Muted);
            _lblModelLimits.Text = L.T($"Contesto massimo {ProviderCatalog.Tokens(window)}", $"Maximum context {ProviderCatalog.Tokens(window)}") + (over ? L.T(" · NumCtx oltre il limite", " · NumCtx over the limit") : "");
        }
        else
        {
            _lblModelLimits.Text = L.T($"Contesto {ProviderCatalog.Tokens(window)}", $"Context {ProviderCatalog.Tokens(window)}") +
                                   (info?.MaxOutputTokens > 0 ? L.T($" · risposta {ProviderCatalog.Tokens(info.MaxOutputTokens)}", $" · answer {ProviderCatalog.Tokens(info.MaxOutputTokens)}") : "");
        }
        // Hidden when empty: the auto-sized row collapses instead of leaving a gap.
        _lblModelLimits.Visible = _lblModelLimits.Text.Length > 0;

        RefreshCapabilityRows();
        _chkDisableThinking.Enabled = !_isLocked && caps.SupportsThinkToggle && CurrentCapabilities()?.Reasoning != CapabilityState.Unsupported;
    }

    /// <summary>Catalog preset matching the profile values, else custom (Ollama; the list is empty for cloud).</summary>
    private void SelectMatchingPreset()
    {
        if (_lstProfiles.SelectedItem is not ProfileItem item) return;
        var match = ProviderCatalog.MatchPreset(item.Profile);
        _cmbPreset.SelectedItem = _cmbPreset.Items.Contains(match) ? match : null;
    }

    /// <summary>
    /// Reads limits and capabilities from the provider's model endpoint: no text generation and no cost.
    /// No-op without a model or for connectors that publish nothing.
    /// </summary>
    /// <returns>Why nothing was read, for «Diagnosi»; null when read (or nothing to read).</returns>
    private Task<string?> LoadModelLimitsAsync(LlmProfileConfig p) => LoadModelLimitsCoreAsync(p, default);

    private async Task<string?> LoadModelLimitsCoreAsync(LlmProfileConfig p, System.Threading.CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(p.Model)) return L.T("Inserisci il modello.", "Enter the model.");
        var caps = ProviderCatalog.Get(p.Type);
        if (caps.Capabilities == CapabilitySource.None) return null;
        string key = LimitsKey(p);
        string? secret = Profiles.SecretFor(p.Id);
        if (caps.RequiresSecret && secret == null && !string.Equals(p.AuthType, "none", StringComparison.OrdinalIgnoreCase)) return L.T("Inserisci la chiave di accesso.", "Enter the access key.");

        ModelInfo? info = null;
        try
        {
            var client = (ConnectionClientFactory ?? ((profile, key) => LlmClientFactory.CreateClient(profile, key)))(p, secret);
            try
            {
                using var cts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _archiveLifetime.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                info = await client.GetModelInfoAsync(p.Model, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
            }
            finally
            {
                (client as IDisposable)?.Dispose();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (IsDisposed || _archiveLifetime.IsCancellationRequested) return null;
            if (!IsDisposed) LogActivity(L.T($"Capacità del modello '{p.Model}' non lette: {ex.Message}", $"Capabilities of the model '{p.Model}' not read: {ex.Message}"));
            return L.T("Capacità non lette: ", "Capabilities not read: ") + ErrorText.For(ex);
        }

        // Closed during the 10 s wait: nothing left to show.
        if (IsDisposed || _lstProfiles.SelectedItem is not ProfileItem selected || selected.Profile != p || LimitsKey(p) != key) return null;
        _modelInfo = info;
        _modelLimitsKey = key;
        // Kept with the profile for the next session, with the probes of the same model; saved with the next Salva, not on its own.
        if (info != null)
        {
            var cache = CacheFor(p);
            cache.CheckedUtc = DateTime.UtcNow;
            cache.ContextWindow = info.ContextWindow;
            cache.Capabilities = info.Capabilities;
        }
        RefillPresets();
        ShowModelLimits();
        ResetWebSupport();
        return info == null ? L.T("Il servizio non pubblica le capacità di questo modello: le prove di «Diagnosi» le verificano.", "The service does not publish this model's capabilities: the «Diagnostics» tests verify them.") : null;
    }

    private void LstProfiles_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_refreshingList || _lstProfiles.SelectedItem is not ProfileItem item) return;
        _webOffReason = null;
        Ui.ShowView(_profileHost);
        _diagnosis.CancelAll();
        SetProbeStatus(ProbeIdle, Tone.Muted);

        bool wasLoading = _isLoading;
        _isLoading = true;
        try
        {
            var p = item.Profile;
            var caps = ProviderCatalog.Get(p.Type);
            _txtProfileId.Text = p.Id;
            _txtDisplayName.Text = p.DisplayName;
            _cmbProvider.Items.Clear();
            _cmbProvider.Items.AddRange(ProviderCatalog.All.Cast<object>().ToArray());
            _cmbProvider.SelectedItem = caps;
            _txtEndpoint.Text = p.BaseUrl;
            _txtModel.Text = p.Model;
            _txtToken.Text = _inMemorySecrets.TryGetValue(p.Id, out var secret) ? secret : string.Empty;
            _txtWebSearchKey.Text = _inMemoryWebSecrets.TryGetValue(p.Id, out var webSecret) ? webSecret : string.Empty;
            _txtWebSearchKey.Enabled = p.Type == ProviderCatalog.Ollama;
            SetRowVisible(_txtWebSearchKey, caps.WebSearch == WebSearchMode.OllamaCom);

            FillProviderLists(caps);
            _cmbAuthType.SelectedItem = caps.AuthTypes.FirstOrDefault(a => a.Equals(p.AuthType, StringComparison.OrdinalIgnoreCase)) ?? caps.AuthTypes[0];

            SetNumeric(_numNumCtx, p.NumCtx);
            SetNumeric(_numMaxTokens, p.MaxOutputTokens);
            SetNumeric(_numBudget, p.ContextBudgetTokens);
            SetNumeric(_numTemp, (decimal)p.Temperature);
            _txtKeepAlive.Text = p.KeepAlive;
            _chkDisableThinking.Checked = p.DisableThinking;
            SetNumeric(_numFirstTokenTimeout, p.FirstTokenTimeoutSeconds);
            SetNumeric(_numIdleTimeout, p.IdleTimeoutSeconds);
            _chkUseProxy.Checked = p.UseSystemProxy;
            _chkExternal.Checked = p.IsExternal;
            foreach (CheckBox box in _webActions.Controls)
                box.Checked = (p.WebSearchActions ?? new List<string>()).Contains((string)box.Tag!, StringComparer.OrdinalIgnoreCase);
            _chkAllowAttachments.Checked = p.AllowAttachmentUpload;
            // The option is the user's choice for a local profile; a cloud profile always masks both and never stores that as the option.
            _chkPseudonymizeAmounts.Checked = p.PseudonymizeAmounts;
            _chkPseudonymizeDates.Checked = p.PseudonymizeDates;
            _chkLocalRecognition.Checked = p.LocalRecognition;
            _cmbExposure.SelectedItem = _cmbExposure.Items.Cast<ExposureItem>().First(i => i.Level == p.Exposure);
            _cmbRegion.SelectedItem = _cmbRegion.Items.Cast<RegionItem>().First(i => i.Region == p.ServiceRegion);
            ShowExposure();
            SelectMatchingPreset();

            SetTestResult("", Tone.Normal);
        }
        finally
        {
            _isLoading = wasLoading;
        }

        ApplyModelHint();
        ShowModelLimits();
        ResetWebSupport();
        _ = LoadModelLimitsAsync(item.Profile);
        ApplyCapabilities();
        UpdateBudgetHint();
    }

    private void OnProfileFieldChanged()
    {
        if (_isLoading) return;
        _diagnosis.CancelConnection();
        UpdateSelectedProfileFromUi();
        MarkDirty();
    }

    private const int EmSetCueBanner = 0x1501;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string text);

    /// <summary>What an empty model box says: providers without a default model have no suggestion to fill in.</summary>
    private string ModelHint => string.IsNullOrWhiteSpace(_txtModel.Text) && CurrentCaps().DefaultModel.Length == 0
        ? L.T("Scegli il modello con «Scegli modello…»", "Choose the model with «Choose model…»") : string.Empty;

    private void ApplyModelHint()
    {
        if (_txtModel.IsHandleCreated) SendMessage(_txtModel.Handle, EmSetCueBanner, IntPtr.Zero, ModelHint);
    }

    /// <summary>Provider switch: propose its defaults where the field still holds the old provider's default.</summary>
    private void OnProviderChanged()
    {
        if (_isLoading || _lstProfiles.SelectedItem is not ProfileItem item) return;

        var oldCaps = ProviderCatalog.Get(item.Profile.Type);
        var caps = CurrentCaps();
        if (oldCaps == caps) return;

        _isLoading = true;
        try
        {
            if (string.IsNullOrWhiteSpace(_txtEndpoint.Text) || _txtEndpoint.Text.Trim() == oldCaps.DefaultBaseUrl)
            {
                _txtEndpoint.Text = caps.DefaultBaseUrl;
            }
            if (string.IsNullOrWhiteSpace(_txtModel.Text) || _txtModel.Text.Trim() == oldCaps.DefaultModel)
            {
                _txtModel.Text = caps.DefaultModel;
            }

            var auth = _cmbAuthType.SelectedItem as string;
            FillProviderLists(caps);
            _cmbAuthType.SelectedItem = auth != null && caps.AuthTypes.Contains(auth) ? auth : caps.AuthTypes[0];

            if (caps.IsExternal) _chkExternal.Checked = true;
            else if (oldCaps.IsExternal)
            {
                _chkExternal.Checked = false;
                item.Profile.External = false;
            }

            if (caps.SupportsNumCtx) ApplyPreset(ProviderCatalog.Presets.First(p => p.ContextWindow == 16384));
            item.Profile.ModelCapabilities = null;
            if (_chkWebSearch.Checked) _webOffReason = L.T("il servizio IA è cambiato", "the AI service changed");
            _chkWebSearch.Checked = false;
            item.Profile.WebSearchEnabled = false;
        }
        finally
        {
            _isLoading = false;
        }

        UpdateSelectedProfileFromUi();
        ApplyCapabilities();
        ApplyModelHint();
        // The limits under the model belong to the old provider's model: re-read from the (now cleared) cache.
        ShowModelLimits();
        UpdateBudgetHint();
        MarkDirty();
        InvalidateWebSupport();
    }

    private const string CloudPresetNone = "(indirizzo manuale)";

    /// <summary>The preset row exists only for «Compatibile OpenAI»; it shows the preset the address matches.</summary>
    private void SyncCloudPreset(ProviderCapabilities caps)
    {
        if (_cmbCloudPreset == null) return;
        SetRowVisible(_cmbCloudPreset, caps.Type == ProviderCatalog.OpenAICompatible);
        _syncingPreset = true;
        try { _cmbCloudPreset.SelectedItem = CloudProviderPresets.Match(_txtEndpoint.Text) ?? (object)CloudPresetNone; }
        finally { _syncingPreset = false; }
    }

    private void OnCloudPresetChosen()
    {
        if (_syncingPreset || _isLoading || _cmbCloudPreset.SelectedItem is not CloudProviderPreset preset) return;
        _txtEndpoint.Text = preset.BaseUrl;
        _chkExternal.Checked = true;
    }

    private void FillProviderLists(ProviderCapabilities caps)
    {
        SyncCloudPreset(caps);
        _cmbAuthType.Items.Clear();
        _cmbAuthType.Items.AddRange(caps.AuthTypes.Cast<object>().ToArray());

        RefillPresets(caps);
        Tip(_cmbProvider, caps.DisplayName + (caps.IsExternal ? " (cloud)" : caps.Type == ProviderCatalog.OpenAICompatible ? " (destinazione dall'indirizzo)" : " (locale)") +
            (caps.Type == ProviderCatalog.OpenAICompatible ? L.T("\nInserisci l'indirizzo. Lettura delle capacità specifiche e ricerca web non disponibili.", "\nEnter the address. Reading specific capabilities and web search not available.") : "") +
            (caps.LiveProven ? "" : "\n" + ProviderCapabilities.UntestedNote) +
            L.T("\nSi applica con Salva. Documentazione: ", "\nApplies with Save. Documentation: ") + caps.DocsUrl);
    }

    /// <summary>Presets only for a fixed client-side window, and only those within the model's declared maximum.</summary>
    private void RefillPresets(ProviderCapabilities? caps = null)
    {
        caps ??= CurrentCaps();
        var selected = _cmbPreset.SelectedItem;
        bool syncing = _syncingContext;
        _syncingContext = true;
        try
        {
            _cmbPreset.Items.Clear();
            if (caps.SupportsNumCtx)
            {
                int window = CurrentModelInfo()?.ContextWindow ?? 0;
                _cmbPreset.Items.AddRange(ProviderCatalog.PresetsFor(window).Cast<object>().ToArray());
            }
            if (selected != null && _cmbPreset.Items.Contains(selected)) _cmbPreset.SelectedItem = selected;
            else SelectMatchingPreset();
        }
        finally
        {
            _syncingContext = syncing;
        }
    }

    /// <summary>Enables only the fields the provider actually uses.</summary>
    private void ApplyCapabilities()
    {
        var caps = CurrentCaps();
        _cmbPreset.Enabled = _numNumCtx.Enabled = _numMaxTokens.Enabled = _numBudget.Enabled = caps.SupportsNumCtx;
        _txtKeepAlive.Enabled = caps.SupportsKeepAlive;
        _chkDisableThinking.Enabled = caps.SupportsThinkToggle && CurrentCapabilities()?.Reasoning != CapabilityState.Unsupported;
        _cmbAuthType.Enabled = caps.AuthTypes.Count > 1;
        bool usesSecret = !string.Equals(_cmbAuthType.SelectedItem as string, "none", StringComparison.OrdinalIgnoreCase);
        _txtToken.Enabled = usesSecret;
        _chkShowToken.Enabled = usesSecret;
        // No key to type with «none»: the row goes away instead of showing a disabled field.
        SetRowVisible(_tokenRow, usesSecret);
        bool remote = Uri.TryCreate(_txtEndpoint.Text.Trim(), UriKind.Absolute, out var endpoint) && !ConfigurationValidator.IsLoopback(endpoint);
        if (_lstProfiles.SelectedItem is ProfileItem selected)
        {
            bool loading = _isLoading;
            _isLoading = true;
            try { _chkExternal.Checked = selected.Profile.IsExternal; }
            finally { _isLoading = loading; }
        }
        _chkExternal.Enabled = !caps.IsExternal && !remote;
        _cmbExposure.Enabled = _chkExternal.Checked;
        _cmbRegion.Enabled = _chkExternal.Checked;
        // Local profiles choose; a cloud profile always masks amounts and dates, so the options go away instead of showing a fixed state.
        _chkPseudonymizeAmounts.Enabled = _chkPseudonymizeDates.Enabled = !_chkExternal.Checked;
        SetRowVisible(_chkPseudonymizeAmounts, !_chkExternal.Checked);
        SetRowVisible(_chkPseudonymizeDates, !_chkExternal.Checked);
        _chkAllowAttachments.Enabled = _chkExternal.Checked && ExposurePolicy.For(SelectedExposure).Attachments;
        _lblAttachmentsNote.Text = !_chkExternal.Checked ? L.T("Profilo locale: gli allegati non escono dal PC.", "Local profile: attachments do not leave the PC.")
            : _chkAllowAttachments.Enabled ? L.T("Il testo degli allegati esce pseudonimizzato.", "Attachment text leaves pseudonymized.") : L.T("Disponibile solo con Esteso.", "Available only with Extended.");
        ShowExposure();
        _txtWebSearchKey.Enabled = caps.WebSearch == WebSearchMode.OllamaCom;
        SetRowVisible(_txtWebSearchKey, caps.WebSearch == WebSearchMode.OllamaCom);
        if (_isLocked)
        {
            // Another profile shown while locked: unlocking must restore the states of this profile, not of the one locked first.
            foreach (var control in new Control[] { _cmbPreset, _numNumCtx, _numMaxTokens, _numBudget, _txtKeepAlive, _chkDisableThinking,
                         _cmbAuthType, _txtToken, _chkShowToken, _chkExternal, _cmbExposure, _cmbRegion, _chkAllowAttachments, _chkPseudonymizeAmounts, _chkPseudonymizeDates, _chkLocalRecognition, _txtWebSearchKey })
                _lockedControls[control] = control.Enabled;
            foreach (var page in _pages) LockInputs(page);
        }
    }

    /// <summary>Caller must hold _isLoading or _syncingContext.</summary>
    private void ApplyPreset(ContextPreset preset)
    {
        _cmbPreset.SelectedItem = preset;
        if (preset.IsCustom) return;

        SetNumeric(_numNumCtx, preset.ContextWindow);
        SetNumeric(_numMaxTokens, preset.MaxOutputTokens);
        SetNumeric(_numBudget, preset.Budget);
    }

    private void OnPresetChanged()
    {
        if (_isLoading || _syncingContext || _cmbPreset.SelectedItem is not ContextPreset preset || preset.IsCustom) return;

        _syncingContext = true;
        try
        {
            ApplyPreset(preset);
        }
        finally
        {
            _syncingContext = false;
        }

        UpdateSelectedProfileFromUi();
        UpdateBudgetHint();
        MarkDirty();
    }

    /// <summary>Manual edit: Ollama budget follows num_ctx − output − margin; preset falls back to custom when no longer matching.</summary>
    private void OnContextValueChanged(bool recomputeBudget)
    {
        if (_isLoading || _syncingContext) return;

        _syncingContext = true;
        try
        {
            if (recomputeBudget && CurrentCaps().SupportsNumCtx)
            {
                SetNumeric(_numBudget, ProviderCatalog.ComputeBudget((int)_numNumCtx.Value, (int)_numMaxTokens.Value));
            }
            UpdateSelectedProfileFromUi();
            SelectMatchingPreset();
        }
        finally
        {
            _syncingContext = false;
        }

        UpdateBudgetHint();
        MarkDirty();
    }

    private void UpdateBudgetHint()
    {
        if (!CurrentCaps().SupportsNumCtx)
        {
            _lblBudgetHint.Visible = false;
            return;
        }

        int numCtx = (int)_numNumCtx.Value;
        int output = (int)_numMaxTokens.Value;
        int suggested = ProviderCatalog.ComputeBudget(numCtx, output);
        bool overflows = (int)_numBudget.Value + output > numCtx;
        Tip(_numBudget, L.T($"Solo Ollama: consigliati {suggested} token. Email e allegati devono entrare interi; altrimenti il riquadro si ferma. Si applica con Salva.", $"Ollama only: {suggested} tokens recommended. Emails and attachments must fit whole; otherwise the pane stops. Applies with Save."));
        _lblBudgetHint.Visible = overflows;
        if (overflows)
        {
            Theme.SetTone(_lblBudgetHint, Tone.Danger);
            _lblBudgetHint.Text = L.T($"Budget + output superano NumCtx (consigliato {suggested})", $"Budget + output exceed NumCtx (recommended {suggested})");
        }
    }

    private void UpdateSelectedProfileFromUi()
    {
        // While the editor is being filled from a profile, field change events must not write
        // half-populated UI values back into it (this used to wipe BaseUrl/Model).
        if (_isLoading) return;

        if (_lstProfiles.SelectedItem is ProfileItem item)
        {
            var caps = CurrentCaps();
            var p = item.Profile;
            string? previousPolicy = _diagnosis.Busy ? ConversationPolicy.Key(p) : null;
            p.DisplayName = _txtDisplayName.Text.Trim();
            p.Type = caps.Type;
            p.BaseUrl = _txtEndpoint.Text.Trim();
            p.Model = _txtModel.Text.Trim();
            p.AuthType = _cmbAuthType.SelectedItem as string ?? caps.AuthTypes[0];
            p.ContextBudgetTokens = (int)_numBudget.Value;
            p.NumCtx = (int)_numNumCtx.Value;
            p.MaxOutputTokens = (int)_numMaxTokens.Value;
            p.Temperature = (double)_numTemp.Value;
            p.KeepAlive = _txtKeepAlive.Text.Trim();
            p.DisableThinking = _chkDisableThinking.Checked;
            p.FirstTokenTimeoutSeconds = (int)_numFirstTokenTimeout.Value;
            p.IdleTimeoutSeconds = (int)_numIdleTimeout.Value;
            p.UseSystemProxy = _chkUseProxy.Checked;
            p.AllowAttachmentUpload = p.IsExternal && _chkAllowAttachments.Checked;
            p.Exposure = SelectedExposure;
            p.ServiceRegion = SelectedRegion;
            p.PseudonymizeAmounts = _chkPseudonymizeAmounts.Checked;
            p.PseudonymizeDates = _chkPseudonymizeDates.Checked;
            p.LocalRecognition = _chkLocalRecognition.Checked;
            if (_chkWebSearch.Enabled) p.WebSearchEnabled = _chkWebSearch.Checked;
            p.WebSearchActions = _webActions.Controls.Cast<CheckBox>().Where(b => b.Checked).Select(b => (string)b.Tag!).ToList();
            if (previousPolicy != null && previousPolicy != ConversationPolicy.Key(p))
            {
                _diagnosis.CancelConnection();
            }
        }
    }

    private void BtnAddProfile_Click(object? sender, EventArgs e)
    {
        var newProfile = Profiles.Add();
        string newId = newProfile.Id;

        var item = new ProfileItem(newProfile, IsDefaultProfile);
        _lstProfiles.Items.Add(item);
        _lstProfiles.SelectedItem = item;
        RefreshProfileNames();
        LogActivity(L.T($"Aggiunto nuovo profilo '{newId}'.", $"New profile '{newId}' added."));
        MarkDirty();
    }

    private void BtnRemoveProfile_Click(object? sender, EventArgs e)
    {
        if (_lstProfiles.SelectedItem is ProfileItem item)
        {
            if (_config.Profiles.Count <= 1)
            {
                CopyableMessageBox.Show(this, L.T("È necessario mantenere almeno un profilo configurato.", "At least one configured profile must be kept."), L.T("Attenzione", "Warning"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (CopyableMessageBox.Show(this, L.T($"Rimuovere il profilo «{item.Name}»? Le sue chiavi vengono eliminate dal vault al prossimo Salva; senza salvare non cambia nulla.", $"Remove the profile «{item.Name}»? Its keys are deleted from the vault at the next Save; without saving nothing changes."),
                    L.T("Rimuovi profilo", "Remove profile"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            Profiles.Remove(item.Profile);

            int idx = _lstProfiles.SelectedIndex;
            _lstProfiles.Items.Remove(item);
            if (_lstProfiles.Items.Count > 0)
            {
                _lstProfiles.SelectedIndex = Math.Min(idx, _lstProfiles.Items.Count - 1);
            }
            RefreshProfileNames();

            LogActivity(L.T($"Rimosso profilo '{item.Profile.Id}'.", $"Profile '{item.Profile.Id}' removed."));
            MarkDirty();
        }
    }

    // async void handlers (the menu pick too): nothing may escape, or the ConfigTool process ends.
    private async void BtnDetectModels_Click(object? sender, EventArgs e)
    {
        if (_lstProfiles.SelectedItem is not ProfileItem item) return;

        _btnDetectModels.Enabled = false;
        _btnDetectModels.Text = "Rilevamento...";
        try
        {
            UpdateSelectedProfileFromUi();
            var p = item.Profile;
            string? secret = Profiles.SecretFor(p.Id);
            await ModelPicker.PickAsync(_btnDetectModels, p, secret, async m =>
            {
                try
                {
                    _txtModel.Text = m;
                    await LoadModelLimitsAsync(p);
                }
                catch (Exception ex) { if (!IsDisposed) LogActivity(L.T($"Modello '{m}' non applicato: {ex.Message}", $"Model '{m}' not applied: {ex.Message}")); }
            });
        }
        catch (Exception ex) { if (!IsDisposed) LogActivity(L.T($"Rilevamento dei modelli non riuscito: {ex.Message}", $"Model detection failed: {ex.Message}")); }
        finally
        {
            if (!IsDisposed)
            {
                if (_isLocked) _lockedControls[_btnDetectModels] = true;
                _btnDetectModels.Enabled = !_isLocked;
                _btnDetectModels.Text = DetectModelsText;
            }
        }
    }

    /// <summary>
    /// Offline: whether Ricerca web can be ticked. A capability the provider declares (Anthropic server tools,
    /// Ollama tool calling with an ollama.com key) enables it at once; otherwise only the real check does.
    /// </summary>
    private void ResetWebSupport()
    {
        if (_lstProfiles.SelectedItem is not ProfileItem item) return;
        var caps = CurrentCaps();
        bool saved = item.Profile.WebSearchEnabled;
        bool loading = _isLoading;
        _isLoading = true;
        _chkWebSearch.Checked = saved;
        _isLoading = loading;

        var declared = CurrentCapabilities()?.WebSearch ?? CapabilityState.Unknown;
        if (caps.WebSearch == WebSearchMode.OllamaCom && CurrentCapabilities()?.Tools == CapabilityState.Supported)
            declared = _inMemoryWebSecrets.TryGetValue(item.Profile.Id, out var key) && !string.IsNullOrWhiteSpace(key) ? CapabilityState.Supported : CapabilityState.Unknown;
        // A real check of this model, endpoint and key (Diagnosi) wins over the declaration.
        var verified = item.Profile.ModelCapabilities is { } cache && cache.Matches(item.Profile) ? cache.Probe(ProbeKind.Web) : null;
        if (verified?.Outcome == ProbeOutcome.Supported) declared = CapabilityState.Supported;
        else if (verified?.Outcome == ProbeOutcome.Unsupported) declared = CapabilityState.Unsupported;
        bool available = caps.WebSearch != WebSearchMode.None;
        bool usable = available && (saved || declared == CapabilityState.Supported);

        if (_isLocked) _lockedControls[_chkWebSearch] = usable;
        else _chkWebSearch.Enabled = usable;
        _lblWebSupport.Text = !available ? L.T("Non disponibile con questo connettore", "Not available with this connector")
            : declared == CapabilityState.Unsupported ? L.T("Non supportato dal modello", "Not supported by the model")
            : saved ? L.T("Supportato", "Supported")
            : declared == CapabilityState.Supported ? (verified != null ? L.T("Supportato (verificato il ", "Supported (verified on ") + verified.CheckedUtc.ToLocalTime().ToString("dd/MM/yyyy") + ")" : L.T("Supportato (dichiarato dal provider)", "Supported (declared by the provider)"))
            : WebNotChecked;
        Theme.SetTone(_lblWebSupport, usable ? Tone.Success : declared == CapabilityState.Unsupported || !available ? Tone.Muted : Tone.Warning);
        Tip(_lblWebSupport, available ? WebSearchService.Disclosure(item.Profile) : L.T("Il servizio scelto non espone una ricerca web utilizzabile dall'add-in.", "The chosen service does not expose a web search the add-in can use."));
        UpdateWebActionsEnabled();
        _txtWebSearchKey.Enabled = !_isLocked && caps.WebSearch == WebSearchMode.OllamaCom;
    }

    private void UpdateWebActionsEnabled()
    {
        bool on = _chkWebSearch.Checked && (_isLocked ? _lockedControls.TryGetValue(_chkWebSearch, out var enabled) && enabled : _chkWebSearch.Enabled);
        // An external profile searches only for the actions its exposure level permits.
        var policy = _chkExternal.Checked ? ExposurePolicy.For(SelectedExposure) : ExposurePolicy.Local;
        // A box that went off by itself says why: the earlier check belonged to the old model or service (#226).
        _lblWebActionsNote.Text = !on && _webOffReason != null
                ? L.T("«Ricerca web attiva» si è spenta perché ", "«Web search on» was turned off because ") + _webOffReason + L.T(": la verifica precedente non vale più. Riattivala prima di Salva se il nuovo modello la supporta.", ": the earlier check is no longer valid. Turn it on again before Save if the new model supports it.")
            : _chkExternal.Checked && !policy.AnyWeb ? L.T("Nessuna ricerca web a questo livello: serve Esteso.", "No web search at this level: Extended is needed.")
            : !on ? L.T("Attiva «Ricerca web attiva» per scegliere le azioni.", "Turn on «Web search on» to choose the actions.") : "";
        _lblWebActionsNote.Visible = _lblWebActionsNote.Text.Length > 0;
        WrapPermissionNotes();
        foreach (Control box in _webActions.Controls)
        {
            bool allowed = on && policy.AllowsWeb((string)box.Tag!);
            // The saved choice stays (Checked is what Salva writes); while the action cannot be used (Ricerca web off, or
            // not permitted by the exposure level) it is only drawn empty instead of ticked and grey.
            if (box is ThemedCheckBox themed) themed.ShowUnmarked = !allowed;
            if (_isLocked) _lockedControls[box] = allowed;
            else box.Enabled = allowed;
        }
    }

    /// <summary>Model, endpoint or credentials changed: an earlier check no longer applies.</summary>
    private void InvalidateWebSupport()
    {
        if (_isLoading) return;
        if (_chkWebSearch.Checked) _webOffReason ??= L.T("sono cambiati indirizzo o chiave", "the address or key changed");
        if (_lstProfiles.SelectedItem is ProfileItem item) item.Profile.WebSearchEnabled = false;
        ResetWebSupport();
    }

    /// <summary>Outcome of a real web check in Autorizzazioni: only a verified search allows ticking Ricerca web.</summary>
    private void ShowWebSupport(LlmProfileConfig profile, ProbeOutcome outcome, string detail)
    {
        _lblWebSupport.Text = outcome == ProbeOutcome.Supported ? L.T("Supportato", "Supported") : outcome == ProbeOutcome.Unsupported ? L.T("Non supportato", "Not supported") : L.T("Errore di verifica: ", "Check error: ") + detail;
        Theme.SetTone(_lblWebSupport, outcome == ProbeOutcome.Supported ? Tone.Success : outcome == ProbeOutcome.Unsupported ? Tone.Muted : Tone.Danger);
        LogActivity(L.T($"[WEB SEARCH] Profilo '{profile.Id}', modello '{profile.Model}': {_lblWebSupport.Text}", $"[WEB SEARCH] Profile '{profile.Id}', model '{profile.Model}': {_lblWebSupport.Text}"));
        // The width of the panel the label sits in, not a fixed 480 px: a long error wraps inside the card.
        int room = (_lblWebSupport.Parent?.ClientSize.Width ?? 0) - _lblWebSupport.Left - _lblWebSupport.Margin.Horizontal;
        _lblWebSupport.MaximumSize = new Size(Math.Max(Ui.Px(_lblWebSupport, Metrics.WebSupportMinWidth), room), 0);
        bool supported = outcome == ProbeOutcome.Supported;
        if (_isLocked) _lockedControls[_chkWebSearch] = supported;
        else _chkWebSearch.Enabled = supported;
        if (!supported && profile.WebSearchEnabled)
        {
            profile.WebSearchEnabled = false;
            bool loading = _isLoading;
            _isLoading = true;
            _chkWebSearch.Checked = false;
            _isLoading = loading;
            MarkDirty();
        }
        UpdateWebActionsEnabled();
    }

    private ConnectionCheckFlow? _connectionFlow;
    private ConnectionCheckFlow Connection => _connectionFlow ??= new ConnectionCheckFlow(new ConnectionCheckHost(this),
        (profile, key) => (ConnectionClientFactory ?? ((pr, k) => LlmClientFactory.CreateClient(pr, secret: k)))(profile, key));

    private sealed class ConnectionCheckHost : IConnectionCheckHost
    {
        private readonly MainConfigForm _f;
        public ConnectionCheckHost(MainConfigForm form) { _f = form; }
        public bool IsClosed => _f.IsDisposed;
        public DiagnosisRun Diagnosis => _f._diagnosis;
        public bool IsSelected(LlmProfileConfig profile) => _f._lstProfiles.SelectedItem is ProfileItem item && ReferenceEquals(item.Profile, profile);
        public void SetResult(string text, Tone tone, StatusLight? light = null) => _f.SetTestResult(text, tone, light);
        public Task<string?> LoadLimitsAsync(LlmProfileConfig profile, System.Threading.CancellationToken cancellationToken) => _f.LoadModelLimitsCoreAsync(profile, cancellationToken);
        public void LogActivity(string message) => _f.LogActivity(message);
    }

    private async void BtnTestProfile_Click(object? sender, EventArgs e)
    {
        if (_diagnosis.CancelRunning()) return;
        if (_lstProfiles.SelectedItem is not ProfileItem item) return;
        UpdateSelectedProfileFromUi();
        var p = item.Profile;
        string? secret = _inMemorySecrets.TryGetValue(p.Id, out var s) ? s : null;
        string label = _btnTestProfile.Text;
        _btnTestProfile.Text = L.T("Annulla diagnosi", "Cancel diagnostics");
        try
        {
            // The connection answered: the same button goes on with the capability probes (no second command, no extra tick).
            if (await Connection.RunAsync(p, secret) && !IsDisposed) await RunProbesAsync(item);
        }
        finally
        {
            if (!IsDisposed) { _btnTestProfile.Text = label; _btnTestProfile.Enabled = !_isLocked; }
        }
    }

    /// <summary>After a failed validation: the page and profile of the error, with its field focused (#241).</summary>
    internal void ShowIssue(ValidationIssue issue)
    {
        if (issue.ProfileId != null)
        {
            for (int i = 0; i < _lstProfiles.Items.Count; i++)
            {
                if (_lstProfiles.Items[i] is ProfileItem item && string.Equals(item.Profile.Id ?? string.Empty, issue.ProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    _lstProfiles.SelectedIndex = i;
                    break;
                }
            }
        }
        Control? field = IssueField(issue.Field);
        Control? page = field != null ? _pages.FirstOrDefault(p => p.Contains(field))
            : issue.Field == ValidationField.Consent ? _privacyPage.View
            : issue.ProfileId != null ? _pages.FirstOrDefault(p => p.Contains(_lstProfiles)) : null;
        if (page == null) return;
        ShowPage(_pages.IndexOf(page));
        if (field is { Enabled: true }) field.Focus();
        else if (issue.ProfileId != null) _lstProfiles.Focus();
    }

    internal Control? IssueField(string field) => field switch
    {
        ValidationField.ProfileId => _txtProfileId,
        ValidationField.Provider => _cmbProvider,
        ValidationField.Exposure => _cmbExposure,
        ValidationField.Endpoint => _txtEndpoint,
        ValidationField.Budget => _numBudget,
        ValidationField.MaxOutput => _numMaxTokens,
        ValidationField.NumCtx => _numNumCtx,
        ValidationField.Temperature => _numTemp,
        ValidationField.FirstTokenTimeout => _numFirstTokenTimeout,
        ValidationField.IdleTimeout => _numIdleTimeout,
        ValidationField.DefaultProfile => _cmbDefaultProfile,
        _ => null
    };
}
