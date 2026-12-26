using ScreenTrail.Core.Outbox;

namespace ScreenTrail.Tests.Outbox;

/// <summary>
/// The queue in a list, for the rules tests.
///
/// <see cref="OutboxStoreTests"/> runs the same rules against the real encrypted store, which is where
/// durability and retention are actually decided. This one exists so the state machine can be tested
/// without a database file per test.
/// </summary>
internal sealed class FakeOutboxStore : IOutboxStore
{
    public List<OutboxItem> Items { get; } = [];

    /// <summary>When set, the next look for due work throws this instead, once, as a full disk makes it fail.</summary>
    public Exception? NextTakeFails { get; set; }

    public Task<bool> EnqueueAsync(OutboxItem item, CancellationToken ct = default)
    {
        if (Items.Exists(existing => existing.IdempotencyKey == item.IdempotencyKey
            && existing.State is OutboxState.Pending or OutboxState.Uncertain or OutboxState.Done))
        {
            return Task.FromResult(false);
        }

        Items.Add(item);
        return Task.FromResult(true);
    }

    public Task<OutboxItem?> TakeDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        if (NextTakeFails is { } failure)
        {
            NextTakeFails = null;
            throw failure;
        }

        return Task.FromResult(Items
            .Where(item => item.State == OutboxState.Pending && item.DueAt <= now && item.Payload != DraftReview.Waiting)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .FirstOrDefault());
    }

    public Task<OutboxItem?> TakeUncertainAsync(CancellationToken ct = default) =>
        Task.FromResult(Items
            .Where(item => item.State == OutboxState.Uncertain)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .FirstOrDefault());

    public Task<bool> UpdateAsync(OutboxItem item, CancellationToken ct = default)
    {
        var at = Items.FindIndex(existing => existing.Id == item.Id);
        if (at >= 0)
        {
            Items[at] = item;
        }

        return Task.FromResult(at >= 0);
    }

    public Task<int> ApplyReviewAsync(bool required, DateTimeOffset due, DateTimeOffset now, CancellationToken ct = default)
    {
        var changed = 0;
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            if (item is not { Kind: OutboxKind.Draft, State: OutboxState.Pending } || item.Payload == DraftReview.Done || (item.Payload == DraftReview.Waiting) == required)
            {
                continue;
            }

            Items[i] = required
                ? item with { Payload = DraftReview.Waiting, LastError = null }
                : item with { Payload = DraftReview.None, LastError = null, DueAt = due, CreatedAt = now };
            changed++;
        }

        return Task.FromResult(changed);
    }

    public Task<IReadOnlyList<OutboxItem>> FailWaitingForReviewAsync(string reason, CancellationToken ct = default)
    {
        var failed = new List<OutboxItem>();
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i] is { Kind: OutboxKind.Draft, State: OutboxState.Pending, Payload: DraftReview.Waiting } item)
            {
                failed.Add(Items[i] = item with { State = OutboxState.Failed, LastError = reason });
            }
        }

        return Task.FromResult<IReadOnlyList<OutboxItem>>(failed);
    }

    public Task<bool> WasReviewedAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult(Items.Exists(i => i.SessionId == sessionId && i.Kind == OutboxKind.Draft && i.Payload == DraftReview.Done));

    public Task<OutboxWaiting> CountWaitingAsync(CancellationToken ct = default) => Task.FromResult(new OutboxWaiting(
        Items.Count(i => i.State == OutboxState.Pending && i.Kind == OutboxKind.Draft),
        Items.Count(i => i.State == OutboxState.Pending && i.Kind != OutboxKind.Draft),
        Items.Count(i => i.State == OutboxState.Uncertain)));
}
