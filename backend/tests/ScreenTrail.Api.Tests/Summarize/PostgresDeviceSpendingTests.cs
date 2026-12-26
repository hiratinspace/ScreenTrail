using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Providers;
using ScreenTrail.Api.Summarize;
using ScreenTrail.Api.Tests.Tenancy;

namespace ScreenTrail.Api.Tests.Summarize;

/// <summary>
/// What a device has spent, on a real Postgres (ST-189): the sum by device, and first drafts that arrive
/// together after a restart. Skips without <see cref="PostgresApiFixture.Variable"/>; fails on CI without it.
/// </summary>
public sealed class PostgresDeviceSpendingTests(PostgresApiFixture api) : IClassFixture<PostgresApiFixture>
{
    private static readonly SummarizationOptions Options = new() { ApiKey = "test-key", DailyCostCapUsd = 2m, MaxSessionCostUsd = 0.10m };

    [Fact]
    public async Task ADevicesSpendingIsItsOwnRowsOfTheDay()
    {
        api.RequirePostgres();
        var mine = await api.SeedTechnicianAsync();
        var other = await api.SeedTechnicianAsync();
        var midnight = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
        _ = await SeedAsync(
            (mine.TenantId, mine.DeviceId, 0.01m, midnight),
            (mine.TenantId, mine.DeviceId, 0.02m, midnight.AddHours(1)),
            (mine.TenantId, mine.DeviceId, 0.40m, midnight.AddSeconds(-1)),
            (mine.TenantId, null, 0.80m, midnight.AddHours(1)),
            (other.TenantId, other.DeviceId, 1.60m, midnight.AddHours(1)));

        var spent = await api.UseAsync(db => Ledger(db).SpentByDeviceAsync(mine.TenantId, mine.DeviceId, midnight, TestContext.Current.CancellationToken));
        var crossed = await api.UseAsync(db => Ledger(db).SpentByDeviceAsync(other.TenantId, mine.DeviceId, midnight, TestContext.Current.CancellationToken));

        Assert.Equal(0.03m, spent);
        Assert.Equal(0m, crossed);
    }

    [Fact]
    public async Task DraftsThatArriveTogetherAfterARestartStayWithinTheShare()
    {
        // A share of a dollar (a two-dollar day, two devices), sixty cents of it spent before the restart:
        // four more at ten cents, however the twenty meet. The company's dollar left is not the limit.
        api.RequirePostgres();
        var who = await api.SeedTechnicianAsync();
        _ = await SeedAsync((who.TenantId, who.DeviceId, 0.60m, DateTimeOffset.UtcNow));
        var shares = new DeviceDraftShares(TimeProvider.System);

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => api.UseAsync(db =>
            new SummarizationService(new TenCents(), null, Ledger(db), Options, null, shares)
                .DraftAsync(who.TenantId, Bundle(i), new DeviceShare(who.DeviceId, 2), TestContext.Current.CancellationToken))));

        Assert.Equal(4, answers.Count(a => a.Ok));
        Assert.All(answers.Where(a => !a.Ok), a => Assert.Contains("This PC", a.Reason, StringComparison.Ordinal));
        Assert.Equal(5, await api.UseAsync(db => db.DraftCosts.CountAsync(c => c.TenantId == who.TenantId && c.DeviceId == who.DeviceId)));
    }

    private static CostLedger Ledger(ScreenTrailContext db) => new(db, TimeProvider.System, Options);

    private static SummarizeBundle Bundle(int i) => new()
    {
        SessionId = $"s-{i}",
        DurationMs = 60_000,
        Frames = [new BundleFrame("f1", 1, "Services")],
        Transcript = [new BundleSegment("t1", 2, "restarting it")],
    };

    private Task<int> SeedAsync(params (Guid Tenant, Guid? Device, decimal Cost, DateTimeOffset At)[] rows) => api.UseAsync(async db =>
    {
        db.DraftCosts.AddRange(rows.Select((r, i) => new DraftCost { Id = Guid.NewGuid(), TenantId = r.Tenant, DeviceId = r.Device, SessionId = $"seed-{i}", Provider = "seed", CostUsd = r.Cost, At = r.At }));
        return await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    });

    private sealed class TenCents : ILlmProvider
    {
        public string Name => "ten-cent";

        public async Task<ProviderResult<LlmDraft>> DraftAsync(SummarizeBundle bundle, string? repair, CancellationToken ct = default)
        {
            await Task.Delay(20, ct);
            return ProviderResult.Success(new LlmDraft(
                """
                {"problem": "p", "steps": [], "result": "r", "follow_ups": [], "suggested_title": "t",
                 "suggested_time_minutes": 1, "kb_candidate": false, "kb_reason": "k", "source": "cloud",
                 "prompt_version": "note_v2"}
                """,
                0.10m));
        }
    }
}
