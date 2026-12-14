using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OnlyWorkspace.Core.Context;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Security;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Infrastructure.Llm;

/// <summary>
/// Production dispatch boundary, also usable with a recording client without Outlook or a network. At an exposure
/// level that asks for it, personal data is replaced with placeholders before transport and restored in the answer.
/// </summary>
public sealed class LlmRequestDispatcher : ILlmClient, IDisposable
{
    private readonly ILlmClient _client;
    private readonly LlmProfileConfig _profile;
    private readonly Action? _validatePolicy;
    private readonly ModelServiceStatus? _status;
    private readonly Action? _requestStarting;
    private readonly Func<Pseudonymizer, IEnumerable<ChatMessage>, IReadOnlyList<ChatMessage>>? _maskMessages;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PrivacyEntity>>>? _entities;
    private readonly IPseudonymizationAuditStore _audit;
    private readonly Func<MaskPreview, CancellationToken, Task<MaskPreviewDecision>>? _preview;
    private readonly INerRecognizer? _recognizer;

    /// <param name="status">Receives the start and outcome of each request to the model (the pane's IA indicator).</param>
    public LlmRequestDispatcher(ILlmClient client, LlmProfileConfig profile, Action? validatePolicy = null, ModelServiceStatus? status = null,
        Action? requestStarting = null, Func<CancellationToken, Task<IReadOnlyList<PrivacyEntity>>>? entities = null,
        IPseudonymizationAuditStore? audit = null, Func<MaskPreview, CancellationToken, Task<MaskPreviewDecision>>? preview = null,
        INerRecognizer? recognizer = null)
        : this(client, profile, validatePolicy, status, requestStarting, null, entities, audit, preview, recognizer)
    {
    }

    // A deterministic masking refusal can be exercised without relying on runtime-specific regex optimizations.
    internal LlmRequestDispatcher(ILlmClient client, LlmProfileConfig profile, Action? validatePolicy, ModelServiceStatus? status,
        Action? requestStarting, Func<Pseudonymizer, IEnumerable<ChatMessage>, IReadOnlyList<ChatMessage>>? maskMessages,
        Func<CancellationToken, Task<IReadOnlyList<PrivacyEntity>>>? entities = null, IPseudonymizationAuditStore? audit = null,
        Func<MaskPreview, CancellationToken, Task<MaskPreviewDecision>>? preview = null, INerRecognizer? recognizer = null)
    {
        _recognizer = recognizer;
        _client = client;
        _profile = profile;
        _validatePolicy = validatePolicy;
        _status = status;
        _requestStarting = requestStarting;
        _maskMessages = maskMessages; _entities = entities; _audit = audit ?? new PseudonymizationAuditStore(); _preview = preview;
    }

    private bool Pseudonymize => ExposurePolicy.Of(_profile).Pseudonymize;

    public LlmTokenUsage? LastTokenUsage => _client.LastTokenUsage;
    public LlmCompletion? LastCompletion => _client.LastCompletion;
    public Task<LlmHealthResult> CheckHealthAsync(CancellationToken cancellationToken = default) => _client.CheckHealthAsync(cancellationToken);
    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) => _client.ListModelsAsync(cancellationToken);
    public Task<ModelInfo?> GetModelInfoAsync(string model, CancellationToken cancellationToken = default) => _client.GetModelInfoAsync(model, cancellationToken);

    public async IAsyncEnumerable<string> StreamChatAsync(IEnumerable<ChatMessage> messages,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _validatePolicy?.Invoke();
        var prepared = ModelRequestContext.Prepare(_profile, CloudRequestGuard.Validate(_profile, messages, null, beforeMasking: true));
        Pseudonymizer? mask = null;
        Pseudonymizer.StreamRestorer? restorer = null;
        var request = _status?.Begin();
        // Enumerated by hand: a yield cannot sit in a try with a catch, and the outcome needs the exception.
        IAsyncEnumerator<string>? chunks = null;
        try
        {
            try
            {
                mask = await CreateMaskAsync(cancellationToken);
                var outgoing = await PrepareAsync(mask, prepared, cancellationToken);
                restorer = mask == null ? null : new Pseudonymizer.StreamRestorer(mask);
                chunks = _client.StreamChatAsync(outgoing, cancellationToken).GetAsyncEnumerator(cancellationToken);
                _requestStarting?.Invoke();
            }
            catch (Exception ex)
            {
                Record(mask, ex is OperationCanceledException ? "cancelled" : "failed");
                FailRequest(request, ex, cancellationToken);
                throw;
            }
            while (true)
            {
                try
                {
                    if (!await chunks.MoveNextAsync().ConfigureAwait(false)) break;
                }
                catch (Exception ex)
                {
                    Record(mask, ex is OperationCanceledException ? "cancelled" : "failed");
                    FailRequest(request, ex, cancellationToken);
                    throw;
                }
                cancellationToken.ThrowIfCancellationRequested();
                _validatePolicy?.Invoke();
                string shown = restorer?.Push(chunks.Current) ?? chunks.Current;
                if (shown.Length > 0) yield return shown;
            }
            Record(mask, "completed");
            request?.Succeeded();
        }
        finally
        {
            try { if (mask?.Audit.Outcome == "dispatching") Record(mask, "cancelled"); }
            finally
            {
                request?.Abandoned();
                if (chunks != null) await chunks.DisposeAsync().ConfigureAwait(false);
            }
        }
        if (restorer != null && restorer.Flush() is { Length: > 0 } rest) yield return rest;
    }

    public async Task<string> CompleteStructuredAsync(IEnumerable<ChatMessage> messages, string jsonSchema, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _validatePolicy?.Invoke();
        var prepared = ModelRequestContext.Prepare(_profile, CloudRequestGuard.Validate(_profile, messages, jsonSchema, beforeMasking: true), jsonSchema);
        Pseudonymizer? mask = null;
        var request = _status?.Begin();
        string result;
        try
        {
            mask = await CreateMaskAsync(cancellationToken);
            var outgoing = await PrepareAsync(mask, prepared, cancellationToken, jsonSchema);
            _requestStarting?.Invoke();
            result = await _client.CompleteStructuredAsync(outgoing, jsonSchema, cancellationToken).ConfigureAwait(false);
            Record(mask, "completed");
            request?.Succeeded();
        }
        catch (Exception ex)
        {
            Record(mask, ex is OperationCanceledException ? "cancelled" : "failed");
            FailRequest(request, ex, cancellationToken);
            throw;
        }
        finally { request?.Abandoned(); }
        cancellationToken.ThrowIfCancellationRequested();
        _validatePolicy?.Invoke();
        return mask?.RestoreJson(result) ?? result;
    }

    private async Task<Pseudonymizer?> CreateMaskAsync(CancellationToken ct)
    {
        if (!Pseudonymize) return null;
        try
        {
            var entities = _entities == null ? Array.Empty<PrivacyEntity>() : await _entities(ct);
            ct.ThrowIfCancellationRequested(); _validatePolicy?.Invoke();
            return new Pseudonymizer(entities, _profile.IsExternal || _profile.PseudonymizeAmounts, _profile.IsExternal || _profile.PseudonymizeDates, recognizer: _recognizer);
        }
        catch (OperationCanceledException) { throw; }
        catch (DataEgressBlockedException ex)
        {
            // The reason is already worded for the reader (e.g. the local recognizer's model is missing).
            Logging.OnlyWorkspaceLog.Logger.Warning(ex, "Masking map refused: {Reason}", ex.Message);
            WriteRecord(new PseudonymizationAudit { Outcome = "blocked" });
            throw new DataEgressBlockedException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logging.OnlyWorkspaceLog.Logger.Warning(ex, "Masking map could not be created");
            WriteRecord(new PseudonymizationAudit { Outcome = "blocked" });
            throw new DataEgressBlockedException(L.T("Dizionario o strategie di pseudonimizzazione non disponibili: nessun dato inviato.", "Pseudonymization dictionary or strategies not available: no data sent."), ex);
        }
    }

    private async Task<IReadOnlyList<ChatMessage>> PrepareAsync(Pseudonymizer? mask, IReadOnlyList<ChatMessage> prepared, CancellationToken ct, string? schema = null)
    {
        if (mask == null) return prepared;
        var input = new List<ChatMessage>(prepared);
        if (schema != null) input.Add(ChatMessage.System(schema));
        IReadOnlyList<ChatMessage> masked;
        try { masked = await Task.Run(() => _maskMessages == null ? mask.Mask(input, ct) : _maskMessages(mask, input), ct); }
        catch (DataEgressBlockedException ex)
        {
            Logging.OnlyWorkspaceLog.Logger.Warning(ex.InnerException ?? ex, "Masking refused: {Reason}", ex.Message);
            throw;
        }
        // Schema keywords, property names and required/enum contracts must stay exact. Refuse a schema
        // containing detectable personal data rather than sending it outside the masking boundary.
        if (schema != null && masked[masked.Count - 1].Content != schema)
            throw new DataEgressBlockedException(L.T("Lo schema contiene dati personali riconosciuti: la richiesta non è stata inviata.", "The schema contains recognized personal data: the request was not sent."));
        IReadOnlyList<ChatMessage> outgoing = schema == null ? masked : new List<ChatMessage>(System.Linq.Enumerable.Take(masked, prepared.Count));
        if (_profile.IsExternal)
        {
            // #249: attachment text going to an Extended profile is shown first, masks included, and waits for the user.
            // Nothing has been sent at this point; declining ends the request with zero HTTP calls. #69: the caller's
            // flag decides, not a marker in the text: masking keeps one output message per input, in order.
            var attachmentMessages = Pseudonymizer.AttachmentMessages(prepared);
            if (_profile.Exposure == ExposureLevel.Extended && !CloudRequestGuard.HasProof(prepared) && attachmentMessages.Count > 0)
            {
                // No preview hook, no request: marked attachment text never leaves unseen.
                if (_preview == null)
                    throw new DataEgressBlockedException(L.T("Anteprima del mascheramento non disponibile: la richiesta con il testo degli allegati non è stata inviata.", "Masking preview not available: the request with the attachment text was not sent."));
                var decision = await _preview(mask.BuildPreview(outgoing, attachmentMessages), ct) ?? MaskPreviewDecision.Cancel();
                ct.ThrowIfCancellationRequested();
                if (!decision.Confirmed) throw new MaskPreviewCancelledException();
                outgoing = mask.ApplyManualEdits(outgoing, decision.Unmask, decision.AddValues);
            }
            if (CloudRequestGuard.HasProof(prepared))
            {
                // Typed facts: exactly the approved immutable text keeps its proof; masking must not change it.
                if (!System.Linq.Enumerable.SequenceEqual(outgoing.Select(m => m.Content), prepared.Select(m => m.Content)))
                    throw new DataEgressBlockedException(CloudFactsRequest.BlockedMessage);
                outgoing = prepared;
                foreach (var count in CloudRequestGuard.Counts(prepared)) mask.Audit.Counts[count.Key] = count.Value;
                mask.Audit.Revisions["cloud-contract"] = "1";
            }
            else
            {
                // Free text (Standard, Extended): only the masked text leaves, sealed so every client can tell it was masked.
                outgoing = CloudRequestGuard.SealMasked(_profile, outgoing, schema, mask);
                mask.Audit.Revisions["cloud-contract"] = "2";
            }
        }
        ModelRequestContext.Prepare(_profile, outgoing, schema);
        ct.ThrowIfCancellationRequested(); _validatePolicy?.Invoke();
        // A failed write prevents transport. "dispatching" is an attempt, not proof of server receipt.
        await Task.Run(() => Record(mask, "dispatching"), ct);
        ct.ThrowIfCancellationRequested(); _validatePolicy?.Invoke();
        return outgoing;
    }

    private static void FailRequest(ModelServiceStatus.Request? request, Exception ex, CancellationToken token)
    {
        // Declining the preview is the user's choice, not a model failure.
        if (ex is MaskPreviewCancelledException) request?.Abandoned(); else request?.Failed(ex, token);
    }

    private void Record(Pseudonymizer? mask, string outcome)
    {
        if (mask == null) return;
        mask.Audit.Outcome = outcome;
        WriteRecord(mask.Audit);
    }

    private void WriteRecord(PseudonymizationAudit record)
    {
        try { _audit.Write(record); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { throw new DataEgressBlockedException(L.T("Registro della pseudonimizzazione non disponibile. Nessun nuovo invio consentito; un invio già avviato potrebbe essere stato ricevuto.", "Pseudonymization log not available. No new request allowed; a request already started may have been received.")); }
    }

    public void Dispose() => (_client as IDisposable)?.Dispose();
}
