namespace ScreenTrail.Core.Outbox;

/// <summary>
/// When the outbox drains: every <paramref name="every"/>, and sooner when a hold ends or the technician
/// chose Send now (ST-173). Without it a draft held for 30 seconds went up to 30 seconds after its countdown.
/// </summary>
public sealed class OutboxPulse(TimeSpan every, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly SortedSet<DateTimeOffset> _wakes = [];
    private TaskCompletionSource _changed = New();

    /// <summary>Drain at <paramref name="at"/> as well. A moment already past means now.</summary>
    public void WakeAt(DateTimeOffset at)
    {
        lock (_gate)
        {
            _ = _wakes.Add(at);
            _changed.TrySetResult();
        }
    }

    public void WakeNow() => WakeAt(_time.GetUtcNow());

    /// <summary>Waits for the next turn. Always true: only cancellation ends the loop.</summary>
    public async Task<bool> NextAsync(CancellationToken ct = default)
    {
        var turn = _time.GetUtcNow() + every;
        while (true)
        {
            Task changed;
            TimeSpan wait;
            lock (_gate)
            {
                var now = _time.GetUtcNow();
                if (_wakes.RemoveWhere(at => at <= now) > 0 || now >= turn)
                {
                    return true;
                }

                // Capped by the ordinary period, so a clock set back cannot stop the queue.
                var until = _wakes.Count > 0 && _wakes.Min < turn ? _wakes.Min : turn;
                wait = until - now < every ? until - now : every;
                if (_changed.Task.IsCompleted)
                {
                    _changed = New();
                }

                changed = _changed.Task;
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var elapsed = Task.Delay(wait, _time, stop.Token);
            var first = await Task.WhenAny(elapsed, changed).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (first == elapsed && wait == every)
            {
                return true;
            }
        }
    }

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
