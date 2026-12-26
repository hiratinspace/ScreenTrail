using ScreenTrail.Core.History;
using ScreenTrail.Core.Hud;
using ScreenTrail.Core.Notifications;
using ScreenTrail.Core.Review;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;
using ScreenTrail.Tests.Review;

namespace ScreenTrail.Tests.Shell;

/// <summary>ST-193: everywhere that would say "drafting the note" says the session waits for its technician.</summary>
public sealed class ReviewFirstWordsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ThePillTheTrayAndTheWindowSayItWaitsForTheTechnician()
    {
        var snapshot = Snapshot(Waiting("s1"));

        Assert.Equal("Not recording: waiting for your review", HudState.For(snapshot.Capture).State.Text);
        Assert.Empty(HudControls.For(snapshot.Capture));
        Assert.True(HudState.KnownIdle(snapshot.Capture));
        Assert.Equal("Not recording: waiting for your review", ShellStatus.Describe(snapshot));
        var tray = TrayPresence.From(snapshot);
        Assert.Equal(("Not recording: waiting for your review", TrayIcon.DraftReady), (tray.StateLine, tray.Icon));
        Assert.Null(tray.Counts);
        Assert.Equal("ScreenTrail · Not recording: waiting for your review", tray.Tooltip);
        Assert.True(tray.Tooltip.Length <= TrayPresence.TooltipLimit);
    }

    [Fact]
    public void AnotherSessionsDraftOnItsWayIsNotSaidToWaitAndTheOnesThatDoAreCounted()
    {
        var snapshot = Snapshot(Waiting("s1") with { SessionId = "s2", WaitingForReview = ["s1", "s0"] });

        Assert.Equal("Not recording: drafting the note", HudState.For(snapshot.Capture).State.Text);
        Assert.Equal("2 sessions wait for your review", TrayPresence.From(snapshot).Counts);
    }

    [Fact]
    public void AfterARestartTheTrayStillSaysOneWaits()
    {
        var tray = TrayPresence.From(Snapshot(new CaptureStateSnapshot { State = CaptureStates.Idle, WaitingForReview = ["s1"] }));

        Assert.Equal(("1 session waits for your review", TrayIcon.DraftReady), (tray.Counts, tray.Icon));
        Assert.Equal("ScreenTrail · Not recording · 1 session waits for your review", tray.Tooltip);
    }

    [Fact]
    public void WhileAnotherSessionIsRecordedNothingIsSaidAboutIt()
    {
        var recording = new CaptureStateSnapshot { State = CaptureStates.Recording, SessionId = "s2", ElapsedMs = 1000, WaitingForReview = ["s1"] };

        Assert.Null(Notices.For(recording));
        Assert.Null(TrayPresence.From(Snapshot(recording)).Counts);
        Assert.Equal("Recording", HudState.For(recording).State.Text);
    }

    [Fact]
    public void ItIsAnnouncedOncePerSessionWithNothingOfTheSessionInIt()
    {
        var notifier = new Notifier();

        var said = notifier.Observe(Waiting("s1"));
        Assert.Equal(("Session ready to review", "It is not sent for drafting until you send it. Select to open it.", NotificationAction.Open, "s1"), (said!.Title, said.Text, said.Action, said.SessionId));
        Assert.Null(notifier.Observe(Waiting("s1")));
        Assert.NotNull(notifier.Observe(Waiting("s2")));
    }

    [Fact]
    public void ItsToastGoesOnceTheSessionNoLongerWaits()
    {
        string[] shown = [ToastContent.Tag(ReviewFirstWords.Notice("s1")), ToastContent.Tag(ReviewFirstWords.Notice("s2")), "outbox-offline"];

        Assert.Equal([shown[0]], DraftToasts.ToRemove(shown, Waiting("s2")));
        Assert.Empty(DraftToasts.ToRemove(shown, known: null));
    }

    [Fact]
    public void TheListsSayWhatToDoAboutItAndKeepItInToCheck()
    {
        var row = Row(waiting: true);

        Assert.Equal("Review to send", InboxRail.Item(row, Now, TimeZoneInfo.Utc).Badge);
        Assert.Equal(InboxGroup.ToCheck, InboxRail.GroupOf(row, Now, TimeZoneInfo.Utc));
        Assert.True(InboxRail.Matches(row, "review to send", Now, TimeZoneInfo.Utc));
        Assert.Equal(("Review to send", "Accent"), (StatusBadges.Of(row).Word, StatusBadges.Of(row).Tone));
        Assert.Equal("No draft yet", StatusBadges.Of(Row(waiting: false)).Word);
        Assert.Equal("Discarded", StatusBadges.Of(Row(waiting: true) with { Status = "discarded" }).Word);
    }

    [Fact]
    public void TheWindowTurnsToItOnceAndLeavesASessionOpenedAfterwardsAlone()
    {
        var state = new ShellState();
        state.Connected(Waiting("s1"));
        Assert.Equal("s1", state.Snapshot.Reviewing);

        state.OpenSession("s0");
        state.Observe(Waiting("s1") with { PublishesUnconfirmed = 1 });
        Assert.Equal("s0", state.Snapshot.Reviewing);

        state.Observe(Waiting("s2"));
        Assert.Equal("s2", state.Snapshot.Reviewing);
    }

    [Fact]
    public void APolicyThatHoldsTheSessionCaptureRestsOnLeavesTheOneThatIsOpen()
    {
        var state = new ShellState();
        state.Connected(new CaptureStateSnapshot { State = CaptureStates.DraftPending, SessionId = "s1" });
        state.OpenSession("s0");

        // The setting is turned on: the draft that was on its way now waits.
        state.Observe(Waiting("s1"));
        Assert.Equal("s0", state.Snapshot.Reviewing);

        // And off, on, with its note there: said again, it is no news either.
        var ready = new CaptureStateSnapshot { State = CaptureStates.DraftReady, SessionId = "s1" };
        state.Observe(ready);
        Assert.Equal("s1", state.Snapshot.Reviewing);
        state.OpenSession("s0");
        state.Observe(ready with { WaitingForReview = ["s2"] });
        Assert.Equal("s0", state.Snapshot.Reviewing);

        // One that has just finished is still turned to.
        state.Observe(new CaptureStateSnapshot { State = CaptureStates.Finalizing, SessionId = "s3" });
        state.Observe(Waiting("s3"));
        Assert.Equal("s3", state.Snapshot.Reviewing);
    }

    [Fact]
    public void ReviewIsReadAgainWhenTheSessionIsSentOrStartsToWaitAndNotOtherwise()
    {
        var panes = new ShellPanes();
        var waiting = Snapshot(Waiting("s1"));
        Assert.Equal(PaneAction.LoadReview, panes.Next(waiting).Action);
        Assert.Equal(PaneAction.None, panes.Next(waiting).Action);

        // Another session starts to wait: nothing about this one has changed.
        Assert.Equal(PaneAction.None, panes.Next(Snapshot(Waiting("s1") with { WaitingForReview = ["s3", "s1"] })).Action);

        var sent = Snapshot(Waiting("s1") with { WaitingForReview = null });
        Assert.Equal(PaneAction.LoadReview, panes.Next(sent).Action);
        Assert.Equal(PaneAction.None, panes.Next(sent).Action);
        Assert.Equal(PaneAction.LoadReview, panes.Next(waiting).Action);
    }

    [Fact]
    public void AllSessionsIsReadAgainWhenASessionStopsWaiting()
    {
        var panes = new ShellPanes();
        var waiting = Snapshot(new CaptureStateSnapshot { State = CaptureStates.Idle, WaitingForReview = ["s1"] }) with { View = ShellView.History };
        Assert.True(panes.Next(waiting).RefreshHistory);
        Assert.False(panes.Next(waiting).RefreshHistory);

        Assert.True(panes.Next(waiting with { Capture = CaptureStateSnapshot.Idle }).RefreshHistory);
    }

    [Fact]
    public void PublishSaysToSendItFirst() =>
        Assert.Equal(
            "There is no note to publish yet. Look at the session and send it for drafting first.",
            NoteBanners.PublishBlockedBecause(Session(), ticketChosen: false, draftPending: true, reviewFirst: true));

    [Fact]
    public void OnceSentReviewSaysEveryScreenshotCountsAsSent()
    {
        var sent = new SentReported { Hosts = new Dictionary<string, long> { ["host.example"] = 2048 }, Unanswered = 0, ItemsMasked = 0, ScreenshotsPurged = 0, Drafting = DraftingSent.Sent };

        Assert.Equal(
            "Sent for drafting. Every screenshot here counts as sent, except any you left out before it went",
            SentLine.Describe(sent, Session(Frame("f1")), published: false).Details[0]);
        Assert.Equal(
            "Sent for drafting. Every screenshot here counts as sent, except 1 screenshot ScreenTrail withheld and any you left out before it went",
            SentLine.Describe(sent, Session(Frame("f1"), Frame("f2") with { SensitiveContext = true }), published: false).Details[0]);
        Assert.StartsWith(
            "It may have been sent for drafting: the backend did not answer.",
            SentLine.Describe(sent with { Drafting = DraftingSent.Unanswered }, Session(), published: false).Details[0],
            StringComparison.Ordinal);
    }

    [Fact]
    public void ALaterChangeIsSaidToTakeNothingBackOnlyOnceSomethingWentOrMayHave()
    {
        var none = new SentReported { Hosts = new Dictionary<string, long>(), Unanswered = 0, ItemsMasked = 0, ScreenshotsPurged = 0 };
        var cloud = Session() with { Draft = Note(DraftSource.Cloud) };

        Assert.Null(SentLine.WentForDrafting(none, Session(), onItsWay: false));
        Assert.Equal(DraftingSent.Unanswered, SentLine.WentForDrafting(none, Session(), onItsWay: true));
        Assert.Equal(DraftingSent.Sent, SentLine.WentForDrafting(none with { Drafting = DraftingSent.Sent }, Session(), onItsWay: false));

        // Drafted before the row that records it, or with a log that cannot be read: the note proves it.
        Assert.Equal(DraftingSent.Sent, SentLine.WentForDrafting(null, cloud, onItsWay: false));
        Assert.Null(SentLine.WentForDrafting(none, Session() with { Draft = Note(DraftSource.Local) }, onItsWay: false));
        Assert.Null(SentLine.WentForDrafting(none, Session() with { LocalOnly = true }, onItsWay: true));

        Assert.Null(SentLine.AlreadySent(null));

        // With no word on whether it was a draft or a publish: a note written here, or a log that cannot be read.
        var bytes = none with { Hosts = new Dictionary<string, long> { ["host.example"] = 2048 } };
        var here = Session() with { Draft = Note(DraftSource.Local) };
        Assert.Equal(SentLine.Unclear, SentLine.WentForDrafting(bytes, here, onItsWay: false));
        Assert.Equal(SentLine.Unclear, SentLine.WentForDrafting(none with { Unanswered = 1 }, here, onItsWay: false));
        Assert.Equal(SentLine.Unclear, SentLine.WentForDrafting(null, Session(), onItsWay: false));
        Assert.Null(SentLine.WentForDrafting(bytes, here with { LocalOnly = true }, onItsWay: false));
        Assert.Equal(
            "Something from this session may already have left this PC. If this screenshot was in it then, it counts as sent. Your change is for this PC and the ticket.",
            SentLine.AlreadySent(SentLine.Unclear));

        // Whether this screenshot was in it is not known: it may have been left out then and put back since.
        Assert.Equal(
            "This session was already sent for drafting. If this screenshot was in it then, it counts as sent. Your change is for this PC and the ticket.",
            SentLine.AlreadySent(DraftingSent.Sent));
        Assert.Equal(
            "This session may already have been sent for drafting. If this screenshot was in it then, it counts as sent. Your change is for this PC and the ticket.",
            SentLine.AlreadySent(DraftingSent.Unanswered));
    }

    [Fact]
    public void ADraftIsOnlySaidToBeOutWhenNothingKeepsItHere()
    {
        var capture = new CaptureStateSnapshot { State = CaptureStates.DraftPending, SessionId = "s1" };

        Assert.True(SentLine.MayBeOut(capture, "s1"));
        Assert.True(SentLine.MayBeOut(null, "s1"));
        Assert.False(SentLine.MayBeOut(capture with { DraftsWait = DraftsWaitReasons.NotActivated }, "s1"));
        Assert.False(SentLine.MayBeOut(capture with { HeldSessionId = "s1", HeldMs = 1000 }, "s1"));
        Assert.False(SentLine.MayBeOut(Waiting("s1"), "s1"));
        Assert.True(SentLine.MayBeOut(Waiting("s2"), "s1"));
    }

    private static CaptureStateSnapshot Waiting(string id) => new() { State = CaptureStates.DraftPending, SessionId = id, WaitingForReview = [id] };

    private static ShellSnapshot Snapshot(CaptureStateSnapshot capture) => new(ServiceConnection.Connected, capture, ShellView.Review, Banner: null, Reviewing: capture.SessionId);

    private static SessionRow Row(bool waiting) => new() { Id = "s1", StartedAt = Now.AddHours(-1), DurationMs = 60_000, Status = "pending", Tool = "screenconnect", Frames = 3, FramesPurged = 0, WaitingForReview = waiting };

    private static Session Session(params Frame[] frames) => ReviewFixture.Session() with { Draft = null, Frames = frames };

    private static Frame Frame(string id) => new()
    {
        Id = id,
        TsMs = 1000,
        Trigger = FrameTrigger.Click,
        Image = $"frames/{id}.jpg",
        Width = 1600,
        Height = 900,
        RedactionPending = false,
        RedactedAt = DateTimeOffset.UnixEpoch,
        MaskedRegions = [],
        SensitiveContext = false,
        ExcludedByUser = false,
    };

    private static DraftNote Note(DraftSource source) => ReviewFixture.Draft() with { Source = source };
}
