using System.Net;
using System.Text;
using ScreenTrail.Core.Capture;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Outbox;
using ScreenTrail.Core.Privacy;
using ScreenTrail.Core.Review;
using ScreenTrail.Core.Sessions;
using ScreenTrail.Core.Shell;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;
using ScreenTrail.Tests.History;
using ScreenTrail.Tests.Security;

namespace ScreenTrail.Tests.Sessions;

/// <summary>
/// ST-193: with the company's setting on, a finished session goes for drafting only once its technician has
/// reviewed it and sent it. The real encrypted store, machine, queue and sender, with a backend that counts
/// the requests that reach it: every test here ends on that count.
/// </summary>
public sealed class ReviewBeforeDraftingTests : IAsyncDisposable
{
    private static readonly RemoteTool Rdp = new() { Kind = RemoteToolKind.Rdp };
    private static readonly byte[] Picture = [0xFF, 0xD8, 0xFF, 0xE0];

    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
    private readonly ScriptedDrafter _drafter = new() { Outcome = DraftOutcome.Pending("queued") };
    private readonly Backend _backend = new();
    private readonly List<DateTimeOffset> _wakes = [];
    private readonly HttpClient _http;
    private Func<bool> _required = () => true;
    private Func<string?> _blocked = () => null;
    private readonly TimeSpan _wait = TimeSpan.FromSeconds(30);
    private string? _token = "token";
    private int _frames;
    private int _wokenNow;
    private MachineHarness _harness = null!;
    private Core.Outbox.Outbox _outbox = null!;
    private DraftCommands _commands = null!;

    public ReviewBeforeDraftingTests() => _http = new HttpClient(_backend) { BaseAddress = new Uri("https://api.example/") };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NothingIsSentHoweverLongItWaitsAndTheStateSaysIt()
    {
        await StartAsync();
        var id = await FinishedAsync();

        for (var day = 0; day < 6; day++)
        {
            _time.Advance(TimeSpan.FromDays(1));
            await DrainAsync();
        }

        Assert.Equal(0, _backend.Requests);
        var state = _harness.Machine.Snapshot;
        Assert.Equal((CaptureStates.DraftPending, null, true), (state.State, state.HeldMs, state.WaitsForReview(id)));
        Assert.Equal(default, await _outbox.WaitingAsync(Ct));

        // The queue itself never hands it out, so the sender's own check is a second one.
        Assert.Null(await _harness.Store.TakeDueAsync(_time.GetUtcNow().AddYears(1), Ct));
    }

    [Fact]
    public async Task TheTechnicianSendsItFromReviewAndItGoesAtOnce()
    {
        await StartAsync();
        var id = await FinishedAsync(frames: 2);
        _time.Advance(TimeSpan.FromDays(3));

        var sent = await SendAsync(id, "f1", "f2");

        Assert.True(sent.Ok, sent.Error);
        Assert.Equal(1, _wokenNow);
        Assert.False(_harness.Machine.Snapshot.WaitsForReview(id));
        await DrainAsync();
        Assert.Equal(1, _backend.Requests);
        Assert.Equal(CaptureStates.DraftReady, _harness.Machine.Snapshot.State);
    }

    [Fact]
    public async Task ASessionWithAScreenshotThatWasNotShownIsNotSentAndOneLeftOutIsNotAsked()
    {
        await StartAsync();
        var id = await FinishedAsync(frames: 2);

        var refused = await SendAsync(id, "f1");
        Assert.Equal((false, SessionMachine.ScreenshotsNotShown), (refused.Ok, refused.Error));
        await DrainAsync();
        Assert.Equal(0, _backend.Requests);

        await _harness.Store.SetFrameExcludedAsync("f2", true, Ct);
        Assert.True((await SendAsync(id, "f1")).Ok);
        await DrainAsync();
        Assert.Equal(1, _backend.Requests);
        Assert.Contains("\"f1\"", _backend.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"f2\"", _backend.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendNowDoesNotSendIt()
    {
        await StartAsync();
        var id = await FinishedAsync();

        var result = await _commands.HandleAsync(new SendHeldDraftCommand { RequestId = 1, SessionId = id }, Ct);

        Assert.Equal((false, DraftCommands.ReviewFirst), (result!.Ok, result.Error));
        await DrainAsync();
        Assert.Equal((0, 0), (_backend.Requests, _wokenNow));
    }

    [Fact]
    public async Task TurnedOnWhileASessionWaitsOutItsHoldItIsHeldAndSendNowIsTooLate()
    {
        _required = () => false;
        await StartAsync();
        var id = await FinishedAsync();
        Assert.Equal(id, _harness.Machine.Snapshot.HeldSessionId);

        _required = () => true;
        Assert.False((await _commands.HandleAsync(new SendHeldDraftCommand { RequestId = 1, SessionId = id }, Ct))!.Ok);
        await DrainAsync();
        Assert.Null(_harness.Machine.Snapshot.HeldSessionId);
        Assert.True(_harness.Machine.Snapshot.WaitsForReview(id));
        _time.Advance(TimeSpan.FromHours(1));
        await DrainAsync();
        Assert.Equal(0, _backend.Requests);
    }

    [Fact]
    public async Task TurnedOnWhileADraftIsTriedAgainTheNextTryIsHeldAndTheOnePressDiscardIsOver()
    {
        _required = () => false;
        await StartAsync();
        _backend.Answers = HttpStatusCode.ServiceUnavailable;
        var id = await FinishedAsync();
        _time.Advance(TimeSpan.FromSeconds(30));
        await DrainAsync();
        Assert.Equal(1, _backend.Requests);

        _required = () => true;
        _time.Advance(TimeSpan.FromHours(3));
        await DrainAsync();

        Assert.Equal(1, _backend.Requests);
        Assert.True(_harness.Machine.Snapshot.WaitsForReview(id));

        // Its request went once, so "nothing was sent" would be false.
        Assert.False((await _commands.HandleAsync(new DiscardHeldDraftCommand { RequestId = 1, SessionId = id }, Ct))!.Ok);
        Assert.Equal(DraftingSent.Sent, (await SentAsync(id)).Drafting);
    }

    [Fact]
    public async Task TurnedOffEveryWaitingSessionGoesAfterTheUsualWait()
    {
        await StartAsync();
        var first = await FinishedAsync();
        var second = await FinishedAsync();
        Assert.Equal([second, first], _harness.Machine.Snapshot.WaitingForReview!);
        _time.Advance(TimeSpan.FromDays(2));

        _required = () => false;
        Assert.False(await _outbox.DrainAsync(Ct));

        Assert.Equal([_time.GetUtcNow() + _wait], _wakes);
        Assert.Null(_harness.Machine.Snapshot.WaitingForReview);
        Assert.Equal(30_000, _harness.Machine.Snapshot.HeldMs);
        _time.Advance(TimeSpan.FromSeconds(29));
        await DrainAsync();
        Assert.Equal(0, _backend.Requests);
        _time.Advance(TimeSpan.FromSeconds(1));
        await DrainAsync();
        await DrainAsync();
        Assert.Equal(2, _backend.Requests);
    }

    [Fact]
    public async Task ASessionTheTechnicianSentStaysSentWhateverThePolicyDoesNext()
    {
        await StartAsync();
        _token = null;
        var id = await FinishedAsync();
        Assert.True((await SendAsync(id)).Ok);
        await DrainAsync();
        Assert.Equal(0, _backend.Requests);

        _required = () => false;
        await DrainAsync();
        _required = () => true;
        _token = "token";
        _time.Advance(TimeSpan.FromMinutes(10));
        await DrainAsync();

        Assert.Equal(1, _backend.Requests);
    }

    [Fact]
    public async Task ThePolicyThatArrivesWhileTheRequestIsBuiltHoldsIt()
    {
        // The queue saw no review asked for; the sender asks again, first and as the last thing before the request.
        await StartAsync();
        var item = new OutboxItem("o1", await FinishedAsync(), OutboxKind.Draft, "k", DraftReview.None, OutboxState.Pending, 0, _time.GetUtcNow(), _time.GetUtcNow(), null, null, null);
        var asked = 0;
        _required = () => ++asked > 1;

        var outcome = await Sender().SendAsync(item, Ct);

        Assert.Equal((2, 0), (asked, _backend.Requests));
        Assert.True(outcome.NothingSent);
        Assert.Equal(OutboxState.Pending, outcome.State);

        _required = () => true;
        Assert.True((await Sender().SendAsync(item with { Payload = DraftReview.Waiting }, Ct)).NothingSent);
        Assert.Equal(0, _backend.Requests);
        Assert.Equal(OutboxState.Done, (await Sender().SendAsync(item with { Payload = DraftReview.Done }, Ct)).State);
        Assert.Equal(1, _backend.Requests);
    }

    [Fact]
    public async Task ARestartHoldsEveryWaitingSessionAndTheTechnicianCanStillSendOrDiscard()
    {
        await StartAsync();
        var first = await FinishedAsync();
        var second = await FinishedAsync();

        // The next run over the same store: nothing recomputes what waits.
        await using var again = new SessionMachine(_harness.Store, new NoCaptureSources(), _drafter, time: _time, options: new SessionMachineOptions { EmptySessionMinimum = TimeSpan.Zero });
        _ = await again.RecoverAsync(Ct);
        var queue = Queue(again);
        _time.Advance(TimeSpan.FromDays(1));
        while (await queue.DrainAsync(Ct))
        {
        }

        Assert.Equal(0, _backend.Requests);
        Assert.Equal([second, first], again.Snapshot.WaitingForReview!);
        Assert.Null(await again.SendReviewedAsync(first, [], Ct));
        Assert.True(await queue.DrainAsync(Ct));
        Assert.Equal(1, _backend.Requests);
        Assert.True(await again.DiscardHeldAsync(second, Ct));
        Assert.Null(again.Snapshot.WaitingForReview);
        Assert.False(await queue.DrainAsync(Ct));
        Assert.Equal(1, _backend.Requests);
    }

    [Fact]
    public async Task ASessionRecoveredAfterACrashWaitsToo()
    {
        await StartAsync();
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var id = _harness.Machine.SessionId!;

        await using var again = new SessionMachine(_harness.Store, new NoCaptureSources(), _drafter, time: _time, options: new SessionMachineOptions { EmptySessionMinimum = TimeSpan.Zero });
        Assert.Equal(1, await again.RecoverAsync(Ct));
        _time.Advance(TimeSpan.FromDays(1));
        await DrainAsync();

        Assert.True(again.Snapshot.WaitsForReview(id));
        Assert.Equal(0, _backend.Requests);
    }

    [Fact]
    public async Task DiscardingAWaitingSessionSendsNothingAndTheOthersStillWait()
    {
        await StartAsync();
        var first = await FinishedAsync();
        var second = await FinishedAsync();

        Assert.True((await _commands.HandleAsync(new DiscardHeldDraftCommand { RequestId = 1, SessionId = first }, Ct))!.Ok);

        Assert.Equal([second], _harness.Machine.Snapshot.WaitingForReview!);
        Assert.True((await _harness.Machine.DiscardSessionsAsync([second], Ct)).Done);
        Assert.Null(_harness.Machine.Snapshot.WaitingForReview);
        _required = () => false;
        _time.Advance(TimeSpan.FromDays(1));
        await DrainAsync();
        Assert.Equal(0, _backend.Requests);
    }

    [Fact]
    public async Task SendingOneWhileAnotherIsRecordedLeavesTheRecordingAsItIs()
    {
        await StartAsync();
        var first = await FinishedAsync();
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var second = _harness.Machine.SessionId;

        Assert.True((await SendAsync(first)).Ok);
        await DrainAsync();

        Assert.Equal((CaptureStates.Recording, second), (_harness.Machine.Snapshot.State, _harness.Machine.Snapshot.SessionId));
        Assert.Equal(1, _backend.Requests);
    }

    [Fact]
    public async Task AnOlderWaitingSessionThatIsSentIsTheOneTheStateFollows()
    {
        await StartAsync();
        var first = await FinishedAsync();
        var second = await FinishedAsync();

        Assert.True((await SendAsync(first)).Ok);

        Assert.Equal((CaptureStates.DraftPending, first), (_harness.Machine.Snapshot.State, _harness.Machine.Snapshot.SessionId));
        await DrainAsync();
        Assert.Equal((CaptureStates.DraftReady, first), (_harness.Machine.Snapshot.State, _harness.Machine.Snapshot.SessionId));
        Assert.True(_harness.Machine.Snapshot.WaitsForReview(second));
    }

    [Fact]
    public async Task ASecondSendAndASessionThatNeverWaitedAreRefused()
    {
        await StartAsync();
        var id = await FinishedAsync();
        Assert.True((await SendAsync(id)).Ok);

        Assert.Equal(SessionMachine.NotWaitingForReview, (await SendAsync(id)).Error);
        Assert.Equal(SessionMachine.NotWaitingForReview, (await SendAsync("nope")).Error);
        await DrainAsync();
        Assert.Equal(1, _backend.Requests);
    }

    [Fact]
    public async Task RetentionTakesAWaitingSessionAsItTakesAnyQueuedOneAndSaysSo()
    {
        await StartAsync();
        var older = await FinishedAsync();
        var last = await FinishedAsync();

        _ = await _harness.Store.PurgeRawDataAsync(older, Ct);
        Assert.False(await _harness.Machine.RawDataPurgedAsync(older, Ct));
        await _harness.Machine.CountsTelling;
        Assert.Equal([last], _harness.Machine.Snapshot.WaitingForReview!);
        Assert.Equal(SessionMachine.PurgedBeforeDraftedReason, await _harness.Store.DraftFailureReasonAsync(older, Ct));
        Assert.Equal(CaptureStates.DraftFailed, (await _harness.Store.GetSessionSummaryAsync(older, Ct))!.State);

        _ = await _harness.Store.PurgeRawDataAsync(last, Ct);
        Assert.True(await _harness.Machine.RawDataPurgedAsync(last, Ct));
        Assert.Null(_harness.Machine.Snapshot.WaitingForReview);
        Assert.False((await SendAsync(last)).Ok);
        Assert.Equal(0, _backend.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TryingAFailedDraftAgainAsksForAReviewUnlessItHadOne(bool reviewed)
    {
        _required = () => reviewed;
        await StartAsync();
        _backend.Answers = HttpStatusCode.BadRequest;
        var id = await FinishedAsync();
        if (reviewed)
        {
            Assert.True((await SendAsync(id)).Ok);
        }

        _time.Advance(TimeSpan.FromMinutes(1));
        await DrainAsync();
        Assert.Equal(CaptureStates.DraftFailed, _harness.Machine.Snapshot.State);
        _required = () => true;
        _backend.Answers = HttpStatusCode.OK;

        Assert.True((await _commands.HandleAsync(new RetryDraftCommand { RequestId = 1, SessionId = id }, Ct))!.Ok);
        _time.Advance(_wait);
        await DrainAsync();

        Assert.Equal(!reviewed, _harness.Machine.Snapshot.WaitsForReview(id));
        Assert.Equal(reviewed ? 2 : 1, _backend.Requests);
    }

    [Fact]
    public async Task ReviewIsToldTheSessionWaitsAndAfterwardsThatItWasSent()
    {
        await StartAsync();
        var id = await FinishedAsync(frames: 1);
        var review = new ReviewCommands(_harness.Store, new NoMasker());

        var waiting = Assert.IsType<SessionLoaded>(await review.ReplyToAsync(new GetSessionCommand { RequestId = 1, SessionId = id }, Ct));
        Assert.Equal((true, true, null), (waiting.ReviewFirst, waiting.DraftPending, waiting.Sent!.Drafting));

        Assert.True((await SendAsync(id, "f1")).Ok);
        await DrainAsync();
        var sent = Assert.IsType<SessionLoaded>(await review.ReplyToAsync(new GetSessionCommand { RequestId = 2, SessionId = id }, Ct));
        Assert.Equal((false, DraftingSent.Sent), (sent.ReviewFirst, sent.Sent!.Drafting));
        var row = Assert.Single(await _harness.Store.GetAuditRecordsAsync(id, Ct), r => r.Type == "session_sent_for_drafting");
        Assert.Equal((1L, "answered"), (row.Count, row.Detail));
    }

    [Fact]
    public async Task ARequestWithNoAnswerMayHaveBeenSentAndOneThatNeverLeftWasNot()
    {
        _required = () => false;
        await StartAsync();
        var id = await FinishedAsync();
        _time.Advance(TimeSpan.FromSeconds(30));
        _backend.Throws = new HttpRequestException(HttpRequestError.ConnectionError);
        await DrainAsync();
        Assert.Null((await SentAsync(id)).Drafting);

        _backend.Throws = new HttpRequestException(HttpRequestError.ResponseEnded);
        _time.Advance(TimeSpan.FromHours(1));
        await DrainAsync();
        Assert.Equal(DraftingSent.Unanswered, (await SentAsync(id)).Drafting);
    }

    [Fact]
    public async Task ASessionDraftedOnThisPcHasNothingToReviewFirst()
    {
        // INV-8: local-only, and no backend, never queue anything.
        await StartAsync();
        _drafter.Drafting = null;
        _drafter.Outcome = DraftOutcome.Failure("drafted here in the product");
        _ = await FinishedAsync();

        Assert.Null(_harness.Machine.Snapshot.WaitingForReview);
    }

    [Fact]
    public async Task AnEarlierVersionsQueueOpensAndIsHeld()
    {
        // Every draft it queued has the empty payload.
        _required = () => false;
        await StartAsync();
        var id = await FinishedAsync();
        _required = () => true;
        _time.Advance(TimeSpan.FromHours(1));

        await DrainAsync();

        Assert.True(_harness.Machine.Snapshot.WaitsForReview(id));
        Assert.Equal(0, _backend.Requests);
    }

    [Fact]
    public async Task AnotherSessionsFailedDraftIsTriedAgainWhileOneWaits()
    {
        await StartAsync();
        var failed = await FailedAsync();
        var waiting = await FinishedAsync();
        _time.Advance(TimeSpan.FromDays(2));
        await DrainAsync();
        Assert.Equal((CaptureStates.DraftPending, waiting), (_harness.Machine.Snapshot.State, _harness.Machine.Snapshot.SessionId));

        var again = await _commands.HandleAsync(new RetryDraftCommand { RequestId = 1, SessionId = failed }, Ct);

        // It never had a review, so it waits for one too, and the state rests on it.
        Assert.Null(again!.Error);
        Assert.Equal(failed, _harness.Machine.Snapshot.SessionId);
        Assert.Equal([failed, waiting], _harness.Machine.Snapshot.WaitingForReview!);
        await DrainAsync();
        Assert.Equal(0, _backend.Requests);

        // Sent, it is being drafted, and that is a reason to wait.
        Assert.True((await SendAsync(failed)).Ok);
        Assert.True(await SetFailedAsync(waiting));
        Assert.Equal(SessionMachine.RetryAfterThisSession, await _harness.Machine.DraftFailedAgainAsync(waiting, here: false, Ct));
    }

    [Fact]
    public async Task WhileOneWaitsEveryOtherWayOnIsOpen()
    {
        // It can wait for days, so nothing may take it for a session under way.
        await StartAsync();
        var waiting = await FinishedAsync();
        var machine = _harness.Machine;

        Assert.Null(HandStart.Before(held: false, machine.State));
        Assert.True(Core.Update.UpdateService.SessionOver(machine.Snapshot.State));
        Assert.False(Core.Speech.MicrophoneMeter.HeldBy(machine.State));
        Assert.False(Core.Settings.PolicyApplier.SessionRunning(machine.State));
        using (var install = await machine.HoldStartsAsync(Ct))
        {
            Assert.NotNull(install);
        }

        var next = await FinishedAsync();
        Assert.Equal([next, waiting], machine.Snapshot.WaitingForReview!);
        Assert.True(await machine.DiscardAsync(Ct));
        Assert.Equal([waiting], machine.Snapshot.WaitingForReview!);
        Assert.Equal(0, _backend.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.BadRequest, true)]
    public async Task TheOpenPaneIsReadAgainWhenItsNoteArrivesOrFailsWhileAnotherIsRecorded(HttpStatusCode answer, bool away)
    {
        await StartAsync();
        var id = await FinishedAsync(frames: 1);
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var (state, panes, steps) = (new ShellState(), new ShellPanes(), new List<PaneStep>());
        state.Changed += snapshot => steps.Add(panes.Next(snapshot));
        state.Connected(_harness.Machine.Snapshot);
        state.OpenSession(id);
        Assert.True((await SendAsync(id, "f1")).Ok);
        state.Observe(_harness.Machine.Snapshot);
        Assert.Equal(new PaneStep(PaneAction.LoadReview, id), steps[^1]);
        if (away)
        {
            state.Navigate(ShellView.History);
        }

        steps.Clear();
        _backend.Answers = answer;
        await DrainAsync();
        state.Observe(_harness.Machine.Snapshot);
        if (away)
        {
            state.OpenSession(id);
        }

        Assert.Equal(1, _backend.Requests);
        Assert.Equal(CaptureStates.Recording, _harness.Machine.Snapshot.State);
        Assert.Equal(new PaneStep(PaneAction.LoadReview, id), steps[^1]);

        // Once: what follows changes nothing about it.
        state.Observe(_harness.Machine.Snapshot);
        Assert.Equal(PaneAction.None, steps[^1].Action);
    }

    [Fact]
    public async Task ARequestFromBeforeTheRowThatRecordsItIsNotSaidToBeUnsent()
    {
        await StartAsync();
        var id = await FinishedAsync();
        var session = (await _harness.Store.LoadSessionAsync(id, Ct))!;
        Assert.Null(SentLine.WentForDrafting(await SentAsync(id), session, onItsWay: false));

        // What an earlier version wrote for a draft request: the host and the bytes, nothing else.
        await _harness.Store.RecordAsync(AuditTypes.SendUnanswered, id, 2048, "api.example", Ct);
        Assert.Equal(DraftingSent.Unanswered, SentLine.WentForDrafting(await SentAsync(id), session, onItsWay: false));
        await _harness.Store.RecordAsync(AuditTypes.BundleSent, id, 2048, "api.example", Ct);
        Assert.Equal(DraftingSent.Sent, SentLine.WentForDrafting(await SentAsync(id), session, onItsWay: false));
    }

    [Fact]
    public async Task UnderLocalOnlyNothingWaitsForASendThatCannotHappen()
    {
        await StartAsync();
        var first = await FinishedAsync();
        var second = await FinishedAsync();

        _blocked = () => LocalOnly;
        await DrainAsync();

        Assert.Null(_harness.Machine.Snapshot.WaitingForReview);
        Assert.Equal((CaptureStates.DraftFailed, LocalOnly), (_harness.Machine.Snapshot.State, _harness.Machine.Snapshot.DraftFailureReason));
        foreach (var id in new[] { first, second })
        {
            Assert.Equal(CaptureStates.DraftFailed, (await _harness.Store.GetSessionSummaryAsync(id, Ct))!.State);
            Assert.Equal(LocalOnly, await _harness.Store.DraftFailureReasonAsync(id, Ct));
        }

        // The two ways on of any failed draft: here, or once sending is possible again, after a review.
        Assert.True((await _commands.HandleAsync(new DraftHereCommand { RequestId = 1, SessionId = first }, Ct))!.Ok);
        _blocked = () => null;
        await DrainAsync();
        _time.Advance(TimeSpan.FromDays(2));
        await DrainAsync();
        Assert.Equal(0, _backend.Requests);
        Assert.True((await _commands.HandleAsync(new RetryDraftCommand { RequestId = 2, SessionId = second }, Ct))!.Ok);
        _time.Advance(TimeSpan.FromDays(2));
        await DrainAsync();
        Assert.True(_harness.Machine.Snapshot.WaitsForReview(second));
        Assert.Equal(0, _backend.Requests);
    }

    [Fact]
    public async Task LocalOnlyOffOnAndOffAgainWithinOneTurnSendsNothingUnreviewed()
    {
        await StartAsync();
        var id = await FinishedAsync();

        // Asked in the middle of each turn it answers differently, whichever way round.
        foreach (var first in new[] { false, true })
        {
            var on = first;
            _blocked = () => (on = !on) ? LocalOnly : null;
            for (var turn = 0; turn < 6; turn++)
            {
                _time.Advance(TimeSpan.FromHours(1));
                _ = await _outbox.DrainAsync(Ct);
            }

            Assert.Equal(0, _backend.Requests);
        }

        // On and off again between two turns: the queue never saw it, and the session still waits.
        _blocked = () => null;
        var other = await FinishedAsync();
        _blocked = () => LocalOnly;
        _blocked = () => null;
        _time.Advance(TimeSpan.FromDays(1));
        await DrainAsync();
        Assert.True(_harness.Machine.Snapshot.WaitsForReview(other));
        Assert.False(_harness.Machine.Snapshot.WaitsForReview(id));
        Assert.Equal(0, _backend.Requests);
    }

    [Fact]
    public async Task ASentSessionAndOneWithNoReviewAskedForAreLeftToTheSender()
    {
        await StartAsync();
        var id = await FinishedAsync();
        Assert.True((await SendAsync(id)).Ok);
        _blocked = () => LocalOnly;

        // The guard on the client refuses it in the service; here the request shows whose it was.
        await DrainAsync();

        Assert.Equal(1, _backend.Requests);
    }

    [Fact]
    public async Task ASessionTooLargeToOpenSaysWhatCanBeDone()
    {
        await StartAsync();
        var id = await FinishedAsync();
        for (var i = 0; i < 40; i++)
        {
            await _harness.Store.AppendTranscriptAsync(id, new TranscriptSegment { Id = $"t{i}", TsMs = i * 1000, EndMs = (i * 1000) + 500, Speaker = Speaker.Tech, Text = new string('a', 30_000) }, Ct);
        }

        var review = new ReviewCommands(_harness.Store, new NoMasker());
        var get = new GetSessionCommand { RequestId = 1, SessionId = id };
        Assert.Null(await review.ReplyToAsync(get, Ct));
        Assert.Equal(
            "This session is too large to open here, so it cannot be reviewed and sent for drafting. You can discard it in All sessions. Until then it stays on this PC for as long as sessions are kept.",
            (await review.HandleAsync(get, Ct))!.Error);

        // What the words offer works, and what they do not offer is refused.
        Assert.False((await _commands.HandleAsync(new DraftHereCommand { RequestId = 2, SessionId = id }, Ct))!.Ok);
        Assert.True((await _harness.Machine.DiscardSessionsAsync([id], Ct)).Done);
        Assert.Null(_harness.Machine.Snapshot.WaitingForReview);
    }

    [Fact]
    public void TheServiceAsksThePolicyWhereItQueuesWhereItSendsAndAtSendNow()
    {
        // INV-11. The service does not run on this machine, and with one of these gone the setting would be
        // shown in the web admin and followed by nothing.
        var host = File.ReadAllText(ClientSources.Of("ScreenTrail.Service").Single(f => Path.GetFileName(f) == "CaptureHost.cs"));

        Assert.Contains("outbox.Review = new Core.Outbox.ReviewRule(\n            () => policySync.ReviewRequired,", host.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("() => backend is null ? BundlingDrafter.NoProviderReason\n                : egressPolicy.Decide(EgressPurpose.Summarisation, backend) is { Allowed: false } refused ? refused.Reason", host.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal(2, host.Split("reviewRequired: () => policySync.ReviewRequired)").Length - 1);
        Assert.Contains("policySync.Changed += _ => pulse.WakeNow();", host, StringComparison.Ordinal);
        Assert.Contains("device: () => device.DeviceId);", host, StringComparison.Ordinal);
        Assert.Contains("DrainOutboxAsync(outbox, pulse, backend is null ? Task.CompletedTask : policyFetched.Task,", host, StringComparison.Ordinal);
    }

    private const string LocalOnly = "Local-only mode is on, so nothing is sent for drafting.";

    private async Task<string> FailedAsync()
    {
        _drafter.Outcome = DraftOutcome.Failure("no");
        var drafting = _drafter.Drafting;
        _drafter.Drafting = null;
        var id = await FinishedAsync();
        Assert.Equal(CaptureStates.DraftFailed, _harness.Machine.Snapshot.State);
        (_drafter.Outcome, _drafter.Drafting) = (DraftOutcome.Pending("queued"), drafting);
        return id;
    }

    private Task<bool> SetFailedAsync(string id) =>
        _harness.Store.SetSessionStateIfAsync(id, CaptureStates.DraftPending, CaptureStates.DraftFailed, "no", Ct);

    private async Task DrainAsync()
    {
        while (await _outbox.DrainAsync(Ct))
        {
        }

        await _harness.Machine.CountsTelling;
    }

    private async Task<CommandResult> SendAsync(string id, params string[] shown) =>
        (await _commands.HandleAsync(new SendForDraftingCommand { RequestId = 1, SessionId = id, FrameIds = shown }, Ct))!;

    private async Task<SentReported> SentAsync(string id) => SentLine.From(await _harness.Store.GetAuditRecordsAsync(id, Ct), id);

    private DraftSender Sender() => new(_http, _harness.Store, () => _token, time: _time, reviewRequired: () => _required());

    private Core.Outbox.Outbox Queue(SessionMachine machine) => new(_harness.Store, (item, ct) => Sender().SendAsync(item, ct), _time)
    {
        Held = _wakes.Add,
        Settled = DraftSettling.Listener(machine),
        Review = new ReviewRule(() => _required(), () => _wait, machine.ReviewChangedAsync, () => _blocked()),
    };

    private async Task StartAsync()
    {
        _harness = await MachineHarness.StartAsync(time: _time, drafter: _drafter);
        _outbox = Queue(_harness.Machine);
        _drafter.Drafting = id => _outbox.EnqueueAsync(new NewOutboxItem(id, OutboxKind.Draft, $"draft:{id}", "{}") { Hold = _wait }, Ct);
        _commands = new DraftCommands(_harness.Machine, () => _wokenNow++, () => _required());
    }

    private async Task<string> FinishedAsync(int frames = 0)
    {
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var id = _harness.Machine.SessionId!;
        for (var i = 0; i < frames; i++)
        {
            Assert.True(await _harness.Store.SaveRedactedFrameAsync(id, new StagedFrame($"f{++_frames}", 1_000 * _frames, FrameTrigger.Click, 1920, 1080, null, new byte[] { 1 }), new RedactionOutcome(Picture, "text", [], SensitiveContext: false, _time.GetUtcNow()), Ct));
        }

        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.True(await _harness.Machine.StopAsync(Ct));
        return id;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        _backend.Dispose();
        if (_harness is not null)
        {
            await _harness.DisposeAsync();
        }
    }

    private sealed class NoMasker : IFrameMasker
    {
        public MaskedImage Mask(ReadOnlyMemory<byte> image, IReadOnlyList<MaskedRegion> regions, int maxEdge) => throw new NotSupportedException();
    }

    private sealed class Backend : HttpMessageHandler
    {
        public HttpStatusCode Answers { get; set; } = HttpStatusCode.OK;

        public Exception? Throws { get; set; }

        public int Requests { get; private set; }

        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Throws is { } error)
            {
                throw error;
            }

            Requests++;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Answers)
            {
                Content = new StringContent(
                    Answers != HttpStatusCode.OK ? """{"status":"no","reason":"Not now."}""" : """
                    {"status":"ok","draft":{"problem":"Nothing printed.","steps":[],"result":"It prints.",
                     "follow_ups":[],"suggested_title":"Printer offline","suggested_time_minutes":10,
                     "kb_candidate":false,"kb_reason":"n","source":"cloud","prompt_version":"note_v2"}}
                    """,
                    Encoding.UTF8,
                    "application/json"),
            };
        }
    }
}
