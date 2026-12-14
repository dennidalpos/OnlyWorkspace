using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Prompts;
using OnlyWorkspace.Infrastructure.Llm;
using OnlyWorkspace.Infrastructure.Logging;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

/// <summary>
/// Writing actions on the email being written (Danny, 20/10/2026): Scrivi, Migliora, Traduci, Oggetto. One model call
/// on the draft alone: no mail search, no web search. The text goes back into Outlook only on the user's click.
/// </summary>
public partial class TaskPaneCoordinator
{
    private void StartComposeAction(string type, JsonElement message)
    {
        switch (type)
        {
            case "compose_improve": _ = ExecuteImproveAsync(GetString(message, "style") ?? "correct"); break;
            case "compose_translate": _ = ExecuteTranslateAsync(GetString(message, "language") ?? "en"); break;
            case "compose_subject": _ = ExecuteSubjectAsync(); break;
            case "compose_apply": ApplyWrittenText(message); break;
        }
    }

    /// <summary>Ribbon «Scrivi con IA»: the pane's composer asks what to write.</summary>
    public void ShowWriteInput() => ShowCustomInstructionInput("chat");

    public Task ExecuteImproveAsync(string style)
    {
        var label = style switch
        {
            "formal" => L.T("Più formale", "More formal"),
            "friendly" => L.T("Più cordiale", "Friendlier"),
            "shorter" => L.T("Più breve", "Shorter"),
            "clearer" => L.T("Più chiaro", "Clearer"),
            _ => L.T("Correggi", "Correct")
        };
        var op = new Dictionary<string, string?> { ["type"] = "compose_improve", ["style"] = style };
        return ExecuteComposeAsync(op, L.T("Migliora · ", "Improve · ") + label, text => PromptCatalog.CreateImprovePrompt(text, style));
    }

    public Task ExecuteTranslateAsync(string language)
    {
        var name = PromptCatalog.TranslateLanguages.TryGetValue(language, out var known) ? known : language;
        var op = new Dictionary<string, string?> { ["type"] = "compose_translate", ["language"] = language };
        return ExecuteComposeAsync(op, L.T("Traduci · ", "Translate · ") + name, text => PromptCatalog.CreateTranslatePrompt(text, language));
    }

    public Task ExecuteSubjectAsync()
    {
        var op = new Dictionary<string, string?> { ["type"] = "compose_subject" };
        return ExecuteComposeAsync(op, L.T("Oggetto", "Subject"), PromptCatalog.CreateSubjectPrompt, subject: true);
    }

    /// <summary>
    /// The selected text, else what the user wrote above the quoted thread, goes to the model once; the result
    /// offers Sostituisci selezione, Inserisci or Usa come oggetto.
    /// </summary>
    private async Task ExecuteComposeAsync(Dictionary<string, string?> op, string opName, Func<string, IEnumerable<ChatMessage>> promptFactory, bool subject = false)
    {
        var cts = BeginOperation();
        var ct = cts.Token;
        int turn = _turn;
        ILlmClient? client = null;
        LlmProfileConfig? activeProfile = null;
        var sw = Stopwatch.StartNew();
        PostStream(turn, new { type = "stream_start", kind = "action", action = opName, prompt = (string?)null });

        try
        {
            var draft = _dataService.GetComposeDraft(_contextWindow);
            if (draft == null)
            {
                PostStream(turn, new { type = "stream_error", message = L.T("Apri o inizia un'email da scrivere, poi riprova.", "Open or start an email to write, then try again."), retryable = true, op });
                return;
            }
            PostDraftContext(turn, draft);
            bool fromSelection = !subject && draft.Selection.Length > 0;
            var text = fromSelection ? draft.Selection : draft.OwnText;
            if (string.IsNullOrWhiteSpace(text))
            {
                PostStream(turn, new { type = "stream_error", message = L.T("Scrivi o seleziona del testo nell'email, poi riprova.", "Write or select some text in the email, then try again."), retryable = true, op });
                return;
            }
            if (fromSelection) op["selection"] = draft.Selection;

            activeProfile = GetActiveProfile();
            if (activeProfile == null)
            {
                PostNotConfigured();
                return;
            }
            var messages = promptFactory(_contextBuilder.EnsureFits(text, ProviderCatalog.PromptBudget(activeProfile)));
            client = CreateLlmClient(activeProfile, wholeEmails: false);
            OnlyWorkspaceLog.Logger.Information("Starting {Op} with model {Model} on {BaseUrl}", op["type"], activeProfile.Model, activeProfile.BaseUrl);
            PostPhase(turn, L.T("Scrittura del testo…", "Writing the text…"));

            var response = new StringBuilder();
            var timings = new PhaseTimings();
            var generation = Stopwatch.StartNew();
            await foreach (var chunk in client.StreamChatAsync(messages, ct))
            {
                response.Append(chunk);
                PostStream(turn, new { type = "stream_chunk", chunk });
            }
            timings.AddGeneration(generation.ElapsedMilliseconds);

            sw.Stop();
            await RecordActionInHistoryAsync(activeProfile, opName + ": " + DraftLabel(draft), response.ToString(), ct, DraftRefOf(draft), opName);
            PostStream(turn, new
            {
                type = "stream_end",
                latencyMs = sw.ElapsedMilliseconds,
                truncated = client.LastCompletion?.IsTruncated == true,
                filtered = client.LastCompletion?.IsFiltered == true,
                op,
                writing = subject ? new { insert = false, replace = false, newMail = false, subject = true } : WritingTargets(true, draft)
            });
            timings.LogCompleted(OnlyWorkspaceLog.Logger, op["type"], sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException ex) when (PaneCancellation.IsStop(ex, ct))
        {
            PostStream(turn, PaneCancellation.Terminal(ex, op["type"] ?? "Compose"));
        }
        catch (Exception ex)
        {
            LogFailure(ex, op["type"]);
            PostStream(turn, new { type = "stream_error", message = LlmErrorText.Describe(ex, activeProfile), retryable = Retryable(ex), op });
        }
        finally
        {
            DisposeClient(client);
            EndOperation(cts);
        }
    }

    /// <summary>Where the written text can go: the pane shows one button for each.</summary>
    private static object? WritingTargets(bool writing, ComposeDraft? draft) => !writing ? null : new
    {
        insert = draft != null,
        replace = draft != null && draft.Selection.Length > 0,
        newMail = draft == null,
        subject = false
    };

    /// <summary>Inserisci, Sostituisci selezione, Usa come oggetto, Nuova email: only on the user's click.</summary>
    private void ApplyWrittenText(JsonElement message)
    {
        var text = GetString(message, "text");
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            switch (GetString(message, "mode"))
            {
                case "replace":
                    if (_dataService.ReplaceDraftSelection(GetString(message, "selection") ?? string.Empty, text!, _contextWindow))
                        Toast(L.T("Testo sostituito nell'email. Rivedilo prima di inviare.", "Text replaced in the email. Review it before sending."), "success");
                    else
                        Toast(L.T("Il testo selezionato è cambiato: seleziona di nuovo il testo o usa Inserisci al cursore.", "The selected text changed: select the text again or use Insert at the cursor."), "error");
                    break;
                case "subject":
                    var subject = text!.Trim().Split('\n')[0].Trim().Trim('"', '«', '»');
                    bool set = _dataService.SetDraftSubject(subject, _contextWindow);
                    Toast(set ? L.T("Oggetto impostato.", "Subject set.") : L.T("Nessuna email in scrittura in questa finestra.", "No email being written in this window."), set ? "success" : "error");
                    break;
                case "new_mail":
                    var (newSubject, body) = ComposeDraft.SplitSubject(text!);
                    _dataService.OpenNewMail(newSubject, body);
                    Toast(L.T("Nuova email aperta in Outlook. Aggiungi i destinatari e rivedila prima di inviare.", "New email opened in Outlook. Add the recipients and review it before sending."), "success");
                    break;
                default:
                    var (insertSubject, insertBody) = ComposeDraft.SplitSubject(text!);
                    var target = _dataService.GetComposeDraft(_contextWindow);
                    bool inserted = _dataService.InsertIntoDraft(target?.WithoutDraftSignature(insertBody) ?? insertBody, _contextWindow);
                    // The model proposes a subject only for an email without one: it goes where it belongs.
                    if (inserted && insertSubject.Length > 0 && string.IsNullOrWhiteSpace(target?.Subject))
                        _dataService.SetDraftSubject(insertSubject, _contextWindow);
                    Toast(inserted ? L.T("Testo inserito al cursore. Rivedilo prima di inviare.", "Text inserted at the cursor. Review it before sending.") : L.T("Nessuna email in scrittura in questa finestra.", "No email being written in this window."), inserted ? "success" : "error");
                    break;
            }
        }
        catch (Exception ex)
        {
            OnlyWorkspaceLog.Logger.Error(ex, "Failed to apply written text");
            Toast(L.T("Inserimento non riuscito. Verifica che l'email sia ancora aperta in scrittura e riprova.", "Inserting failed. Check that the email is still open for writing and try again."), "error");
        }
    }

    private static string DraftLabel(ComposeDraft draft) =>
        string.IsNullOrWhiteSpace(draft.Subject) ? L.T("nuova email", "new email") : draft.Subject;

    /// <summary>The draft as a history reference: no EntryId until Outlook saves it, so it cannot be reopened.</summary>
    private static HistoryContextReference DraftRefOf(ComposeDraft draft) => new()
    {
        Subject = DraftLabel(draft),
        ItemType = "draft",
        Date = DateTime.Now
    };

    private void PostDraftContext(int turn, ComposeDraft draft)
    {
        PostStream(turn, new
        {
            type = "stream_context",
            entryId = "draft:" + draft.Subject,
            subject = L.T("In scrittura: ", "Writing: ") + DraftLabel(draft),
            meta = draft.Kind switch { "reply" => L.T("Risposta", "Reply"), "forward" => L.T("Inoltro", "Forward"), _ => L.T("Nuova email", "New email") } +
                   (string.IsNullOrWhiteSpace(draft.To) ? string.Empty : " • A: " + draft.To),
            threadPosition = 1
        });
    }
}
