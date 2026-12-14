using System;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

/// <summary>
/// What the user reads when an operation fails: an Italian sentence with what to do next. Exceptions thrown by the product
/// already carry such a sentence; system ones (English on .NET 10, technical on both runtimes) go to the log, not on screen.
/// </summary>
internal static class ErrorText
{
    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: the UAC prompt was refused

    public static string For(Exception ex) => ex switch
    {
        AggregateException { InnerExceptions.Count: 1 } a => For(a.InnerException!),
        Win32Exception { NativeErrorCode: ErrorCancelled } => L.T("Autorizzazione di amministratore annullata: nessuna modifica è stata applicata.", "Administrator authorization cancelled: no change was applied."),
        Win32Exception => L.T("Windows non ha eseguito l'operazione. Il dettaglio tecnico è nel log.", "Windows did not run the operation. The technical detail is in the log."),
        // Direct throws from this layer are authored instructions, including the retained vault's
        // recovery path. Framework I/O exceptions thrown inside it still follow the mappings below.
        _ when ex.TargetSite?.DeclaringType == typeof(OnlyWorkspace.Infrastructure.Configuration.ConfigurationBackupService) => ex.Message,
        UnauthorizedAccessException => L.T("Accesso negato al file o alla cartella: serve un amministratore di Windows oppure il file è protetto.", "Access denied to the file or folder: a Windows administrator is needed or the file is protected."),
        PathTooLongException or DirectoryNotFoundException or FileNotFoundException => L.T("File o cartella non trovati: controlla il percorso e riprova.", "File or folder not found: check the path and try again."),
        IOException => L.T("File in uso o non accessibile: chiudi i programmi che lo usano (Outlook, la tray) e riprova.", "File in use or not accessible: close the programs that use it (Outlook, the tray) and try again."),
        TimeoutException or TaskCanceledException => L.T("Tempo scaduto: il servizio o il motore dell'archivio non ha risposto in tempo. Riprova tra poco.", "Timed out: the service or the archive engine did not answer in time. Try again shortly."),
        HttpRequestException or SocketException => L.T("Servizio non raggiungibile: controlla connessione, indirizzo e proxy, poi riprova.", "Service not reachable: check the connection, address and proxy, then try again."),
        CryptographicException => L.T("Dati cifrati non leggibili su questo PC o per questo utente di Windows.", "Encrypted data not readable on this PC or for this Windows user."),
        JsonException => L.T("Contenuto non valido: il file o la risposta non hanno il formato atteso.", "Invalid content: the file or the answer does not have the expected format."),
        _ when IsProductMessage(ex) => ex.Message,
        _ => L.T("Errore imprevisto. Il dettaglio tecnico è nel log (Manutenzione e backup, o la cartella dei log).", "Unexpected error. The technical detail is in the log (Maintenance and backup, or the logs folder).")
    };

    /// <summary>
    /// Thrown by the product's own code (its type or the method that threw it): those messages are written in Italian for the user.
    /// The same exception types thrown by the framework carry its text, so they are not shown verbatim.
    /// </summary>
    private static bool IsProductMessage(Exception ex) =>
        ex.Message.Length > 0 && (FromProduct(ex.GetType().Assembly.GetName().Name) || FromProduct(ex.TargetSite?.Module.Assembly.GetName().Name));

    private static bool FromProduct(string? assembly) => assembly?.StartsWith("OnlyWorkspace", StringComparison.Ordinal) == true;
}
