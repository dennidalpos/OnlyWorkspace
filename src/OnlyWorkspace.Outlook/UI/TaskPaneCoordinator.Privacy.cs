using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Outlook.Services;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

public partial class TaskPaneCoordinator
{
    // Isolated pane hosts supply plain snapshots and an isolated ledger, without constructing an Outlook application.
    private readonly Func<CancellationToken, Task<IReadOnlyList<PrivacyEntity>>>? _privacyEntitySource = null;
    private readonly IPseudonymizationAuditStore? _privacyAudit = null;

    // Names the pane itself puts in requests (#52): people of the emails it read and the attachment file names it writes.
    // Kept for the pane's life, so a cached chat text is still covered; only ever adds masks.
    private readonly object _requestNamesLock = new();
    private readonly HashSet<string> _knownPeople = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _attachmentNames = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxRequestNames = 2000;

    private void RememberPeople(SelectedEmailInfo email)
    {
        lock (_requestNamesLock)
            foreach (var item in new[] { email }.Concat(email.ThreadMessages ?? Array.Empty<SelectedEmailInfo>()))
                foreach (var name in new[] { item.SenderName }.Concat(item.RecipientNames ?? Array.Empty<string>()))
                {
                    string value = (name ?? string.Empty).Trim().Trim('"', '\'');
                    if (value.Length >= 3 && value.Length <= 200 && _knownPeople.Count < MaxRequestNames) _knownPeople.Add(value);
                }
    }

    /// <summary>The header the model reads before an attachment's text; the name is masked as [ALLEGATO_n] before every rule.</summary>
    private string AttachmentHeader(string name)
    {
        RememberAttachmentName(name);
        return "\n\n" + Pseudonymizer.AttachmentMarker + name + "]\n";
    }

    private void RememberAttachmentName(string? name)
    {
        string value = (name ?? string.Empty).Trim();
        lock (_requestNamesLock)
            if (value.Length > 0 && value.Length <= 260 && _attachmentNames.Count < MaxRequestNames) _attachmentNames.Add(value);
    }

    private List<PrivacyEntity> WithRequestNames(IReadOnlyList<PrivacyEntity> entities)
    {
        var result = new List<PrivacyEntity>(entities);
        lock (_requestNamesLock) result.AddRange(RequestNames.Entities(_knownPeople.ToList(), _attachmentNames.ToList()));
        return result;
    }

    private Task<IReadOnlyList<PrivacyEntity>> ReadPrivacyEntitiesOnUiAsync(SynchronizationContext ui, CancellationToken ct) => WithRequestNamesAsync(ReadSourceEntitiesOnUiAsync(ui, ct));

    private async Task<IReadOnlyList<PrivacyEntity>> WithRequestNamesAsync(Task<IReadOnlyList<PrivacyEntity>> source) => WithRequestNames(await source.ConfigureAwait(false));

    private Task<IReadOnlyList<PrivacyEntity>> ReadSourceEntitiesOnUiAsync(SynchronizationContext ui, CancellationToken ct)
    {
        if (ReferenceEquals(SynchronizationContext.Current, ui)) return (_privacyEntitySource ?? ReadPrivacyEntitiesAsync)(ct);
        var completion = new TaskCompletionSource<IReadOnlyList<PrivacyEntity>>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(async _ =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                completion.TrySetResult(await (_privacyEntitySource ?? ReadPrivacyEntitiesAsync)(ct));
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }, null);
        return completion.Task;
    }
    private async Task<IReadOnlyList<PrivacyEntity>> ReadPrivacyEntitiesAsync(CancellationToken ct)
    {
        UiSync.Ensure();
        var result = new List<PrivacyEntity>(await _dataService.ReadPrivacyEntitiesAsync(ct));
        var indexer = CurrentArchive;
        if (_config?.Archive?.Enabled == true)
        {
            if (indexer == null) throw new DataEgressBlockedException(ArchiveIndexer.DictionaryNotReadyMessage);
            var stores = await indexer.GetAllowedSearchStoresAsync();
            var db = await indexer.OpenForSearchAsync();
            if (db == null) throw new DataEgressBlockedException(ArchiveIndexer.DictionaryNotReadyMessage);
            long cursor = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var page = await db.GetPrivacyEntitiesAsync(cursor, stores, ct: ct);
                if (page.Count == 0) break;
                if (page.Any(e => e.Id <= cursor)) throw new DataEgressBlockedException(L.T("Dizionario locale incompleto: nessun dato inviato.", "Local dictionary incomplete: no data sent."));
                result.AddRange(page); cursor = page.Max(e => e.Id);
            }
        }
        return result;
    }
}
