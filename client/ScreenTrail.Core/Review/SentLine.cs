using System.Globalization;
using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;

namespace ScreenTrail.Core.Review;

/// <param name="Line">One sentence: how much went and where, or that nothing did.</param>
/// <param name="Details">What the line opens to. Empty when there is nothing to add.</param>
public sealed record SentSummary(string Line, IReadOnlyList<string> Details);

/// <summary>
/// "What left this PC" for one session (ST-166), in Review and on the receipt. Every figure is an audit
/// row's or the session's own count: bytes, hosts and numbers, never a path, a title or a word of the note
/// (INV-10). It claims no more than the rows support, and says so when they cannot be read.
/// </summary>
public static class SentLine
{
    public const string Unreadable = "ScreenTrail could not read its record of what left this PC";
    public const string Nothing = "Nothing left this PC";

    /// <summary>Not local-only: a suggested ticket number may have been looked up, so the sentence names what did not go.</summary>
    public const string NothingOfTheSession = "No screenshots, transcript or note left this PC";

    /// <summary>The session has a note or a publish but no row says anything went, so the absence proves nothing.</summary>
    public const string NoRecord = "There is no record of this session leaving this PC";

    /// <summary>The service's half: one session's rows, added up.</summary>
    public static SentReported From(IReadOnlyList<AuditRecord> rows, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var summary = AuditExport.Summarise(rows, sessionId);
        return new SentReported
        {
            Hosts = summary.BytesSent,
            Unanswered = rows.Count(r => r.SessionId == sessionId && r.Type == AuditTypes.SendUnanswered),
            ItemsMasked = summary.RedactionsByKind.Values.Sum(),
            ScreenshotsPurged = summary.FramesPurgedUnredacted,
            Drafting = Drafting(rows, sessionId),
        };
    }

    /// <summary>Whether the session went for drafting, by its own rows (ST-193). One answer settles it, whatever went unanswered.</summary>
    private static string? Drafting(IReadOnlyList<AuditRecord> rows, string sessionId)
    {
        var requests = rows.Where(r => r.SessionId == sessionId && r.Type == AuditTypes.SessionSentForDrafting).ToList();
        return requests.Count == 0 ? null
            : requests.Exists(r => r.Detail == Net.SentAudit.Answered) ? DraftingSent.Sent
            : DraftingSent.Unanswered;
    }

    /// <param name="sent">Null when the audit log could not be read.</param>
    /// <param name="published">An earlier or a new publish reached a destination, or may have.</param>
    public static SentSummary Describe(SentReported? sent, Session session, bool published)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (sent is null)
        {
            return new SentSummary(Unreadable, []);
        }

        var details = new List<string>();
        if (sent.Drafting is { } drafting)
        {
            var withheld = Intel.BundleBuilder.Withheld(session);
            var kept = session.Frames.Count(f => !f.ExcludedByUser && withheld(f));
            var except = kept == 0 ? "any you left out before it went" : $"{Count(kept, "screenshot")} ScreenTrail withheld and any you left out before it went";
            details.Add($"{(drafting == DraftingSent.Sent ? "Sent for drafting." : "It may have been sent for drafting: the backend did not answer.")} Every screenshot here counts as sent, except {except}");
        }

        foreach (var (host, bytes) in sent.Hosts.OrderBy(h => h.Key, StringComparer.Ordinal))
        {
            details.Add($"{Size(bytes)} to {host}");
        }

        if (sent.Unanswered > 0)
        {
            details.Add($"{Count(sent.Unanswered, "request")} got no answer, so what {(sent.Unanswered == 1 ? "it" : "they")} carried may have left this PC");
        }

        if (sent.ItemsMasked > 0)
        {
            details.Add($"{Count(sent.ItemsMasked, "item")} masked before anything could be sent");
        }

        if (session.Frames.Count(f => f.ExcludedByUser) is > 0 and var left)
        {
            details.Add($"{Count(left, "screenshot")} left out by you");
        }

        if (sent.ScreenshotsPurged > 0)
        {
            details.Add($"{Count(sent.ScreenshotsPurged, "screenshot")} not kept because masking could not finish");
        }

        return new SentSummary(Headline(sent, session, published), details);
    }

    /// <summary>
    /// <see cref="WentForDrafting"/>'s answer when something of the session left, or may have, and nothing says
    /// whether it was a request to draft it or a publish. Never on the wire.
    /// </summary>
    public const string Unclear = "unclear";

    /// <summary>
    /// Whether this session went for drafting (ST-193): <see cref="DraftingSent"/>, <see cref="Unclear"/>, or
    /// null when nothing says it did.
    ///
    /// A session from before the row that records it has only its hosts and bytes, which a publish and a count
    /// of the session write too. Both need a note, so while there is none they are a request to draft it. A
    /// cloud note proves one. With a note written here they may be either.
    /// </summary>
    /// <param name="sent">Null when the audit log could not be read, which rules nothing out.</param>
    /// <param name="onItsWay">A draft of it may be out right now (<see cref="MayBeOut"/>).</param>
    public static string? WentForDrafting(SentReported? sent, Session session, bool onItsWay)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (sent?.Drafting is { } recorded)
        {
            return recorded;
        }

        if (session.LocalOnly)
        {
            return null;
        }

        return session.Draft switch
        {
            { Source: DraftSource.Cloud } => DraftingSent.Sent,
            null when sent?.Hosts.Count > 0 => DraftingSent.Sent,
            null when sent?.Unanswered > 0 || onItsWay => DraftingSent.Unanswered,
            _ => sent is null || sent.Hosts.Count > 0 || sent.Unanswered > 0 ? Unclear : null,
        };
    }

    /// <summary>
    /// Whether a request for the session's draft may be out now: it is owed one, and nothing keeps it here (its
    /// review, its hold, or a PC that cannot send for drafting). With the service away nothing is known, so it may.
    /// </summary>
    /// <param name="known">What capture is doing now, or null when nobody answers.</param>
    public static bool MayBeOut(CaptureStateSnapshot? known, string sessionId) =>
        known is null || (!known.WaitsForReview(sessionId) && known.HeldSessionId != sessionId && known.DraftsWait is null);

    /// <summary>
    /// Said when a screenshot is left out, deleted or blurred after that: the change is for this PC and the
    /// ticket, and takes nothing back. Null when the session has not gone.
    ///
    /// Whether this one screenshot went is not known: it may have been left out then and put back since.
    /// </summary>
    public static string? AlreadySent(string? drafting) => drafting switch
    {
        null => null,
        DraftingSent.Sent => $"This session was already sent for drafting. {IfItWasInIt}",
        Unclear => $"Something from this session may already have left this PC. {IfItWasInIt}",
        _ => $"This session may already have been sent for drafting. {IfItWasInIt}",
    };

    private const string IfItWasInIt = "If this screenshot was in it then, it counts as sent. Your change is for this PC and the ticket.";

    private static string Headline(SentReported sent, Session session, bool published)
    {
        var total = Size(sent.Hosts.Values.Sum());
        return sent.Hosts.Count switch
        {
            1 => $"Sent from this PC: {total} to {sent.Hosts.Keys.First()}",
            > 1 => $"Sent from this PC: {total} to {sent.Hosts.Count} addresses",
            _ when sent.Unanswered > 0 => "Something may have left this PC: the backend did not answer",
            _ when published || (session.Draft is not null && !session.LocalOnly) => NoRecord,
            _ when session.LocalOnly => Nothing,
            _ => NothingOfTheSession,
        };
    }

    private static string Count(long count, string one) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {one}{(count == 1 ? string.Empty : "s")}");

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => Count(bytes, "byte"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(bytes / 1024.0)} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.0} MB"),
    };
}
