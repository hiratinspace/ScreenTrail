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

    /// <summary>
    /// Whether an invite code entered here ends it. A paused organization and a version too old are the
    /// admin's to put right, so those offer no button: one that cannot help is worse than none.
    /// </summary>
    public static bool Activates(string? reason) => reason is DraftsWaitReasons.NotActivated or DraftsWaitReasons.Revoked;

    /// <summary>The banner across the window.</summary>
    public static string Banner(string reason) => reason switch
    {
        DraftsWaitReasons.Revoked => "This PC's access was revoked, so notes are not drafted. Sessions you record wait here. Ask your ScreenTrail admin for a new invite.",
        DraftsWaitReasons.Paused => "ScreenTrail is paused for your organization, so notes are not drafted. Sessions you record wait here. Ask your ScreenTrail admin about it.",
        DraftsWaitReasons.TooOld => "This version of ScreenTrail is too old to connect, so notes are not drafted. Sessions you record wait here. Ask your ScreenTrail admin to install the current version.",
        _ => "This PC is not activated, so notes are not drafted. Sessions you record wait here until you activate it.",
    };

    /// <summary>Between sessions in the tray, after the state. Short, so the tooltip holds it.</summary>
    public static string Count(string reason) => reason switch
    {
        DraftsWaitReasons.Revoked => "Access revoked, notes wait",
        DraftsWaitReasons.Paused => "ScreenTrail paused, notes wait",
        DraftsWaitReasons.TooOld => "Update needed, notes wait",
        _ => "Not activated, notes wait",
    };

    /// <summary>Review, where the note will be, and the pill's second line.</summary>
    public static string Pending(string reason) => reason switch
    {
        DraftsWaitReasons.Revoked => "The note is not drafted yet: this PC's access was revoked. It is drafted once the PC is activated again.",
        DraftsWaitReasons.Paused => "The note is not drafted yet: ScreenTrail is paused for your organization. It is drafted once that ends.",
        DraftsWaitReasons.TooOld => "The note is not drafted yet: this version of ScreenTrail is too old. It is drafted once a newer one is installed.",
        _ => "The note is not drafted yet: this PC is not activated. It is drafted once you activate it.",
    };
}
