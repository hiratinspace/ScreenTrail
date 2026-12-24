using ScreenTrail.Core.Hud;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Tests.Hud;

/// <summary>ST-173: what the pill, the tray and the discard dialog say while a finished session's draft is held.</summary>
public sealed class HeldHudTests
{
    private static readonly CaptureStateSnapshot Held = new() { State = CaptureStates.DraftPending, SessionId = "s1", HeldSessionId = "s1", HeldMs = 25_000, ElapsedMs = 60_000 };

    [Fact]
    public void ThePillCountsDownWithDiscardAndSendNow()
    {
        var hud = HudState.For(Held);

        Assert.Equal(("Sending the draft in", "0:25"), (hud.State.Text, hud.Timer));
        Assert.Equal([HudAction.DiscardHeld, HudAction.SendHeld], HudControls.For(Held).Select(c => c.Action));
        Assert.Equal(["Discard", "Send now"], HudControls.For(Held).Select(c => c.Tooltip));
        Assert.Contains("25 seconds left", hud.Spoken, StringComparison.Ordinal);

        // Announced once, not every second.
        Assert.Equal(hud.Announcement, HudState.For(Held with { HeldMs = 24_000 }).Announcement);
    }

    [Theory]
    [InlineData(CaptureStates.Recording)]
    [InlineData(CaptureStates.Paused)]
    [InlineData(CaptureStates.Suppressed)]
    [InlineData(CaptureStates.Finalizing)]
    public void AnotherSessionUnderWayIsAllThePillSays(string state)
    {
        // INV-4. The countdown stays in the tray, beside the state.
        var capture = Held with { State = state, SessionId = "s2" };

        Assert.Null(HudState.For(capture).HeldMs);
        Assert.DoesNotContain(HudControls.For(capture), c => c.Action is HudAction.DiscardHeld or HudAction.SendHeld);
        Assert.Equal("The last session's draft is sent in 0:25", TrayPresence.From(Shell(capture)).Counts);
        Assert.Contains(TrayMenu.For(Shell(capture), false), r => r.Command == TrayCommand.DiscardHeld);
    }

    [Fact]
    public void TheTraySaysTheSameAndOffersTheSameTwoThings()
    {
        var presence = TrayPresence.From(Shell(Held));
        var rows = TrayMenu.For(Shell(Held), false);

        Assert.Equal("Not recording: sending the draft in 0:25", presence.StateLine);
        Assert.Equal($"ScreenTrail · {presence.StateLine}", presence.Tooltip);
        Assert.Contains(rows, r => r.Command == TrayCommand.SendHeld);
        Assert.Contains(rows, r => r.Command == TrayCommand.DiscardHeld);

        // One discard, not two: the typed one comes back when the hold ends.
        Assert.DoesNotContain(rows, r => r.Command == TrayCommand.Discard);
        Assert.Contains(TrayMenu.For(Shell(Held with { HeldSessionId = null, HeldMs = null }), false), r => r.Command == TrayCommand.Discard);
    }

    [Fact]
    public void EveryRowKeepsItsOwnAccessKey()
    {
        foreach (var state in new[] { CaptureStates.Recording, CaptureStates.Paused, CaptureStates.DraftPending })
        {
            var items = TrayMenu.For(Shell(Held with { State = state, DraftsReady = 2 }), false).Where(r => r.Kind == TrayRowKind.Item).ToList();
            Assert.Equal(items.Count, items.Select(r => r.AccessKey).Distinct().Count());
        }
    }

    [Fact]
    public void TheClockCountsDownThenLetsGoAndStops()
    {
        var time = new TickingTime(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
        var state = new ShellState();
        using var clock = new RecordingClock(state, time);
        var seen = new List<string?>();
        clock.Ticked += () => seen.Add(HudState.For(clock.Show(state.Snapshot.KnownCapture)).Timer);

        state.Connected(Held with { HeldMs = 2_500, ElapsedMs = null });
        Assert.True(clock.Running);
        time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(["0:02", "0:01", null], seen);
        Assert.False(clock.Running);
        Assert.Equal(0, time.Armed);
        Assert.Equal("Not recording: drafting the note", HudState.For(clock.Show(state.Snapshot.KnownCapture)).State.Text);
    }

    [Fact]
    public void TheDiscardDialogSaysWhenTheRequestHasGone()
    {
        static SentReported Sent(int unanswered, params string[] hosts) =>
            new() { Hosts = hosts.ToDictionary(h => h, _ => 10L), Unanswered = unanswered, ItemsMasked = 0, ScreenshotsPurged = 0 };

        Assert.EndsWith(ConfirmCopy.AlreadySent, ConfirmCopy.DiscardAfter(Sent(0, "api.example.com")).Consequence, StringComparison.Ordinal);
        Assert.EndsWith(ConfirmCopy.MaybeSent, ConfirmCopy.DiscardAfter(Sent(1)).Consequence, StringComparison.Ordinal);
        Assert.Equal(ConfirmCopy.DiscardSession, ConfirmCopy.DiscardAfter(Sent(0)));
        Assert.Equal(ConfirmCopy.DiscardSession, ConfirmCopy.DiscardAfter(null));
    }

    private static ShellSnapshot Shell(CaptureStateSnapshot capture) => new(ServiceConnection.Connected, capture, ShellView.Review, null);
}
