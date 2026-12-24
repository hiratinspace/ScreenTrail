using ScreenTrail.Core.Review.Publish;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Core.Notifications;

/// <summary>
/// What is said when a publish that did not wholly work ends where nobody is looking (ST-176). The receipt
/// says it in Review; a technician who had gone on to the next thing was told nothing, and a customer's
/// ticket stood there without its time entry.
///
/// Destinations and the ticket's number only: a toast is kept by Windows and may be read by whoever is
/// looking at the screen, so neither the customer nor the provider's own words are in it.
/// </summary>
public static class PublishNotices
{
    /// <param name="panel">The publish that ended.</param>
    /// <param name="answered">False when the send threw, and the panel's results are not about it.</param>
    /// <returns>What to say, or null for a publish that wholly worked.</returns>
    public static Notification? For(PublishPanel panel, string sessionId, bool answered)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (!answered)
        {
            return Notice(sessionId, $"Not published to ticket #{panel.Ticket?.Id}", "Your note is kept.");
        }

        if (panel.Results.Count == 0)
        {
            // Nothing was sent: the service holds an earlier publish the pane did not know about.
            return Notice(sessionId, $"Not published to ticket #{panel.Ticket?.Id}", "An earlier publish is already on the ticket, or may be.");
        }

        if (panel.Published)
        {
            return panel.Results.Any(r => r.Kind == DestinationResult.Partial)
                ? Notice(sessionId, panel.ReceiptHeading!, "Something was left out.")
                : null;
        }

        return Notice(sessionId, panel.ReceiptHeading!, string.Join(" ", panel.Results.Select(Words)));
    }

    private static string Words(DestinationResult result)
    {
        var label = PublishPanel.LabelOf(result.Destination);
        return result.Ok ? $"{label} published."
            : result.MayHaveLanded ? $"{label} not confirmed."
            : result.Kind == DestinationResult.NeedsMapping ? $"{label} needs a company chosen."
            : $"{label} failed.";
    }

    private static Notification Notice(string sessionId, string title, string text) =>
        new($"{text} {Notices.SelectToOpen}", NotificationAction.Open, $"publish-ended:{sessionId}", title, NotificationLevel.Warning) { SessionId = sessionId };
}

/// <summary>
/// The publishes that ended unseen, kept until they may be said: Spec §4 forbids interrupting a recording,
/// and the next session has often started by the time one ends. The newest for a session replaces the last.
/// </summary>
public sealed class UnseenPublishes
{
    private readonly List<Notification> _held = [];

    /// <summary>Whether the technician is looking at this session's receipt: ScreenTrail in front, on Review, on that session.</summary>
    public static bool Seen(ShellSnapshot snapshot, bool windowInFront, string? sessionId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return windowInFront && snapshot.View == ShellView.Review && snapshot.Reviewing == sessionId;
    }

    /// <param name="notice">What to say, or null for a publish that wholly worked, which ends what was held for the session.</param>
    public void Ended(string sessionId, Notification? notice)
    {
        _ = _held.RemoveAll(n => n.SessionId == sessionId);
        if (notice is not null)
        {
            _held.Add(notice);
        }
    }

    /// <summary>What may be said now, taken out: nothing during a session, and nothing about a receipt already on screen.</summary>
    public IReadOnlyList<Notification> Take(ShellSnapshot snapshot, bool windowInFront)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _ = _held.RemoveAll(n => Seen(snapshot, windowInFront, n.SessionId));
        if (_held.Count == 0 || SessionDiscard.Capturing(snapshot.Capture))
        {
            return [];
        }

        IReadOnlyList<Notification> due = [.. _held];
        _held.Clear();
        return due;
    }
}
