using ScreenTrail.Core.Outbox;
using ScreenTrail.Core.Sessions;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;
using ScreenTrail.Tests.History;

namespace ScreenTrail.Tests.Sessions;

/// <summary>
/// ST-174: a session whose draft failed can be sent again, or drafted on this PC. The real encrypted
/// store, machine and outbox, with a sender that fails until it is told not to.
/// </summary>
public sealed class RetryDraftTests : IAsyncDisposable
{
    private static readonly RemoteTool Rdp = new() { Kind = RemoteToolKind.Rdp };

    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
    private readonly ScriptedDrafter _drafter = new() { Outcome = DraftOutcome.Pending("queued") };
    private readonly List<string> _sent = [];
    private int _wokenNow;
    private MachineHarness _harness = null!;
    private Core.Outbox.Outbox _outbox = null!;
    private DraftCommands _commands = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AFailedDraftSentAgainRestsOnThatSessionAndIsSentOnceMore()
    {
        await StartAsync();
        var id = await FailedAsync();

        Assert.True((await RetryAsync(id)).Ok);

        Assert.Equal((CaptureStates.DraftPending, id, null), State());
        Assert.Equal(1, _wokenNow);
        Assert.True(await _outbox.DrainAsync(Ct));
        Assert.Equal([id, id], _sent);
    }

    [Fact]
    public async Task AnEarlierSessionCanBeSentAgainAndASecondFailureIsSaidLikeTheFirst()
    {
        await StartAsync();
        var first = await FailedAsync();
        var second = await FailedAsync();
        Assert.Equal(second, _harness.Machine.SessionId);

        Assert.True((await RetryAsync(first)).Ok);
        Assert.Equal((CaptureStates.DraftPending, first, null), State());

        Assert.True(await _harness.Machine.DraftSettledAsync(first, ready: false, "The provider did not answer.", Ct));
        Assert.Equal((CaptureStates.DraftFailed, first, "The provider did not answer."), State());
    }

    [Fact]
    public async Task OnlyAFailedDraftIsTriedAgain()
    {
        await StartAsync();
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var id = _harness.Machine.SessionId!;
        Assert.True(await _harness.Machine.StopAsync(Ct));

        Assert.Equal(SessionMachine.OnlyAFailedDraft, (await RetryAsync(id)).Error);
        Assert.Equal(SessionMachine.OnlyAFailedDraft, (await HereAsync(id)).Error);
        Assert.Equal(SessionMachine.OnlyAFailedDraft, (await RetryAsync("missing")).Error);
        Assert.Equal(0, _wokenNow);
    }

    [Fact]
    public async Task ASessionUnderWayIsNotDisturbedByARetryButANoteCanStillBeWrittenHere()
    {
        await StartAsync();
        var failed = await FailedAsync();
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var recording = _harness.Machine.SessionId;

        Assert.Equal(SessionMachine.RetryAfterThisSession, (await RetryAsync(failed)).Error);
        Assert.Equal(CaptureStates.DraftFailed, (await _harness.Store.GetSessionSummaryAsync(failed, Ct))!.State);

        Assert.True((await HereAsync(failed)).Ok);
        Assert.Equal((CaptureStates.Recording, recording, null), State());
        Assert.Equal(CaptureStates.DraftReady, (await _harness.Store.GetSessionSummaryAsync(failed, Ct))!.State);
    }

    [Fact]
    public async Task ANoteWrittenOnThisPcIsMarkedLocalAndSendsNothing()
    {
        await StartAsync();
        var id = await FailedAsync();

        Assert.True((await HereAsync(id)).Ok);

        Assert.Equal((CaptureStates.DraftReady, id, null), State());
        Assert.Equal(DraftSource.Local, (await _harness.Store.LoadSessionAsync(id, Ct))!.Draft!.Source);
        _time.Advance(TimeSpan.FromDays(1));
        Assert.False(await _outbox.DrainAsync(Ct));
        Assert.Equal([id], _sent);
    }

    [Fact]
    public async Task ASessionWhoseContentIsGoneIsRefusedInWords()
    {
        await StartAsync();
        var id = await FailedAsync();
        _ = await _harness.Store.PurgeRawDataAsync(id, Ct);

        Assert.Equal(SessionMachine.NothingLeftToDraft, (await RetryAsync(id)).Error);
        Assert.Equal(SessionMachine.NothingLeftToDraft, (await HereAsync(id)).Error);
    }

    [Fact]
    public async Task ARetryTheDrafterRefusesLeavesTheSessionFailedWithTheNewReason()
    {
        await StartAsync();
        var id = await FailedAsync();
        _drafter.Drafting = null;
        _drafter.Outcome = DraftOutcome.Failure("Not this time.");

        Assert.True((await RetryAsync(id)).Ok);

        Assert.Equal((CaptureStates.DraftFailed, id, "Not this time."), State());
        Assert.Equal("Not this time.", await _harness.Store.DraftFailureReasonAsync(id, Ct));
    }

    private (string State, string? Session, string? Reason) State() =>
        (_harness.Machine.Snapshot.State, _harness.Machine.Snapshot.SessionId, _harness.Machine.Snapshot.DraftFailureReason);

    private async Task<CommandResult> RetryAsync(string id) =>
        (await _commands.HandleAsync(new RetryDraftCommand { RequestId = 1, SessionId = id }, Ct))!;

    private async Task<CommandResult> HereAsync(string id) =>
        (await _commands.HandleAsync(new DraftHereCommand { RequestId = 1, SessionId = id }, Ct))!;

    private async Task StartAsync()
    {
        _harness = await MachineHarness.StartAsync(time: _time, drafter: _drafter);
        _outbox = new Core.Outbox.Outbox(
            _harness.Store,
            (item, _) =>
            {
                _sent.Add(item.SessionId);
                return Task.FromResult(SendOutcome.Failed("The backend refused this session."));
            },
            _time);
        _drafter.Drafting = id => _outbox.EnqueueAsync(new NewOutboxItem(id, OutboxKind.Draft, $"draft:{id}", "{}"), Ct);
        _commands = new DraftCommands(_harness.Machine, () => _wokenNow++);
    }

    private async Task<string> FailedAsync()
    {
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var id = _harness.Machine.SessionId!;
        Assert.True(await _harness.Machine.StopAsync(Ct));
        Assert.True(await _outbox.DrainAsync(Ct));
        Assert.True(await _harness.Machine.DraftSettledAsync(id, ready: false, "The backend refused this session.", Ct));
        return id;
    }

    public async ValueTask DisposeAsync()
    {
        if (_harness is not null)
        {
            await _harness.DisposeAsync();
        }
    }
}
