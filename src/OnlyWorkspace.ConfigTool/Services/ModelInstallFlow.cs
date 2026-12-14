using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OnlyWorkspace.ConfigTool.Forms;
using OnlyWorkspace.Infrastructure.Privacy;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Services;

/// <summary>
/// Button «Scarica e installa il modello» (#319): after the user's confirmation, downloads the model as the user from the source fixed in
/// the product into a staging folder, then asks Windows (UAC) to run <c>install-model</c> to put the verified folder next to the recognizer.
/// Only the model files travel: no mail text, no profile, no key.
/// </summary>
internal static class ModelInstallFlow
{
    public static bool Available => PiiModelSource.Default != null && PiiRecognizerClient.InstalledModelDirectory() != null;

    public static string UnavailableReason =>
        PiiModelSource.Default == null ? L.T("Il download del modello non è ancora disponibile: la licenza dei dati del modello deve essere decisa.", "The model download is not available yet: the license of the model's data must be decided.")
        : L.T("Il riconoscitore locale non è installato su questo PC: reinstalla il setup.", "The local recognizer is not installed on this PC: reinstall the setup.");

    /// <summary>Checks the installed model (hashes ~1.2 GB, so off the UI thread). Null when the recognizer is not installed.</summary>
    public static Task<PiiModelStatus?> CheckAsync() => Task.Run(() =>
    {
        string? target = PiiRecognizerClient.InstalledModelDirectory();
        return target == null ? null : PiiModelStatus.Check(target, PiiModelSource.Default);
    });

    public static string Describe(PiiModelStatus s) => s.State switch
    {
        PiiModelState.Ready => L.T($"Modello installato e verificato ({s.Detail}): nessun download necessario.", $"Model installed and verified ({s.Detail}): no download needed."),
        PiiModelState.Missing => L.T("Modello non installato.", "Model not installed."),
        PiiModelState.Corrupt => L.T($"Modello danneggiato ({s.Detail}): reinstallalo.", $"Model damaged ({s.Detail}): reinstall it."),
        _ => L.T($"Modello diverso da quello del prodotto ({s.Detail}): puoi sostituirlo.", $"Model different from the product's ({s.Detail}): you can replace it.")
    };

    public static string ButtonText(PiiModelStatus? s) => s?.State switch
    {
        PiiModelState.Ready => L.T("Modello installato", "Model installed"),
        PiiModelState.Corrupt => L.T("Reinstalla il modello…", "Reinstall the model…"),
        PiiModelState.Different => L.T("Sostituisci il modello…", "Replace the model…"),
        _ => L.T("Scarica e installa il modello…", "Download and install the model…")
    };

    public static async Task RunAsync(IWin32Window owner, Action<string> status, CancellationToken ct = default)
    {
        var source = PiiModelSource.Default;
        string? target = PiiRecognizerClient.InstalledModelDirectory();
        if (source == null || target == null) { status(UnavailableReason); return; }
        source.Validate();
        status(L.T("Controllo del modello installato…", "Checking the installed model…"));
        var current = await CheckAsync();
        if (current is { State: PiiModelState.Ready }) { status(Describe(current)); return; }
        if (current != null) status(Describe(current));
        string size = (source.TotalSize / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);
        if (CopyableMessageBox.Show(owner, L.T($"Scaricare il modello «{source.DisplayName}» da {source.Host}/{source.Repository} (circa {size} GB)?\n\n", $"Download the model «{source.DisplayName}» from {source.Host}/{source.Repository} (about {size} GB)?\n\n") +
                L.T("Il download contiene solo i file del modello: nessuna email, nessun profilo e nessuna chiave lascia il PC. ", "The download contains only the model files: no email, no profile and no key leaves the PC. ") +
                L.T("I file sono controllati con le impronte fissate nel prodotto prima di installarli; l'installazione chiede l'autorizzazione di amministratore.\n\n", "The files are checked against the fingerprints fixed in the product before installing them; installation asks for administrator authorization.\n\n") +
                source.LicenseNote, L.T("Scarica il modello", "Download the model"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, L.T("Scarica e installa", "Download and install"), L.T("Annulla", "Cancel")) != DialogResult.Yes) return;

        string staging = ElevatedConfigWriter.CreateStagingDirectory();
        try
        {
            var progress = new Progress<PiiModelInstaller.Progress>(p => status(L.T($"Download del modello: {p.File}, {100 * p.Done / Math.Max(1, p.Total)}%…", $"Downloading the model: {p.File}, {100 * p.Done / Math.Max(1, p.Total)}%…")));
            status(L.T("Download del modello in corso…", "Downloading the model…"));
            await PiiModelInstaller.DownloadAsync(source, staging, null, progress, ct);
            status(L.T("Installazione del modello: attendo l'autorizzazione di amministratore…", "Installing the model: waiting for administrator authorization…"));
            var result = await ElevatedConfigWriter.RunElevatedAsync("install-model " + ElevatedConfigWriter.Quote(staging), staging);
            status(result.Success ? L.T("Modello installato e verificato. Il riconoscimento locale lo usa al prossimo avvio del riquadro.", "Model installed and verified. Local recognition uses it at the next start of the pane.")
                : result.Cancelled ? result.Message : L.T("Installazione del modello non riuscita: ", "Installing the model failed: ") + result.Message);
        }
        catch (OperationCanceledException) { status(L.T("Download annullato.", "Download cancelled.")); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
        {
            status(L.T("Download del modello non riuscito: ", "Downloading the model failed: ") + ErrorText.For(ex));
        }
        finally { ElevatedConfigWriter.DeleteStagingDirectory(staging); }
    }
}
