using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Publish;

/// <summary>
/// Deletes the publish records past their <see cref="PublishRecords.KeptDays"/> days (ST-188): a few
/// minutes after the service starts, then once a day, for every tenant, so a tenant that publishes
/// nothing more has its old rows deleted too. A row past its age is not shown meanwhile. Several
/// instances may each run it: a row already gone is nothing to delete. A failure is logged and the next
/// day's run does the work.
/// </summary>
public sealed partial class PublishRecordSweep(IServiceScopeFactory scopes, TimeProvider time, ILogger<PublishRecordSweep> logger) : BackgroundService
{
    /// <summary>The first run, clear of everything else a start does.</summary>
    public static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = AfterStart;
        while (true)
        {
            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(false);
            wait = Every;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var removed = await PublishRecords.PruneAsync(scope.ServiceProvider.GetRequiredService<ScreenTrailContext>(), time.GetUtcNow(), stoppingToken).ConfigureAwait(false);
                if (removed > 0)
                {
                    Deleted(logger, removed, PublishRecords.KeptDays);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                NotDeleted(logger, e.GetType().Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Publish records: {Count} older than {Days} days deleted.")]
    private static partial void Deleted(ILogger logger, int count, int days);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publish records past their age were not deleted ({ExceptionType}). The next run is in a day.")]
    private static partial void NotDeleted(ILogger logger, string exceptionType);
}
