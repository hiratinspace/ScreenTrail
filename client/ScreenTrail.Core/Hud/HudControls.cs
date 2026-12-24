using ScreenTrail.Core.Input;
using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Core.Hud;

/// <summary>What a control on the pill asks the service to do. Each is a command the service already has.</summary>
public enum HudAction
{
    /// <summary><c>mark_moment</c>.</summary>
    Mark,

    /// <summary><c>pause</c>.</summary>
    Pause,

    /// <summary><c>resume</c>.</summary>
    Resume,

    /// <summary><c>stop</c>: stop and draft.</summary>
    Stop,

    /// <summary><c>discard_held_draft</c>: the session is thrown away before anything is sent (ST-173).</summary>
    DiscardHeld,

    /// <summary><c>send_held_draft</c>: the draft goes now.</summary>
    SendHeld,
}

/// <param name="Action">What it asks for.</param>
/// <param name="Name">The action in words, as the tray and the shortcut sheet say it.</param>
/// <param name="Hotkey">The default chord that does the same thing (Spec §5 S1).</param>
public sealed record HudControl(HudAction Action, string Name, string Hotkey)
{
    /// <summary>Spec §5 S2: on hover or focus, the name and the hotkey ("Pause · Ctrl+Alt+P").</summary>
    /// <remarks>
    /// A screen reader is given <see cref="Name"/> alone, with <see cref="Hotkey"/> as the button's accelerator
    /// key, so Narrator says "Pause" and offers the chord as the shortcut (review finding E-22).
    /// </remarks>
    public string Tooltip => Hotkey.Length == 0 ? Name : $"{Name} · {Hotkey}";
}

/// <summary>
/// The pill's Pause, Stop and Mark (Spec §5 S2, v0.6.0).
///
/// Offered only where the session machine would accept them, so a click is never one the service
/// silently refuses: pause from recording or suppressed, resume from paused, stop from any of the three,
/// and mark only while recording (<c>SessionMachine</c>). The pill decides nothing more than that; what
/// each one does is the service's, unchanged.
/// </summary>
public static class HudControls
{
    public static HudControl Mark => new(HudAction.Mark, "Mark a moment", Chord(HotkeyAction.MarkMoment));

    public static HudControl Pause => new(HudAction.Pause, "Pause", Chord(HotkeyAction.PauseOrResume));

    public static HudControl Resume => new(HudAction.Resume, "Resume", Chord(HotkeyAction.PauseOrResume));

    public static HudControl Stop => new(HudAction.Stop, "Stop and draft", Chord(HotkeyAction.StopAndDraft));

    public static HudControl DiscardHeld => new(HudAction.DiscardHeld, "Discard", string.Empty);

    public static HudControl SendHeld => new(HudAction.SendHeld, "Send now", string.Empty);

    /// <summary>The controls for this state, in the order the pill draws them: Mark, Pause or Resume, Stop.</summary>
    /// <param name="capture">The last thing the service said; null when the UI has not heard from it.</param>
    public static IReadOnlyList<HudControl> For(CaptureStateSnapshot? capture) => capture?.State switch
    {
        CaptureStates.Recording => [Mark, Pause, Stop],
        CaptureStates.Paused => [Resume, Stop],
        CaptureStates.Suppressed => [Pause, Stop],

        // A finished session's draft is held: the two things that can be done about it (ST-173).
        _ when HudState.Held(capture) is not null => [DiscardHeld, SendHeld],

        // Not heard from, between sessions, finishing up, or a state this build does not know: a command
        // sent now would be refused or would act on something the technician cannot see.
        _ => [],
    };

    // As bound now, not the shipped default (review finding E-03): a property, so a rebind shows.
    private static string Chord(HotkeyAction action) => HotkeyText.For(action);
}
