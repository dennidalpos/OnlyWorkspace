using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Agents;
using OnlyWorkspace.Core.Context;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Infrastructure.Llm;

public static class LlmErrorText
{
    private static readonly Regex HttpStatusRegex = new(@"(?:HTTP\s*|success:\s*)([45]\d\d)\b", RegexOptions.IgnoreCase);

    /// <summary>User-facing Italian message with the likely cause and what to check.</summary>
    public static string Describe(Exception ex, LlmProfileConfig? profile)
    {
        var target = profile == null ? L.T("il modello", "the model") : string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.Id : profile.DisplayName;
        var root = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;

        if (root is HttpRequestException http)
        {
            if (http.InnerException is WebException { Status: WebExceptionStatus.SecureChannelFailure or WebExceptionStatus.TrustFailure })
            {
                return L.T($"Connessione sicura (TLS) con {target} non riuscita. Verifica data e ora del PC, il proxy e l'eventuale ispezione HTTPS dell'antivirus.", $"Secure connection (TLS) with {target} failed. Check the PC's date and time, the proxy and any HTTPS inspection by the antivirus.");
            }

            // net48 HttpRequestException has no StatusCode: clients write "HTTP 404" / EnsureSuccessStatusCode "success: 404".
            var status = HttpStatusRegex.Match(http.Message);
            if (http is LlmRequestException { Status: >= 300 and < 400 })
                return L.T("Il server ha richiesto un reindirizzamento HTTP, bloccato per proteggere dati e credenziali. Imposta l'indirizzo finale del servizio nella Configurazione.", "The server asked for an HTTP redirect, blocked to protect data and credentials. Set the service's final address in the Configuration.");
            // Provider/stream text may be in any language and contain request data. Keep it in the log.
            if (!status.Success && http.InnerException == null)
                return L.T($"{target} ha interrotto o rifiutato la risposta. Riprova; se il problema continua, consulta il log.", $"{target} interrupted or refused the answer. Try again; if the problem persists, check the log.");
            if (status.Success && IsContextOverflow(status.Groups[1].Value, http.Message))
            {
                return L.T($"{target}: il testo è troppo lungo per il contesto del modello. Non è stato elaborato a pezzi, per non rispondere su una parte sola: ", $"{target}: the text is too long for the model's context. It was not processed in pieces, so as not to answer on one part only: ") +
                       L.T("scegli un modello con un contesto più ampio o riduci l'ambito.", "choose a model with a larger context or narrow the scope.");
            }
            return !status.Success
                ? L.T($"Impossibile contattare {target}. Verifica la rete, l'URL dell'endpoint o che il server sia attivo.", $"Cannot reach {target}. Check the network, the endpoint URL or that the server is running.")
                : status.Groups[1].Value switch
                {
                    "401" or "403" => L.T($"{target} ha rifiutato le credenziali. Verifica la chiave di accesso nella Configurazione.", $"{target} refused the credentials. Check the access key in the Configuration."),
                    "404" => L.T($"{target}: indirizzo o modello non trovato. Verifica «Indirizzo del servizio» e «Modello» nella Configurazione.", $"{target}: address or model not found. Check «Service address» and «Model» in the Configuration."),
                    "408" => L.T($"{target} non ha risposto in tempo. Riprova tra qualche istante.", $"{target} did not answer in time. Try again in a moment."),
                    "429" => L.T($"{target} sta limitando le richieste (troppe richieste o quota esaurita). Riprova tra poco.", $"{target} is limiting requests (too many requests or quota used up). Try again shortly."),
                    var code when code.StartsWith("5") => L.T($"{target} ha un problema temporaneo (errore {code}). Riprova più tardi.", $"{target} has a temporary problem (error {code}). Try again later."),
                    var code => L.T($"{target} ha rifiutato la richiesta (errore {code}). Verifica le impostazioni del profilo nella Configurazione.", $"{target} refused the request (error {code}). Check the profile settings in the Configuration.")
                };
        }

        return root switch
        {
            // These domain exceptions contain application-authored Italian instructions.
            ContextTooLongException or DataEgressBlockedException or InvalidModelOutputException => root.Message,
            TimeoutException => L.T($"{target} non ha risposto in tempo. Riprova o aumenta i timeout del profilo.", $"{target} did not answer in time. Try again or raise the profile's timeouts."),
            TaskCanceledException => L.T($"{target} non ha risposto in tempo. Riprova tra qualche istante.", $"{target} did not answer in time. Try again in a moment."),
            JsonException => L.T($"{target} ha restituito una risposta non valida. Riprova.", $"{target} returned an invalid answer. Try again."),
            InvalidOperationException ioe when ioe.Message.Contains("Object Model") => L.T("Outlook era occupato. Riprova.", "Outlook was busy. Try again."),
            _ => L.T("Operazione non riuscita. Riprova; se il problema continua, consulta il log.", "Operation failed. Try again; if the problem persists, check the log.")
        };
    }

    // OpenAI "context_length_exceeded" / "maximum context length", Anthropic "prompt is too long", Gemini "input token count … exceeds".
    private static readonly Regex ContextOverflowRegex = new(
        @"context[ _]length|context window|prompt is too long|too many tokens|token count.{0,40}exceeds|tokens? exceeds?",
        RegexOptions.IgnoreCase);

    /// <summary>The provider refused the request because the prompt does not fit the model (the limit is its own, not ours).</summary>
    private static bool IsContextOverflow(string status, string message) =>
        status == "413" || (status == "400" && ContextOverflowRegex.IsMatch(message));

}
