using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OnlyWorkspace.ConfigTool.Services;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Infrastructure.Llm;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

/// <summary>What the capability probes need from the configuration window (#177).</summary>
internal interface IProbeHost
{
    /// <summary>True while the window fills its controls from a profile.</summary>
    bool IsLoading { get; }
    /// <summary>True once the window was closed: late answers are dropped.</summary>
    bool IsClosed { get; }
    DiagnosisRun Diagnosis { get; }
    /// <summary>True while this profile is the one selected in the list.</summary>
    bool IsSelected(LlmProfileConfig profile);
    /// <summary>Service, authentication, endpoint and model: the outcomes still apply while it is unchanged.</summary>
    string CapabilityKey(LlmProfileConfig profile);
    string? SecretFor(string profileId);
    string? WebSecretFor(string profileId);
    void SetStatus(string text, Tone tone, StatusLight? light = null);
    /// <summary>Keeps one result in the profile's cache, marks the window dirty and redraws the capability rows.</summary>
    void RecordResult(LlmProfileConfig profile, CapabilityProbeResult result);
    void ShowWebSupport(LlmProfileConfig profile, ProbeOutcome outcome, string detail);
    void LogActivity(string message);
}

/// <summary>
/// The probing stage of «Diagnosi» (#177), after the connection answered. The results of a run whose profile changed
/// meanwhile (selection, model, endpoint, key) are dropped: a late answer never paints another configuration.
/// </summary>
internal sealed class ProbeFlow
{
    /// <summary>Runs the probes; replaceable so a test needs no network.</summary>
    internal delegate Task ProbeRunner(ILlmClient client, ILlmClient reasoningClient, IEnumerable<ProbeKind> kinds,
        Func<CancellationToken, Task<(bool?, string)>>? web, IProgress<CapabilityProbeResult> progress, CancellationToken cancellationToken);

    private readonly IProbeHost _host;
    private readonly Func<LlmProfileConfig, string?, ILlmClient> _createClient;
    private readonly ProbeRunner _run;
    private readonly Func<LlmProfileConfig, string?, string?, CancellationToken, Task<(bool?, string)>> _webProbe;

    public ProbeFlow(IProbeHost host, Func<LlmProfileConfig, string?, ILlmClient>? createClient = null, ProbeRunner? run = null,
        Func<LlmProfileConfig, string?, string?, CancellationToken, Task<(bool?, string)>>? webProbe = null)
    {
        _host = host;
        _createClient = createClient ?? ((p, secret) => LlmClientFactory.CreateClient(p, secret));
        _run = run ?? ((c, r, k, w, pr, ct) => ModelCapabilityProbe.RunAsync(c, r, k, w, pr, ct));
        _webProbe = webProbe ?? WebProbeAsync;
    }

    public async Task RunAsync(LlmProfileConfig p)
    {
        if (_host.IsLoading || _host.Diagnosis.ProbeRunning) return;
        if (string.IsNullOrWhiteSpace(p.Model) || string.IsNullOrWhiteSpace(p.BaseUrl))
        {
            _host.SetStatus(L.T("Inserisci indirizzo e modello prima della diagnosi.", "Enter address and model before the diagnostics."), Tone.Warning);
            return;
        }

        string key = _host.CapabilityKey(p);
        string? secret = _host.SecretFor(p.Id);
        string? webSecret = _host.WebSecretFor(p.Id);
        bool webAvailable = ProviderCatalog.Get(p.Type).WebSearch != WebSearchMode.None;
        var kinds = new List<ProbeKind> { ProbeKind.Text, ProbeKind.Json, ProbeKind.Reasoning };
        if (webAvailable) kinds.Add(ProbeKind.Web);

        bool Current() => !_host.IsClosed && _host.IsSelected(p) && _host.CapabilityKey(p) == key && secret == _host.SecretFor(p.Id);

        var run = new CancellationTokenSource();
        _host.Diagnosis.BeginProbe(run);
        int done = 0;
        var progress = new Progress<CapabilityProbeResult>(result =>
        {
            done++;
            if (!Current()) return;
            _host.RecordResult(p, result);
            if (result.Kind == ProbeKind.Web) _host.ShowWebSupport(p, result.Outcome, result.Detail);
            // Posted: a callback may land after the run ended, and must not overwrite its final status.
            if (_host.Diagnosis.IsProbe(run)) _host.SetStatus(L.T($"Prova {done} di {kinds.Count}: {ProbeName(result.Kind)} {OutcomeWord(result.Outcome)}.", $"Test {done} of {kinds.Count}: {ProbeName(result.Kind)} {OutcomeWord(result.Outcome)}."), Tone.Warning, StatusLight.Working);
        });

        var plain = Probing(p, reasoning: false);
        var thinking = Probing(p, reasoning: true);
        ILlmClient? client = null, reasoningClient = null;
        try
        {
            client = _createClient(plain, secret);
            reasoningClient = _createClient(thinking, secret);
            _host.SetStatus(L.T($"Prove in corso (0 di {kinds.Count})…", $"Tests in progress (0 of {kinds.Count})…"), Tone.Warning, StatusLight.Working);
            Func<CancellationToken, Task<(bool?, string)>>? web = webAvailable ? ct => _webProbe(p, secret, webSecret, ct) : null;
            await _run(client, reasoningClient, kinds, web, progress, run.Token);
            if (Current())
            {
                _host.SetStatus(L.T("Diagnosi completata. Gli esiti si salvano con Salva.", "Diagnostics completed. The outcomes are saved with Save."), Tone.Success);
                _host.LogActivity(L.T($"[CAPACITÀ] Profilo '{p.Id}', modello '{p.Model}': diagnosi completata.", $"[CAPABILITIES] Profile '{p.Id}', model '{p.Model}': diagnostics completed."));
            }
        }
        catch (OperationCanceledException)
        {
            if (Current()) _host.SetStatus(L.T($"Diagnosi interrotta: {done} di {kinds.Count} esiti conservati.", $"Diagnostics stopped: {done} of {kinds.Count} outcomes kept."), Tone.Warning);
        }
        catch (Exception ex)
        {
            if (Current()) _host.SetStatus(L.T("Diagnosi non avviata: ", "Diagnostics not started: ") + ErrorText.For(ex), Tone.Danger);
        }
        finally
        {
            (client as IDisposable)?.Dispose();
            (reasoningClient as IDisposable)?.Dispose();
            _host.Diagnosis.EndProbe(run);
            run.Dispose();
        }
    }

    internal static string ProbeName(ProbeKind kind) => kind switch
    {
        ProbeKind.Text => L.T("risposta testuale", "text answer"),
        ProbeKind.Json => L.T("JSON strutturato", "structured JSON"),
        ProbeKind.Reasoning => L.T("ragionamento", "reasoning"),
        _ => L.T("Ricerca web", "Web search")
    };

    internal static string OutcomeWord(ProbeOutcome outcome) => outcome switch
    {
        ProbeOutcome.Supported => L.T("riuscita", "succeeded"),
        ProbeOutcome.Unsupported => L.T("non supportata", "not supported"),
        _ => L.T("inconcludente", "inconclusive")
    };

    /// <summary>
    /// The profile as configured, without the cached capabilities; the reasoning probe allows thinking, the
    /// others do not, so they stay short. Timeouts are bounded by the probe's own 60 seconds.
    /// </summary>
    internal static LlmProfileConfig Probing(LlmProfileConfig p, bool reasoning)
    {
        var copy = JsonSerializer.Deserialize<LlmProfileConfig>(JsonSerializer.Serialize(p))!;
        copy.ModelCapabilities = null;
        copy.DisableThinking = !reasoning;
        // Same temperature as real use: the profile's for text and reasoning, 0 for the structured probe (set by the client).
        return copy;
    }

    /// <summary>The real web check, with only what it needs of the profile (no exposure, actions or cached capabilities).</summary>
    internal static async Task<(bool?, string)> WebProbeAsync(LlmProfileConfig profile, string? secret, string? webSecret, CancellationToken cancellationToken)
    {
        var check = new LlmProfileConfig
        {
            Type = profile.Type,
            BaseUrl = profile.BaseUrl,
            Model = profile.Model,
            AuthType = profile.AuthType,
            External = profile.External,
            UseSystemProxy = profile.UseSystemProxy
        };
        using var search = WebSearchService.ForCheck(check, secret, webSecret);
        var support = await search.CheckSupportAsync(cancellationToken);
        return support switch
        {
            WebSearchSupport.Supported => (true, L.T("Ricerca di prova eseguita dal servizio.", "Test search run by the service.")),
            WebSearchSupport.Unsupported => (false, L.T("Il modello ha risposto senza cercare sul web.", "The model answered without searching the web.")),
            _ => (null, L.T("Verifica non conclusa: ", "Check not concluded: ") + (search.LastCheckError ?? L.T("nessuna ricerca eseguita", "no search run")))
        };
    }
}
