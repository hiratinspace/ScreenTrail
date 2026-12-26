using ScreenTrail.Api.Summarize;

namespace ScreenTrail.Api.Tests.Summarize;

/// <summary>The per-device share itself (E-15): settled to what a draft cost, given back when nothing was spent, and new each UTC day.</summary>
public sealed class DeviceDraftSharesTests
{
    [Fact]
    public async Task AClaimIsSettledToWhatTheDraftCostAndANewDayStartsAgain()
    {
        var clock = new HeldClock();
        var shares = new DeviceDraftShares(clock);
        var (tenant, device) = (Guid.NewGuid(), Guid.NewGuid());

        // A half-dollar share, ten-cent claims that cost one cent each: fifty drafts, not five.
        var drafted = 0;
        while (await shares.TryClaimAsync(tenant, device, 0.50m, 0.10m, Nothing) is { } claim && drafted < 100)
        {
            claim.Settle(0.01m);
            claim.Settle(5m);
            drafted++;
        }

        var given = await shares.TryClaimAsync(tenant, Guid.NewGuid(), 0.50m, 0.10m, Nothing);
        given!.Settle(0m);
        clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal(50, drafted);
        Assert.NotNull(await shares.TryClaimAsync(tenant, device, 0.50m, 0.10m, Nothing));
    }

    [Fact]
    public async Task WhatTheLedgerHoldsIsReadOnceADayAndCountsTowardsTheShare()
    {
        var clock = new HeldClock();
        var shares = new DeviceDraftShares(clock);
        var (tenant, device) = (Guid.NewGuid(), Guid.NewGuid());
        var asked = new List<DateTimeOffset>();
        Task<decimal> Read(DateTimeOffset since)
        {
            asked.Add(since);
            return Task.FromResult(0.35m);
        }

        // 35 cents already spent of 50: two claims of ten cents fit, as a draft may start under the share.
        var claims = new[] { await Claim(), await Claim(), await Claim(), await Claim() };
        var midnight = new DateTimeOffset(clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        clock.Advance(TimeSpan.FromDays(1));
        var next = await Claim();

        Assert.Equal([true, true, false, false], claims.Select(c => c is not null));
        Assert.NotNull(next);
        Assert.Equal([midnight, midnight.AddDays(1)], asked);

        Task<DeviceDraftShares.Claim?> Claim() => shares.TryClaimAsync(tenant, device, 0.50m, 0.10m, Read);
    }

    [Fact]
    public async Task FirstDraftsAtTheSameMomentCountTheLedgerOnce()
    {
        // Both ask before either has claimed, and the second's answer comes after the first's claim. It is
        // not used, or that claim would be forgotten: 20 cents and two claims of 10 leave no room.
        var shares = new DeviceDraftShares(new HeldClock());
        var (tenant, device) = (Guid.NewGuid(), Guid.NewGuid());
        var (one, two) = (new TaskCompletionSource<decimal>(), new TaskCompletionSource<decimal>());
        var first = shares.TryClaimAsync(tenant, device, 0.35m, 0.10m, _ => one.Task);
        var second = shares.TryClaimAsync(tenant, device, 0.35m, 0.10m, _ => two.Task);

        one.SetResult(0.20m);
        Assert.NotNull(await first);
        two.SetResult(0.20m);

        Assert.NotNull(await second);
        Assert.Null(await shares.TryClaimAsync(tenant, device, 0.35m, 0.10m, Nothing));
    }

    [Fact]
    public async Task ALedgerThatCannotBeReadClaimsNothingAndIsAskedAgain()
    {
        var shares = new DeviceDraftShares(new HeldClock());
        var (tenant, device) = (Guid.NewGuid(), Guid.NewGuid());

        _ = await Assert.ThrowsAsync<TimeoutException>(() => shares.TryClaimAsync(tenant, device, 0.50m, 0.10m, _ => throw new TimeoutException()));

        Assert.Null(await shares.TryClaimAsync(tenant, device, 0.50m, 0.10m, _ => Task.FromResult(0.50m)));
    }

    [Fact]
    public async Task AnAnswerFromBeforeMidnightIsNotUsedAfterIt()
    {
        var clock = new HeldClock();
        var shares = new DeviceDraftShares(clock);
        var asked = 0;

        var claim = await shares.TryClaimAsync(Guid.NewGuid(), Guid.NewGuid(), 0.50m, 0.10m, _ =>
        {
            if (asked++ > 0)
            {
                return Task.FromResult(0m);
            }

            clock.Advance(TimeSpan.FromDays(1));
            return Task.FromResult(9m);
        });

        Assert.NotNull(claim);
        Assert.Equal(2, asked);
    }

    /// <summary>A ledger with no rows for the device.</summary>
    private static Task<decimal> Nothing(DateTimeOffset since) => Task.FromResult(0m);

    [Theory]
    [InlineData(0, 0.90, 0.90)]
    [InlineData(1, 0.90, 0.90)]
    [InlineData(2, 0.90, 0.45)]
    [InlineData(3, 0.90, 0.30)]
    [InlineData(40, 0.90, 0.30)]
    public void TheShareIsTheWholeCapForOneDeviceAndAThirdAtLeast(int devices, double cap, double share) =>
        Assert.Equal((decimal)share, DeviceDraftShares.ShareOf((decimal)cap, devices));
}
