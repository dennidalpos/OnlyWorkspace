using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CapabilityState { Unknown, Supported, Unsupported }

/// <summary>Model capabilities as declared by the provider; Unknown when it does not publish them.</summary>
public sealed class ModelCapabilities
{
    public CapabilityState Tools { get; set; }
    public CapabilityState Reasoning { get; set; }
    /// <summary>Effort or thinking levels the model accepts, when declared.</summary>
    public List<string> ReasoningLevels { get; set; } = new();
    public CapabilityState WebSearch { get; set; }
    public CapabilityState Vision { get; set; }
    public CapabilityState StructuredOutput { get; set; }
    /// <summary>Endpoint the values were read from (shown as tooltip).</summary>
    public string Source { get; set; } = string.Empty;

    public bool AnyKnown => new[] { Tools, Reasoning, WebSearch, Vision, StructuredOutput }.Any(s => s != CapabilityState.Unknown);

    public static CapabilityState From(bool? value) => value switch
    {
        true => CapabilityState.Supported,
        false => CapabilityState.Unsupported,
        _ => CapabilityState.Unknown
    };
}

/// <summary>Limits (0 = not declared) and capabilities a provider declares for one model.</summary>
public sealed class ModelInfo
{
    public int ContextWindow { get; set; }
    public int MaxOutputTokens { get; set; }
    public ModelCapabilities Capabilities { get; set; } = new();
}

/// <summary>The functions the app can try on a model with synthetic data; Vision and Tools are only declared.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProbeKind { Text, Json, Reasoning, Web }

/// <summary>A timeout or a refused key is Inconclusive, never Unsupported: it says nothing about the model.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProbeOutcome { Supported, Unsupported, Inconclusive }

/// <summary>Outcome of one explicit probe, with what was observed (no secrets, no Outlook data).</summary>
public sealed class CapabilityProbeResult
{
    public ProbeKind Kind { get; set; }
    public ProbeOutcome Outcome { get; set; }
    public string Detail { get; set; } = string.Empty;
    public DateTime CheckedUtc { get; set; }
}

/// <summary>
/// Capabilities saved in the profile, valid only for the service, authentication, model and endpoint they were
/// read or probed with. Saved with the administrative save; a changed key clears the probes in the ConfigTool.
/// </summary>
public sealed class ModelCapabilitiesCache
{
    public string Type { get; set; } = string.Empty;
    public string AuthType { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    /// <summary>When the service's declaration was read; null when it publishes nothing.</summary>
    public DateTime? CheckedUtc { get; set; }
    public int ContextWindow { get; set; }
    public ModelCapabilities Capabilities { get; set; } = new();
    public List<CapabilityProbeResult> Probes { get; set; } = new();

    public static ModelCapabilitiesCache For(LlmProfileConfig profile) => new()
    {
        Type = profile.Type ?? string.Empty,
        AuthType = profile.AuthType ?? string.Empty,
        Model = profile.Model?.Trim() ?? string.Empty,
        BaseUrl = profile.BaseUrl?.Trim() ?? string.Empty
    };

    public bool Matches(LlmProfileConfig profile) =>
        string.Equals(Type, profile.Type, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(AuthType, profile.AuthType, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Model, profile.Model?.Trim(), StringComparison.Ordinal) &&
        string.Equals(BaseUrl.TrimEnd('/'), profile.BaseUrl?.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    public CapabilityProbeResult? Probe(ProbeKind kind) => Probes.LastOrDefault(p => p.Kind == kind);

    /// <summary>
    /// A newer probe of the same kind replaces the older one, except an inconclusive one over a verified outcome:
    /// that keeps the verified outcome and date and only notes the later attempt.
    /// </summary>
    public void Record(CapabilityProbeResult result)
    {
        var previous = Probe(result.Kind);
        if (result.Outcome == ProbeOutcome.Inconclusive && previous is { Outcome: not ProbeOutcome.Inconclusive })
        {
            const string Marker = " | Ultima prova inconcludente: ";
            int cut = previous.Detail.IndexOf(Marker, StringComparison.Ordinal);
            string baseDetail = cut >= 0 ? previous.Detail.Substring(0, cut) : previous.Detail;
            previous.Detail = baseDetail + Marker + result.Detail + " (" + result.CheckedUtc.ToString("yyyy-MM-dd") + ")";
            return;
        }
        Probes.RemoveAll(p => p.Kind == result.Kind);
        Probes.Add(result);
    }
}

/// <summary>Where a capability row's outcome comes from.</summary>
public enum CapabilityOrigin { NotDeclared, Declared, Verified, NotVerifiable, NotAvailable }

/// <summary>One row of «Avanzate» (capabilities): outcome, provenance and date, never a guess.</summary>
public sealed class CapabilityRow
{
    public CapabilityRow(string name, CapabilityState state, CapabilityOrigin origin, string detail, DateTime? checkedUtc)
    {
        Name = name;
        State = state;
        Origin = origin;
        Detail = detail;
        CheckedUtc = checkedUtc;
    }

    public string Name { get; }
    public CapabilityState State { get; }
    public CapabilityOrigin Origin { get; }
    public string Detail { get; }
    public DateTime? CheckedUtc { get; }

    public string OutcomeText => Origin switch
    {
        CapabilityOrigin.NotAvailable => L.T("non disponibile", "not available"),
        CapabilityOrigin.NotVerifiable => L.T("non verificabile", "not verifiable"),
        CapabilityOrigin.NotDeclared => L.T("non dichiarata", "not declared"),
        _ => State == CapabilityState.Supported ? L.T("sì", "yes") : State == CapabilityState.Unsupported ? "no" : L.T("non verificabile", "not verifiable")
    };

    public string OriginText => Origin switch
    {
        CapabilityOrigin.Verified => L.T("verificata dall'app", "verified by the app"),
        CapabilityOrigin.Declared => L.T("dichiarata dal servizio", "declared by the service"),
        CapabilityOrigin.NotVerifiable => L.T("prova inconcludente", "inconclusive test"),
        CapabilityOrigin.NotAvailable => L.T("connettore", "connector"),
        _ => L.T("nessuna dichiarazione né prova", "no declaration or test")
    };
}

public static class CapabilityReport
{
    /// <summary>
    /// Rows for the probed functions (a probe wins over the declaration), then Strumenti and Visione, only declared:
    /// the app has no general tool calling or image transport to try them with.
    /// </summary>
    public static IReadOnlyList<CapabilityRow> Rows(ModelCapabilitiesCache? cache, ModelCapabilities? declared, bool webAvailable)
    {
        declared ??= cache?.Capabilities;
        DateTime? declaredUtc = cache?.CheckedUtc;
        string source = declared is { AnyKnown: true } && !string.IsNullOrEmpty(declared.Source) ? "Fonte: " + declared.Source : string.Empty;

        CapabilityRow Probed(string name, ProbeKind kind, CapabilityState declaredState, string untested)
        {
            var probe = cache?.Probe(kind);
            // An inconclusive probe does not hide what the service declares.
            if (probe is { Outcome: ProbeOutcome.Inconclusive } && declaredState != CapabilityState.Unknown)
                return new CapabilityRow(name, declaredState, CapabilityOrigin.Declared,
                    (source.Length > 0 ? source + ". " : string.Empty) + L.T("Prova inconcludente: ", "Inconclusive test: ") + probe.Detail, declaredUtc);
            if (probe != null)
            {
                return probe.Outcome == ProbeOutcome.Inconclusive
                    ? new CapabilityRow(name, CapabilityState.Unknown, CapabilityOrigin.NotVerifiable, probe.Detail, probe.CheckedUtc)
                    : new CapabilityRow(name, probe.Outcome == ProbeOutcome.Supported ? CapabilityState.Supported : CapabilityState.Unsupported,
                        CapabilityOrigin.Verified, probe.Detail, probe.CheckedUtc);
            }
            return declaredState != CapabilityState.Unknown
                ? new CapabilityRow(name, declaredState, CapabilityOrigin.Declared, source, declaredUtc)
                : new CapabilityRow(name, CapabilityState.Unknown, CapabilityOrigin.NotDeclared, untested, null);
        }

        CapabilityRow Declared(string name, CapabilityState state) =>
            state != CapabilityState.Unknown
                ? new CapabilityRow(name, state, CapabilityOrigin.Declared, source, declaredUtc)
                : new CapabilityRow(name, CapabilityState.Unknown, CapabilityOrigin.NotDeclared, L.T("Il servizio non la dichiara e l'app non la prova.", "The service does not declare it and the app does not test it."), null);

        string Untested = L.T("Da provare con «Diagnosi».", "To test with «Diagnostics».");
        var rows = new List<CapabilityRow>
        {
            Probed(L.T("Risposta testuale", "Text answer"), ProbeKind.Text, CapabilityState.Unknown, Untested),
            Probed(L.T("JSON strutturato", "Structured JSON"), ProbeKind.Json, declared?.StructuredOutput ?? CapabilityState.Unknown, Untested),
            Probed(L.T("Ragionamento", "Reasoning"), ProbeKind.Reasoning, declared?.Reasoning ?? CapabilityState.Unknown, Untested),
            webAvailable
                ? Probed(L.T("Ricerca web", "Web search"), ProbeKind.Web, declared?.WebSearch ?? CapabilityState.Unknown, L.T("Da provare con «Diagnosi».", "To test with «Diagnostics»."))
                : new CapabilityRow(L.T("Ricerca web", "Web search"), CapabilityState.Unsupported, CapabilityOrigin.NotAvailable, L.T("Il connettore non offre Ricerca web.", "The connector does not offer Web search."), null),
            Declared(L.T("Strumenti", "Tools"), declared?.Tools ?? CapabilityState.Unknown),
            Declared(L.T("Visione", "Vision"), declared?.Vision ?? CapabilityState.Unknown)
        };
        return rows;
    }
}
