using ScreenTrail.Core.Capture;
using ScreenTrail.Core.Outbox;
using ScreenTrail.Core.Sessions;
using ScreenTrail.Core.Settings;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;
using ScreenTrail.Shared.Settings;
using ScreenTrail.Tests.History;

namespace ScreenTrail.Tests.Sessions;

/// <summary>
/// ST-173: a finished session's draft waits 30 seconds before it is sent, and can be thrown away in that
/// time with nothing having left the PC. The real encrypted store, the real machine and the real outbox,
/// with a sender that records what it was given.
/// </summary>
public sealed class HeldDraftTests : IAsyncDisposable
{
    private static readonly RemoteTool Rdp = new() { Kind = RemoteToolKind.Rdp };

    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
    private readonly ScriptedDrafter _drafter = new() { Outcome = DraftOutcome.Pending("queued") };
    private readonly List<string> _sent = [];
    private readonly List<DateTimeOffset> _wakes = [];
    private int _wokenNow;
    private MachineHarness _harness = null!;
    private Core.Outbox.Outbox _outbox = null!;
    private HeldDraftCommands _commands = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NothingIsSentUntilTheHoldEndsAndTheStateCountsDown()
    {
        await StartAsync();
        var id = await FinishedAsync();

        Assert.Equal((CaptureStates.DraftPending, id, 30_000L), Held());
        Assert.Equal([_time.GetUtcNow() + TimeSpan.FromSeconds(30)], _wakes);
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal((CaptureStates.DraftPending, id, 1_000L), Held());
        Assert.False(await _outbox.DrainAsync(Ct));
        Assert.Empty(_sent);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((CaptureStates.DraftPending, null, null), Held());
        Assert.True(await _outbox.DrainAsync(Ct));
        Assert.Equal([id], _sent);
    }

    [Fact]
    public async Task DiscardDuringTheHoldDeletesTheSessionAndNoRequestIsEverMade()
    {
        await StartAsync();
        var id = await FinishedAsync();

        Assert.True((await DiscardAsync(id)).Ok);

        Assert.Equal((CaptureStates.Idle, null, null), Held());
        Assert.Null(await _harness.Store.LoadSessionAsync(id, Ct));
        var row = Assert.Single(await _harness.Store.GetAuditRecordsAsync(id, Ct), r => r.Type == AuditTypes.SessionDiscarded);
        Assert.Null(row.Detail);
        _time.Advance(TimeSpan.FromDays(2));
        Assert.False(await _outbox.DrainAsync(Ct));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendNowSendsAtOnce()
    {
        await StartAsync();
        var id = await FinishedAsync();

        var result = await _commands.HandleAsync(new SendHeldDraftCommand { RequestId = 1, SessionId = id }, Ct);

        Assert.True(result!.Ok);
        Assert.Equal(1, _wokenNow);
        Assert.Null(_harness.Machine.Snapshot.HeldMs);
        Assert.True(await _outbox.DrainAsync(Ct));
        Assert.Equal([id], _sent);
    }

    [Fact]
    public async Task OnceTheHoldHasEndedNeitherButtonDoesAnything()
    {
        // The draft may be on its way, so the one-press discard is over: Review's asks for the typed word.
        await StartAsync();
        var id = await FinishedAsync();
        _time.Advance(TimeSpan.FromSeconds(30));

        var discard = await DiscardAsync(id);
        var send = await _commands.HandleAsync(new SendHeldDraftCommand { RequestId = 1, SessionId = id }, Ct);

        Assert.Equal((false, HeldDraftCommands.TooLateToDiscard), (discard.Ok, discard.Error));
        Assert.Equal((false, HeldDraftCommands.TooLateToSend), (send!.Ok, send.Error));
        Assert.NotNull(await _harness.Store.LoadSessionAsync(id, Ct));
        Assert.Equal(0, _wokenNow);
    }

    [Fact]
    public async Task ADraftWaitingToBeTriedAgainIsNotAHeldOne()
    {
        // Its request has gone once, so "nothing has been sent" would be false.
        await StartAsync(_ => SendOutcome.Retry("The backend did not answer."));
        var id = await FinishedAsync();
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(await _outbox.DrainAsync(Ct));

        Assert.Null(await _harness.Store.GetHeldDraftAsync(_time.GetUtcNow(), Ct));
        Assert.False((await DiscardAsync(id)).Ok);
    }

    [Fact]
    public async Task ARestartDuringTheHoldNeitherShortensNorLosesIt()
    {
        await StartAsync();
        var id = await FinishedAsync();
        _time.Advance(TimeSpan.FromSeconds(10));

        await using var again = new SessionMachine(_harness.Store, new NoCaptureSources(), _drafter, time: _time, options: new SessionMachineOptions { EmptySessionMinimum = TimeSpan.Zero });
        await again.RecoverAsync(Ct);

        Assert.Equal((CaptureStates.DraftPending, id, 20_000L), (again.Snapshot.State, again.Snapshot.HeldSessionId, again.Snapshot.HeldMs));
        Assert.False(await _outbox.DrainAsync(Ct));
        Assert.True(await again.DiscardHeldAsync(id, Ct));
        Assert.Null(await _harness.Store.LoadSessionAsync(id, Ct));
    }

    [Fact]
    public async Task ANewSessionDuringTheHoldIsWhatTheStateSaysAndTheHeldOneCanStillGo()
    {
        await StartAsync();
        var first = await FinishedAsync();
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var second = _harness.Machine.SessionId;

        Assert.Equal((CaptureStates.Recording, first, 30_000L), Held());
        Assert.True((await DiscardAsync(first)).Ok);

        Assert.Equal((CaptureStates.Recording, null, null), Held());
        Assert.Equal(second, _harness.Machine.SessionId);
        Assert.Equal(SessionStateNames.Discarded, (await _harness.Store.GetSessionSummaryAsync(first, Ct))!.State);
        Assert.Empty((await _harness.Store.LoadSessionAsync(first, Ct))!.Events);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(await _outbox.DrainAsync(Ct));
    }

    [Fact]
    public async Task WithNoHoldTheDraftGoesAtOnce()
    {
        await StartAsync(hold: TimeSpan.Zero);
        var id = await FinishedAsync();

        Assert.Null(_harness.Machine.Snapshot.HeldMs);
        Assert.Empty(_wakes);
        Assert.True(await _outbox.DrainAsync(Ct));
        Assert.Equal([id], _sent);
    }

    [Fact]
    public async Task ASessionDraftedOnThisPcIsNotHeld()
    {
        // INV-8: a local-only session is never queued, so there is nothing to hold and no countdown.
        await StartAsync();
        _drafter.Drafting = null;
        _drafter.Outcome = DraftOutcome.Failure("drafted here in the product");
        _ = await FinishedAsync();

        Assert.Null(_harness.Machine.Snapshot.HeldSessionId);
        Assert.Null(_harness.Machine.Snapshot.HeldMs);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(120, true)]
    [InlineData(121, false)]
    public void TheLengthIsBetweenNothingAndTwoMinutes(int seconds, bool allowed) =>
        Assert.Equal(allowed, new ClientSettings { SendHoldSeconds = seconds }.Problems().Count == 0);

    [Fact]
    public void ADamagedSettingsFileNeverShortensTheHoldAndAShorterOneIsConfirmed()
    {
        Assert.Equal(30, new ClientSettings().SendHoldSeconds);
        Assert.Equal(30, ClientSettingsRules.Strictest(new ClientSettings { SendHoldSeconds = 0 }, null).SendHoldSeconds);
        Assert.Equal(90, ClientSettingsRules.Strictest(new ClientSettings { SendHoldSeconds = 500 }, new ClientSettings { SendHoldSeconds = 90 }).SendHoldSeconds);
        Assert.True(ClientSettingsRules.NeedsConfirmation(new ClientSettings(), new ClientSettings { SendHoldSeconds = 0 }));
        Assert.False(ClientSettingsRules.NeedsConfirmation(new ClientSettings(), new ClientSettings { SendHoldSeconds = 60 }));
    }

    private (string State, string? Held, long? Ms) Held() =>
        (_harness.Machine.Snapshot.State, _harness.Machine.Snapshot.HeldSessionId, _harness.Machine.Snapshot.HeldMs);

    private async Task<CommandResult> DiscardAsync(string id) =>
        (await _commands.HandleAsync(new DiscardHeldDraftCommand { RequestId = 1, SessionId = id }, Ct))!;

    private async Task StartAsync(Func<OutboxItem, SendOutcome>? send = null, TimeSpan? hold = null)
    {
        _harness = await MachineHarness.StartAsync(time: _time, drafter: _drafter);
        _outbox = new Core.Outbox.Outbox(
            _harness.Store,
            (item, _) =>
            {
                _sent.Add(item.SessionId);
                return Task.FromResult(send?.Invoke(item) ?? SendOutcome.Done(null));
            },
            _time)
        {
            Held = _wakes.Add,
        };
        _drafter.Drafting = id => _outbox.EnqueueAsync(new NewOutboxItem(id, OutboxKind.Draft, $"draft:{id}", "{}") { Hold = hold ?? TimeSpan.FromSeconds(30) }, Ct);
        _commands = new HeldDraftCommands(_harness.Machine, () => _wokenNow++);
    }

    private async Task<string> FinishedAsync()
    {
        Assert.True(await _harness.Machine.StartAsync(Rdp, ct: Ct));
        var id = _harness.Machine.SessionId!;
        Assert.True(await _harness.Machine.StopAsync(Ct));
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
