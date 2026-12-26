using ScreenTrail.Core.Outbox;

namespace ScreenTrail.Tests.Outbox;

/// <summary>ST-173: the outbox drains every 30 seconds, and at the moment a hold ends or Send now is pressed.</summary>
public sealed class OutboxPulseTests
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly TickingTime _time = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task ItTurnsOnItsPeriod()
    {
        var turn = new OutboxPulse(Every, _time).NextAsync(TestContext.Current.CancellationToken);

        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(turn.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await turn.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ItTurnsWhenAHoldEndsThoughItWasAlreadyWaiting()
    {
        var pulse = new OutboxPulse(Every, _time);
        pulse.WakeAt(_time.GetUtcNow() + TimeSpan.FromSeconds(12));
        var turn = pulse.NextAsync(TestContext.Current.CancellationToken);

        _time.Advance(TimeSpan.FromSeconds(11));
        Assert.False(turn.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await turn.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendNowEndsAWaitUnderWay()
    {
        var pulse = new OutboxPulse(Every, _time);
        var turn = pulse.NextAsync(TestContext.Current.CancellationToken);
        Assert.False(turn.IsCompleted);

        pulse.WakeNow();

        Assert.True(await turn.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CancellationEndsIt()
    {
        using var stop = new CancellationTokenSource();
        var turn = new OutboxPulse(Every, _time).NextAsync(stop.Token);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn);
    }
}
