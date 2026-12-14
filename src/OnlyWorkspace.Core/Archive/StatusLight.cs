using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Archive;

/// <summary>
/// Traffic light of the archive and of the model service: green verified, yellow only while work really runs,
/// red an error with its reason, grey (off, paused, waiting) when nothing runs. Never colour alone: each has its symbol.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StatusLight { Off, Ok, Working, Error, Paused, Waiting }

public static class StatusLights
{
    /// <summary>Indexer phases that mean work in progress (see ArchiveIndexer._phase).</summary>
    private static readonly string[] WorkingPhases = { "starting", "cleaning", "headers", "bodies", "cards" };

    /// <summary>Severity order for an aggregate: an error anywhere is the state, then work, then a queue that waits.</summary>
    private static readonly StatusLight[] Severity = { StatusLight.Error, StatusLight.Working, StatusLight.Waiting, StatusLight.Paused, StatusLight.Ok, StatusLight.Off };

    public static string Label(StatusLight light) => light switch
    {
        StatusLight.Ok => L.T("sincronizzato", "synced"),
        StatusLight.Working => L.T("in lavorazione", "working"),
        StatusLight.Error => L.T("errori", "errors"),
        StatusLight.Paused => L.T("in pausa", "paused"),
        StatusLight.Waiting => L.T("in attesa", "waiting"),
        _ => L.T("spento", "off")
    };

    /// <summary>The whole archive of the Outlook profile. Work still queued while the indexer waits is grey, not yellow.</summary>
    public static StatusLight Archive(bool available, bool active, bool paused, string? phase, string? error, int foldersFailed, int bodiesPending, int foldersPending)
    {
        if (!available || !active) return StatusLight.Off;
        if (!string.IsNullOrWhiteSpace(error) || phase is "error" or "limit" || foldersFailed > 0) return StatusLight.Error;
        if (paused) return StatusLight.Paused;
        if (Array.IndexOf(WorkingPhases, phase) >= 0) return StatusLight.Working;
        if (phase == "waiting" || bodiesPending > 0 || foldersPending > 0) return StatusLight.Waiting;
        return StatusLight.Ok;
    }

    /// <summary>Why the archive light is red, in words; null when it is not. The indexer's own error comes first.</summary>
    public static string? ArchiveReason(string? phase, string? error, int foldersFailed) =>
        !string.IsNullOrWhiteSpace(error) ? error
        : phase == "limit" ? L.T("limite di spazio raggiunto", "space limit reached")
        : phase == "error" ? L.T("errore dell'archivio", "archive error")
        : foldersFailed == 1 ? L.T("1 cartella non leggibile", "1 folder not readable")
        : foldersFailed > 1 ? L.T($"{foldersFailed} cartelle non leggibili", $"{foldersFailed} folders not readable")
        : null;

    /// <summary>Several archives (tray): the most severe light.</summary>
    public static StatusLight Worst(IEnumerable<StatusLight> lights)
    {
        var all = lights.ToList();
        return Severity.FirstOrDefault(all.Contains);
    }
}
