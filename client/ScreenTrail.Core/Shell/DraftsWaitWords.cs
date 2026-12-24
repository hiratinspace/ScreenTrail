using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Core.Shell;

/// <summary>
/// What the window, the tray, the pill and Review say while no note can be drafted for want of an
/// activation (ST-175). A PC whose activation was skipped recorded for days with every draft waiting and
/// "drafting the note" on screen, which was not so.
/// </summary>
public static class DraftsWaitWords
{
    /// <summary>The state line and the pill, in place of "drafting the note".</summary>
    public const string Line = "Not recording: the draft is waiting";

    /// <summary>The tray's row and the banner's button: Settings, at Activation.</summary>
    public const string TrayText = "Acti&vate this PC";

    public const string ButtonText = "Activate";

    /// <summary>The Settings section the button opens.</summary>
    public const string Section = "Activation";

    /// <summary>The banner across the window.</summary>
    public static string Banner(string reason) => reason == DraftsWaitReasons.Revoked
        ? "This PC's access was revoked, so notes are not drafted. Sessions you record wait here. Ask your ScreenTrail admin for a new invite."
        : "This PC is not activated, so notes are not drafted. Sessions you record wait here until you activate it.";

    /// <summary>Between sessions in the tray, after the state. Short, so the tooltip holds it.</summary>
    public static string Count(string reason) => reason == DraftsWaitReasons.Revoked ? "Access revoked, notes wait" : "Not activated, notes wait";

    /// <summary>Review, where the note will be, and the pill's second line.</summary>
    public static string Pending(string reason) => reason == DraftsWaitReasons.Revoked
        ? "The note is not drafted yet: this PC's access was revoked. It is drafted once the PC is activated again."
        : "The note is not drafted yet: this PC is not activated. It is drafted once you activate it.";
}
