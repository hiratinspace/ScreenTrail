using System.Globalization;
using ScreenTrail.Core.Notifications;
using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Core.Shell;

/// <summary>
/// What ScreenTrail says about a finished session that waits for its technician to look at it before it is
/// sent for drafting (ST-193). The service holds it; these are only its words, in one place so the pill,
/// the tray, the window, the notice and Review say the same thing.
/// </summary>
public static class ReviewFirstWords
{
    /// <summary>The pill, the tray and the window's status line.</summary>
    public const string Line = "Not recording: waiting for your review";

    /// <summary>The pill's second line.</summary>
    public const string PillTooltip = "Nothing is being captured. Look at the session in Review, then send it for drafting. It is not sent until you do.";

    /// <summary>The badge in the rail and in All sessions, where "No draft yet" would not say who it waits for.</summary>
    public const string Badge = "Review to send";

    public const string Heading = "Look at this session, then send it";

    /// <summary>Said only when no request for a draft has gone.</summary>
    public const string NothingSent = "It has not been sent for drafting. It waits here until you send it.";

    /// <summary>In its place when an earlier request with this session went, or may have.</summary>
    public const string SentBefore = "It may already have been sent for drafting once. It is not sent again until you send it.";

    /// <summary>What drafting uses, and what can be done about it first.</summary>
    public const string WhatIsUsed = "The note is drafted from up to 25 of the screenshots that are not left out, the text on them, the timeline and what was said. You can leave out or blur screenshots first, or discard the session.";

    public const string SendButton = "Send for drafting";

    public const string LookButton = "See the screenshots";

    /// <summary>Why Publish is disabled meanwhile.</summary>
    public const string NothingToPublish = "There is no note to publish yet. Look at the session and send it for drafting first.";

    /// <summary>Pressed while a blur has no answer yet: what is sent has to be the picture from after it.</summary>
    public const string BlurStillRunning = "A blur is still being applied. Send the session once it has landed.";

    /// <summary>Whether the session capture rests on is the one that waits.</summary>
    public static bool Rests(CaptureStateSnapshot? capture) =>
        capture is { State: CaptureStates.DraftPending } && capture.WaitsForReview(capture.SessionId);

    /// <summary>"1 session waits for your review", for the tray; null when none does.</summary>
    public static string? Count(int sessions) => sessions switch
    {
        <= 0 => null,
        1 => "1 session waits for your review",
        _ => string.Create(CultureInfo.InvariantCulture, $"{sessions} sessions wait for your review"),
    };

    /// <summary>The start of the notice's key, and so of its toast's tag.</summary>
    public const string NoticePrefix = "review-first:";

    /// <summary>One notice per session. Nothing of the session's own is in it.</summary>
    public static Notification Notice(string? sessionId) => new(
        $"It is not sent for drafting until you send it. {Notices.SelectToOpen}",
        NotificationAction.Open,
        $"{NoticePrefix}{sessionId}",
        "Session ready to review")
    {
        SessionId = sessionId,
    };
}
