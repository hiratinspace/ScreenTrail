namespace ScreenTrail.Core.Outbox;

/// <summary>What a queued piece of work is for. The wording a technician sees differs per kind.</summary>
public enum OutboxKind
{
    /// <summary>Ask the backend to draft a note from a session's bundle (ST-063).</summary>
    Draft,

    /// <summary>Add the note to a PSA ticket (ST-093).</summary>
    PublishNote,

    /// <summary>Add the time entry (ST-094).</summary>
    PublishTimeEntry,

    /// <summary>Publish the knowledge-base article (ST-096).</summary>
    PublishArticle,

    /// <summary>One session's counts and times for the pilot's numbers (ST-098). Never content.</summary>
    Metric,
}

/// <summary>Where a piece of work has got to.</summary>
public enum OutboxState
{
    /// <summary>Waiting. Either the network is down or its backoff has not elapsed.</summary>
    Pending,

    /// <summary>
    /// The request went and no answer came back, so whether it happened is unknown.
    ///
    /// <b>Not the same as pending, and deliberately not retried.</b> A publish that may already have
    /// landed cannot be repeated on the chance it did not: the second copy of a note appears in a
    /// customer's ticket and the technician is the last to find out. It leaves this state only by asking
    /// the provider whether the thing exists.
    /// </summary>
    Uncertain,

    Done,

    /// <summary>Refused, or retried until the ceiling. A technician is told; nothing tries again.</summary>
    Failed,
}

/// <param name="SessionId">Which session the work belongs to. Retention uses it (INV-12).</param>
/// <param name="IdempotencyKey">
/// What makes this piece of work the same piece of work. Finalize can run twice (a crash between
/// drafting and recording it, a recovered session), and this is what stops that becoming two drafts.
/// </param>
/// <param name="Payload">
/// JSON for the sender. It never holds anything the session does not already hold, and it is deleted with
/// the session's raw data rather than outliving it.
/// </param>
public sealed record NewOutboxItem(string SessionId, OutboxKind Kind, string IdempotencyKey, string Payload)
{
    /// <summary>How long it waits before its first attempt (ST-173), so it can be taken back untouched. None by default.</summary>
    public TimeSpan Hold { get; init; }
}

/// <summary>
/// Where a draft stands with the review a company can ask for before it is sent (ST-193), kept as the queued
/// row's payload. A draft's payload was always empty and nothing reads it in an earlier version, so an older
/// build opens the same queue.
/// </summary>
public static class DraftReview
{
    /// <summary>No review was asked for.</summary>
    public const string None = "{}";

    /// <summary>Waiting for the technician. Never due, whatever its time says.</summary>
    public const string Waiting = "{\"review\":\"waiting\"}";

    /// <summary>The technician reviewed the session and sent it.</summary>
    public const string Done = "{\"review\":\"done\"}";

    /// <summary>What the outbox records for a draft the sender would not send unreviewed.</summary>
    public const string NotReviewed = "This session waits for the technician's review, so it was not sent.";
}

/// <param name="Required">Asked at every turn of the queue: whether a draft goes only once it was reviewed.</param>
/// <param name="Wait">How long a draft waits before it is sent when no review is asked for any more.</param>
/// <param name="Changed">Told when a draft began or stopped waiting for a review.</param>
/// <param name="Blocked">Why no draft can be sent from this PC at all (local-only, no backend), or null when one can. Asked at every turn.</param>
public sealed record ReviewRule(Func<bool> Required, Func<TimeSpan> Wait, Func<CancellationToken, Task>? Changed = null, Func<string?>? Blocked = null);

/// <param name="DueAt">When the hold ends and the draft may be sent.</param>
public sealed record HeldDraft(string SessionId, DateTimeOffset DueAt);

/// <summary>
/// Drafts waiting out their hold (ST-173): queued, never tried, not due yet. Each change is one statement on
/// the queue, so a draft is either taken back or released before the sender can see it, or not at all.
/// </summary>
public interface IHeldDrafts
{
    /// <summary>The held draft queued last, or null.</summary>
    Task<HeldDraft?> GetHeldDraftAsync(DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Makes the session's held draft due now. False when nothing was held for it.</summary>
    Task<bool> ReleaseHeldDraftAsync(string sessionId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// Takes the session's held draft out of the queue, so no request is ever made. False when nothing was
    /// held for it. A draft waiting for a review is held too (ST-193), as long as no request was ever made.
    /// </summary>
    Task<bool> TakeBackHeldDraftAsync(string sessionId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The sessions whose draft waits for the technician's review (ST-193), the one queued last first.</summary>
    Task<IReadOnlyList<string>> ListWaitingForReviewAsync(CancellationToken ct = default);

    /// <summary>The technician reviewed the session: its draft is due now. False when it was not waiting for that.</summary>
    Task<bool> ReviewedAsync(string sessionId, DateTimeOffset now, CancellationToken ct = default);
}

/// <param name="Attempts">How many times it has been sent. The backoff and the ceiling read this.</param>
/// <param name="DueAt">Not before this. A drain that runs early leaves it alone.</param>
/// <param name="RemoteId">What the far end called it, once it exists. Null until then.</param>
public sealed record OutboxItem(
    string Id,
    string SessionId,
    OutboxKind Kind,
    string IdempotencyKey,
    string Payload,
    OutboxState State,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset DueAt,
    DateTimeOffset? LastAttemptAt,
    string? LastError,
    string? RemoteId);

/// <summary>How a send ended. Four outcomes, because three of them are wrong for at least one caller.</summary>
public readonly record struct SendOutcome
{
    private SendOutcome(OutboxState state, string? remoteId, string? message, TimeSpan? retryAfter = null, bool nothingSent = false)
    {
        State = state;
        RemoteId = remoteId;
        Message = message;
        RetryAfter = retryAfter;
        NothingSent = nothingSent;
    }

    public OutboxState State { get; }

    public string? RemoteId { get; }

    /// <summary>Plain language for the technician. Spec §4's first half; never a stack trace.</summary>
    public string? Message { get; }

    /// <summary>
    /// When the far end said to come back, for a retry it named a time for. The outbox waits at least
    /// this long, and never less than its own backoff.
    /// </summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>
    /// The sender knew before sending that there was no point, so nothing left the machine: the device
    /// is not enrolled, or the far end has already said it will refuse until a time. Not an attempt, so
    /// it does not use up the item's patience.
    /// </summary>
    public bool NothingSent { get; }

    /// <summary>It happened, and the far end called it this.</summary>
    public static SendOutcome Done(string? remoteId) => new(OutboxState.Done, remoteId, null);

    /// <summary>It did not happen and could next time: no network, a timeout before sending, a rate limit.</summary>
    public static SendOutcome Retry(string message) => new(OutboxState.Pending, null, message);

    /// <summary>A retry the far end named a time for, from its Retry-After. Null is the plain backoff.</summary>
    public static SendOutcome Retry(string message, TimeSpan? after) => new(OutboxState.Pending, null, message, after);

    /// <summary>Not tried, and worth trying after <paramref name="after"/>: see <see cref="NothingSent"/>.</summary>
    public static SendOutcome NotSent(string message, TimeSpan? after) => new(OutboxState.Pending, null, message, after, nothingSent: true);

    /// <summary>It will not happen: a missing ticket, a rejected payload, credentials that are wrong.</summary>
    public static SendOutcome Failed(string message) => new(OutboxState.Failed, null, message);

    /// <summary>
    /// The request went and the answer did not come back.
    ///
    /// The one outcome that must not be guessed at. Treating it as a retry duplicates work that may have
    /// landed; treating it as done loses work that may not have.
    /// </summary>
    public static SendOutcome Unknown(string message) => new(OutboxState.Uncertain, null, message);
}

/// <param name="Drafts">Sessions waiting to be drafted, those waiting for a review left out. Spec §5 S3's "Draft pending: offline".</param>
/// <param name="Uncertain">Work somebody has to look at, because nothing will resolve it on its own.</param>
public readonly record struct OutboxWaiting(int Drafts, int Publishes, int Uncertain)
{
    public int Total => Drafts + Publishes + Uncertain;
}

/// <summary>Where the queue is kept. The encrypted session store implements it (ST-005).</summary>
public interface IOutboxStore
{
    /// <returns>False when an item with the same idempotency key is already queued.</returns>
    Task<bool> EnqueueAsync(OutboxItem item, CancellationToken ct = default);

    /// <summary>The oldest piece of work that is due, or null. Uncertain items are not due; they are asked about.</summary>
    Task<OutboxItem?> TakeDueAsync(DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The oldest uncertain item, for the confirmation pass.</summary>
    Task<OutboxItem?> TakeUncertainAsync(CancellationToken ct = default);

    /// <returns>False when the item is no longer there: its session was discarded or purged meanwhile.</returns>
    Task<bool> UpdateAsync(OutboxItem item, CancellationToken ct = default);

    Task<OutboxWaiting> CountWaitingAsync(CancellationToken ct = default);

    /// <summary>
    /// With <paramref name="required"/>, every pending draft nobody reviewed waits for a review from now on.
    /// Without it, every draft that waited for one is due at <paramref name="due"/>, as if queued now (ST-193).
    /// </summary>
    /// <returns>How many drafts it changed.</returns>
    Task<int> ApplyReviewAsync(bool required, DateTimeOffset due, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// Fails every draft that still waits for a review, with <paramref name="reason"/>, as one statement:
    /// one the technician has just sent is not among them. It was never due, so no request was made (ST-193).
    /// </summary>
    /// <returns>The drafts it failed, as stored.</returns>
    Task<IReadOnlyList<OutboxItem>> FailWaitingForReviewAsync(string reason, CancellationToken ct = default);

    /// <summary>Whether the technician ever reviewed this session and sent it (ST-193).</summary>
    Task<bool> WasReviewedAsync(string sessionId, CancellationToken ct = default);
}
