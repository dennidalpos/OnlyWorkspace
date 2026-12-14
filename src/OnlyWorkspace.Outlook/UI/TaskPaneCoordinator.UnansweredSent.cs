using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using OnlyWorkspace.Core.Agents;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Infrastructure.Logging;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

public partial class TaskPaneCoordinator
{
    private int FollowUpMinDays => Math.Max(1, Math.Min(30, _config?.Limits?.FollowUpDays ?? 5));

    private Task ExecuteFollowUpScanAsync(AnalysisRequest request, Dictionary<string, string?> op) =>
        new UnansweredSentPresenter(this).ExecuteAsync(request, op);

    private sealed class UnansweredSentPresenter
    {
        private const int FollowUpMaxLookbackDays = 365;
        private readonly TaskPaneCoordinator _owner;

        public UnansweredSentPresenter(TaskPaneCoordinator owner) => _owner = owner;

        /// <summary>
        /// Local scan of Sent Items (no LLM) of the accounts chosen in the form, with its recipient, subject and
        /// period filters: each unanswered email gets a "Bozza sollecito" button.
        /// </summary>
        public async Task ExecuteAsync(AnalysisRequest request, Dictionary<string, string?> op)
        {
            var cts = _owner.BeginOperation();
            var ct = cts.Token;
            int turn = _owner._turn;
            var sw = Stopwatch.StartNew();
            _owner.PostStream(turn, new { type = "stream_start", kind = "action", action = L.T("Ricerca · ", "Search · ") + request.Goal.Label, prompt = (string?)null });

            try
            {
                int days = _owner.FollowUpMinDays;
                int lookback = Math.Max(days + 1, request.Days > 0 ? Math.Min(request.Days, FollowUpMaxLookbackDays) : FollowUpMaxLookbackDays);
                var filter = new EmailSearchQuery
                {
                    Recipient = request.Person.Length > 0 ? request.Person : null,
                    Subject = request.Subject.Length > 0 ? request.Subject : null
                };
                // Sent Items only, whatever the form says about folders.
                string scope = new AnalysisRequest { Stores = request.Stores }.AccountsLabel(L.T("Posta inviata", "Sent Items"))
                    + new AnalysisRequest { Person = request.Person, PersonRole = "recipient", Subject = request.Subject }.FiltersLabel() + L.T($", ultimi {lookback} giorni", $", last {lookback} days");
                _owner.PostPhase(turn, L.T("Analisi della posta inviata…", "Analyzing the sent mail…"));
                await Task.Yield(); // let the pane show the phase before the synchronous OOM scan

                var candidates = new List<FollowUpCandidate>();
                using (var scan = _owner._dataService.BeginUnansweredSentScan(days, lookback, request.Stores.Select(s => s.Key).ToList(), filter))
                {
                    while (!scan.Complete)
                    {
                        ct.ThrowIfCancellationRequested();
                        candidates.AddRange(scan.ReadNext(20));
                        _owner.PostPhase(turn, L.T($"Posta inviata: {scan.Scanned} messaggi esaminati, {candidates.Count} senza risposta…", $"Sent Items: {scan.Scanned} messages examined, {candidates.Count} without a reply…"));
                        await Task.Delay(1, ct);
                    }
                    if (scan.FoldersFailed > 0)
                        _owner.PostStream(turn, new { type = "stream_chunk", chunk = L.T($"{scan.FoldersFailed} cartelle Posta inviata non accessibili: la copertura è parziale.\n\n", $"{scan.FoldersFailed} Sent Items folders not accessible: coverage is partial.\n\n") });
                }
                candidates = candidates.OrderByDescending(c => c.SentOn).ToList();
                var now = DateTime.Now;
                var text = candidates.Count == 0
                    ? L.T($"Nessuna email inviata è senza risposta da almeno {days} giorni ({scope}).", $"No sent email has gone unanswered for at least {days} days ({scope}).")
                    : L.T($"{(candidates.Count == 1 ? "1 email inviata" : candidates.Count + " email inviate")} senza risposta da almeno {days} giorni ({scope}). Scegli per quali preparare un sollecito:", $"{(candidates.Count == 1 ? "1 sent email" : candidates.Count + " sent emails")} without a reply for at least {days} days ({scope}). Choose which ones to prepare a reminder for:");
                _owner.PostStream(turn, new { type = "stream_chunk", chunk = text });

                var items = candidates.Select(c => new
                {
                    kind = "followup",
                    title = string.IsNullOrWhiteSpace(c.Subject) ? "(senza oggetto)" : c.Subject,
                    when = c.WhenLabel(now),
                    buttonLabel = L.T("Bozza sollecito", "Reminder draft"),
                    buttonTip = L.T("Genera un sollecito indirizzato ai destinatari originali", "Generates a reminder addressed to the original recipients"),
                    message = new { type = "followup_draft", entryId = c.EntryId, storeId = c.StoreId, to = c.Recipients }
                }).ToList();
                var export = ListExport(new[] { L.T("Oggetto", "Subject"), L.T("Destinatari", "Recipients"), L.T("Inviata", "Sent"), L.T("Giorni senza risposta", "Days without a reply") },
                    candidates.Select(c => new[] { c.Subject, c.Recipients, c.SentOn.ToString("dd/MM/yyyy"), c.DaysWaiting(now).ToString() }));

                sw.Stop();
                _owner.PostStream(turn, new { type = "stream_end", latencyMs = sw.ElapsedMilliseconds, truncated = false, op, items, export });
            }
            catch (OperationCanceledException ex) when (PaneCancellation.IsStop(ex, ct))
            {
                _owner.PostStream(turn, PaneCancellation.Terminal(ex, "Follow-up scan"));
            }
            catch (Exception ex)
            {
                OnlyWorkspaceLog.Logger.Error(ex, "Follow-up scan failed");
                _owner.PostStream(turn, new { type = "stream_error", message = L.T("Analisi della posta inviata non riuscita. Riprova; se il problema continua, consulta il log.", "Analysis of the sent mail failed. Try again; if the problem persists, check the log."), retryable = true, op });
            }
            finally
            {
                _owner.EndOperation(cts);
            }
        }
    }
}
