using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// The token exchange's races on Postgres (ST-181), where a transaction alone does not make two writers
/// take turns and the device's row lock (<see cref="DeviceLock"/>) is what does. Each race is run two
/// ways where it can be: many requests at the same moment, and one interleaving made to happen every time
/// by starting the rival right after a chosen statement of the first.
/// </summary>
public sealed class PostgresDeviceTokenRaceTests(PostgresApiFixture api) : IClassFixture<PostgresApiFixture>
{
    private static readonly TimeSpan Held = TimeSpan.FromSeconds(1);

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task TwentyExchangesAtOnceWithTheCurrentTokenAllSignInAndLeaveOneCurrentAndFourWaiting(string mode)
    {
        api.RequirePostgres();
        using var host = new SignInHost(api, mode, unlimited: true, realTime: true);
        var device = await host.SeedAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => host.ExchangeAsync(device.Token)));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.Status));
        var issued = answers.Select(a => DeviceTokens.Hash(a.RefreshToken!)).ToHashSet();
        Assert.Equal(20, issued.Count);
        var rows = await host.TokensAsync(device.DeviceId);
        Assert.Equal(21, rows.Count);
        Assert.Equal(DeviceTokens.Hash(device.Token), Assert.Single(rows, r => r.State == TokenState.Current).Hash);
        Assert.Equal(DeviceTokenExchange.MostWaiting, rows.Count(r => r.State == TokenState.Waiting));
        Assert.Equal(16, rows.Count(r => r.State == TokenState.Replaced));

        // The answer committed last is a live token, and it is the one the column names.
        var last = rows.MaxBy(r => r.IssuedAt)!;
        Assert.Equal(TokenState.Waiting, last.State);
        Assert.Contains(last.Hash, issued);
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(last.Hash, row.TokenHash);
        Assert.Null(row.RevokedAt);
        Assert.Null(row.TokenReuseSeenAt);

        // The four waiting are the four issued last.
        Assert.Equal(rows.OrderByDescending(r => r.IssuedAt).Take(4).Select(r => r.Hash).Order(), rows.Where(r => r.State == TokenState.Waiting).Select(r => r.Hash).Order());
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ManyExchangesAtOnceWithOneWaitingTokenAllSignInAndItIsTheOneCurrentToken(string mode)
    {
        api.RequirePostgres();
        using var host = new SignInHost(api, mode, unlimited: true, realTime: true);
        for (var round = 0; round < 5; round++)
        {
            var device = await host.SeedAsync();
            var waiting = (await host.ExchangeAsync(device.Token)).RefreshToken!;

            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.ExchangeAsync(waiting)));

            Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.Status));
            var rows = await host.TokensAsync(device.DeviceId);
            Assert.Equal(DeviceTokens.Hash(waiting), Assert.Single(rows, r => r.State == TokenState.Current).Hash);
            Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, device.Token));
            await AssertNeitherRevokedNorMarkedAsync(host, device);
        }
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task OfTwoSiblingWaitingTokensPresentedAtOnceExactlyOneBecomesCurrent(string mode)
    {
        api.RequirePostgres();
        using var host = new SignInHost(api, mode, unlimited: true, realTime: true);
        for (var round = 0; round < 10; round++)
        {
            var device = await host.SeedAsync();
            var one = (await host.ExchangeAsync(device.Token)).RefreshToken!;
            var two = (await host.ExchangeAsync(device.Token)).RefreshToken!;

            var answers = await Task.WhenAll(host.ExchangeAsync(one), host.ExchangeAsync(two));

            // The one that came second finds its token replaced a moment ago, and is told to ask again.
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.Status).Order());
            var rows = await host.TokensAsync(device.DeviceId);
            var current = Assert.Single(rows, r => r.State == TokenState.Current);
            var winner = answers[0].Ok ? one : two;
            var loser = answers[0].Ok ? two : one;
            Assert.Equal(DeviceTokens.Hash(winner), current.Hash);
            Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, loser));
            await AssertNeitherRevokedNorMarkedAsync(host, device);
        }
    }

    [Fact]
    public async Task ASecondExchangeStartedAfterTheLockWaitsForTheFirstToCommit()
    {
        // Both present the same waiting token. The second starts once the first holds the device's row
        // and is given a second: with the lock it is still waiting then, and afterwards finds the token
        // already current; without it both would make the token current at once.
        api.RequirePostgres();
        using var plain = new SignInHost(api, "revoke", unlimited: true, realTime: true);
        var device = await plain.SeedAsync();
        var waiting = (await plain.ExchangeAsync(device.Token)).RefreshToken!;
        Task<SignInAnswer>? second = null;
        var racer = new AfterStatement(DeviceTokenRaceTests.IsDeviceLock, () => second = plain.ExchangeAsync(waiting), Held);
        using var host = new SignInHost(api, "revoke", unlimited: true, realTime: true, interceptors: racer);

        var first = await host.ExchangeAsync(waiting);

        Assert.True(racer.Fired);
        Assert.False(racer.RivalFinished, "the second exchange did not wait for the device's row");
        Assert.True(first.Ok);
        Assert.True((await second!).Ok);
        var rows = await plain.TokensAsync(device.DeviceId);
        Assert.Equal(DeviceTokens.Hash(waiting), Assert.Single(rows, r => r.State == TokenState.Current).Hash);
        Assert.Equal(2, rows.Count(r => r.State == TokenState.Waiting));
        await AssertNeitherRevokedNorMarkedAsync(plain, device);
    }

    [Fact]
    public async Task ARevocationWaitsForAnExchangeInFlightAndNothingSignsInAfterIt()
    {
        api.RequirePostgres();
        using var plain = new SignInHost(api, "report", unlimited: true, realTime: true);
        var device = await plain.SeedAsync();
        Task<int>? revoking = null;
        var racer = new AfterStatement(DeviceTokenRaceTests.IsDeviceLock, () => revoking = RevokeAsync(device.DeviceId), Held);
        using var host = new SignInHost(api, "report", unlimited: true, realTime: true, interceptors: racer);

        var inFlight = await host.ExchangeAsync(device.Token);

        Assert.False(racer.RivalFinished, "the revocation did not wait for the exchange");
        Assert.True(inFlight.Ok);
        Assert.Equal(1, await revoking!);
        var row = await plain.DeviceAsync(device.DeviceId);
        Assert.NotNull(row.RevokedAt);
        Assert.Equal(DeviceRevocation.Owner, row.RevokedReason);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plain.ExchangeAsync(device.Token)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plain.ExchangeAsync(inFlight.RefreshToken!)).Status);
    }

    [Fact]
    public async Task AnExchangeWaitsForARevocationInFlightAndIsThenRefused()
    {
        // The revocation is in a transaction that has not committed, as the technician's switch-off is.
        api.RequirePostgres();
        using var host = new SignInHost(api, "report", unlimited: true, realTime: true);
        var device = await host.SeedAsync();

        var answer = await api.UseAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            _ = await db.Devices.Where(d => d.Id == device.DeviceId && d.RevokedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, DateTimeOffset.UtcNow).SetProperty(d => d.RevokedReason, DeviceRevocation.TechnicianOff), TestContext.Current.CancellationToken);
            var exchange = host.ExchangeAsync(device.Token);
            var first = await Task.WhenAny(exchange, Task.Delay(Held, TestContext.Current.CancellationToken));
            Assert.False(first == exchange, "the exchange did not wait for the revocation");
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
            return await exchange;
        });

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Single(await host.TokensAsync(device.DeviceId));
        Assert.Equal(DeviceRevocation.TechnicianOff, (await host.DeviceAsync(device.DeviceId)).RevokedReason);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ExchangesAndARevocationAtOnceLeaveTheDeviceRevokedByItsOwner(string mode)
    {
        api.RequirePostgres();
        using var host = new SignInHost(api, mode, unlimited: true, realTime: true);
        for (var round = 0; round < 8; round++)
        {
            var device = await host.SeedAsync();
            var exchanges = Enumerable.Range(0, 6).Select(_ => host.ExchangeAsync(device.Token)).ToList();
            var revoking = RevokeAsync(device.DeviceId);

            var answers = await Task.WhenAll(exchanges);
            Assert.Equal(1, await revoking);

            Assert.All(answers, a => Assert.True(a.Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"answered {a.Status}"));
            var row = await host.DeviceAsync(device.DeviceId);
            Assert.Equal(DeviceRevocation.Owner, row.RevokedReason);
            Assert.Null(row.TokenReuseSeenAt);

            // Once the revocation has committed, nothing this device was ever issued signs it in.
            foreach (var token in answers.Where(a => a.Ok && a.RefreshToken is not null).Select(a => a.RefreshToken!).Append(device.Token))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(token)).Status);
            }
        }
    }

    [Fact]
    public async Task OffboardingWaitsForAnExchangeInFlightAndLeavesNoRow()
    {
        api.RequirePostgres();
        using var plain = new SignInHost(api, "report", unlimited: true, realTime: true);
        var device = await plain.SeedAsync();
        Task<Offboarded>? offboarding = null;
        var racer = new AfterStatement(DeviceTokenRaceTests.IsDeviceLock, () => offboarding = api.UseAsync(db => Offboarding.DeleteTenantAsync(db, device.TenantId, TestContext.Current.CancellationToken)), Held);
        using var host = new SignInHost(api, "report", unlimited: true, realTime: true, interceptors: racer);

        var inFlight = await host.ExchangeAsync(device.Token);

        Assert.False(racer.RivalFinished, "offboarding did not wait for the exchange");
        Assert.True(inFlight.Ok);
        Assert.True((await offboarding!).Found);
        await AssertNoRowIsLeftAsync(device.TenantId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plain.ExchangeAsync(inFlight.RefreshToken!)).Status);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task AnExchangeWaitsForAnOffboardingInFlightAndIsRefusedWithNoRowLeft(string mode)
    {
        // The exchange presents a waiting token, so it would write the very rows offboarding has just
        // deleted. It starts once those are deleted and must wait at the device's row, which offboarding
        // took first: were it to get past, each would hold a row the other needs.
        api.RequirePostgres();
        using var plain = new SignInHost(api, mode, unlimited: true, realTime: true);
        var device = await plain.SeedAsync();
        var waiting = (await plain.ExchangeAsync(device.Token)).RefreshToken!;
        Task<SignInAnswer>? exchange = null;
        var racer = new AfterStatement(
            sql => sql.StartsWith("DELETE", StringComparison.Ordinal) && sql.Contains("device_tokens", StringComparison.Ordinal),
            () => exchange = plain.ExchangeAsync(waiting),
            Held);
        using var host = new SignInHost(api, mode, unlimited: true, realTime: true, interceptors: racer);
        using var scope = host.Services.CreateScope();

        var receipt = await Offboarding.DeleteTenantAsync(scope.ServiceProvider.GetRequiredService<ScreenTrailContext>(), device.TenantId, TestContext.Current.CancellationToken);

        Assert.True(racer.Fired);
        Assert.False(racer.RivalFinished, "the exchange did not wait for the offboarding");
        Assert.True(receipt.Found);
        Assert.Equal(HttpStatusCode.Unauthorized, (await exchange!).Status);
        await AssertNoRowIsLeftAsync(device.TenantId);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ExchangesAndAnOffboardingAtOnceLeaveNoRowOfTheTenant(string mode)
    {
        api.RequirePostgres();
        using var host = new SignInHost(api, mode, unlimited: true, realTime: true);
        for (var round = 0; round < 6; round++)
        {
            // Three devices of one tenant, each holding a waiting token it stored and one it did not.
            var first = await host.SeedAsync();
            var tokens = new List<string>();
            for (var i = 0; i < 3; i++)
            {
                var token = DeviceTokens.Create();
                var deviceId = Guid.NewGuid();
                _ = await api.UseAsync(async db =>
                {
                    db.Devices.Add(new Device { Id = deviceId, TenantId = first.TenantId, UserId = first.UserId, Name = $"PC-{i}", TokenHash = DeviceTokens.Hash(token), ActivatedAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow });
                    db.DeviceTokens.Add(new DeviceToken { Id = Guid.NewGuid(), TenantId = first.TenantId, DeviceId = deviceId, TokenHash = DeviceTokens.Hash(token), IssuedAt = DateTimeOffset.UtcNow, FirstUsedAt = DateTimeOffset.UtcNow });
                    return await db.SaveChangesAsync();
                });
                tokens.Add(token);
                if (mode != "off")
                {
                    tokens.Add((await host.ExchangeAsync(token)).RefreshToken!);
                }
            }

            var exchanges = tokens.Concat(tokens).Select(token => host.ExchangeAsync(token)).ToList();
            var offboarding = api.UseAsync(db => Offboarding.DeleteTenantAsync(db, first.TenantId, TestContext.Current.CancellationToken));

            var answers = await Task.WhenAll(exchanges);
            Assert.True((await offboarding).Found);

            Assert.All(answers, a => Assert.True(a.Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized or HttpStatusCode.Conflict, $"answered {a.Status}"));
            await AssertNoRowIsLeftAsync(first.TenantId);
        }
    }

    [Fact]
    public async Task AnExchangeAtTheIdleLimitIsDecidedOnWhatTheOneBeforeItCommitted()
    {
        // One second short of the limit, an exchange is under way; the limit passes; a second exchange
        // starts. It waits for the first, then sees the device seen a moment ago, and signs in. Deciding
        // on what it read before the first committed, it would sign the device out for idleness while the
        // first answered with a token.
        api.RequirePostgres();
        var clock = new HeldClock();
        using var plain = new SignInHost(api, "revoke", idleDays: 7, clock: clock, unlimited: true);
        var device = await plain.SeedAsync();
        clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1));
        Task<SignInAnswer>? second = null;
        var racer = new AfterStatement(
            sql => sql.StartsWith("INSERT", StringComparison.Ordinal) && sql.Contains("device_tokens", StringComparison.Ordinal),
            () =>
            {
                clock.Advance(TimeSpan.FromSeconds(2));
                return second = plain.ExchangeAsync(device.Token);
            },
            Held);
        using var host = new SignInHost(api, "revoke", idleDays: 7, clock: clock, unlimited: true, interceptors: racer);

        var first = await host.ExchangeAsync(device.Token);

        Assert.True(racer.Fired);
        Assert.False(racer.RivalFinished, "the second exchange did not wait for the first");
        Assert.True(first.Ok);
        Assert.True((await second!).Ok);
        await AssertNeitherRevokedNorMarkedAsync(plain, device);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ManyExchangesAtOnceByADevicePastTheIdleLimitSignItOutOnceAndIssueNothing(string mode)
    {
        api.RequirePostgres();
        var clock = new HeldClock();
        using var host = new SignInHost(api, mode, idleDays: 7, clock: clock, unlimited: true);
        var device = await host.SeedAsync();
        clock.Advance(TimeSpan.FromDays(8));

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.ExchangeAsync(device.Token)));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Unauthorized, a.Status));
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(DeviceRevocation.Idle, row.RevokedReason);
        Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds(), row.RevokedAt!.Value.ToUnixTimeMilliseconds());
        Assert.Single(await host.TokensAsync(device.DeviceId));
    }

    private Task<int> RevokeAsync(Guid deviceId) => api.UseAsync(db => db.Devices
        .Where(d => d.Id == deviceId && d.RevokedAt == null)
        .ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, DateTimeOffset.UtcNow).SetProperty(d => d.RevokedReason, DeviceRevocation.Owner), TestContext.Current.CancellationToken));

    private async Task AssertNoRowIsLeftAsync(Guid tenantId)
    {
        var left = await api.UseAsync(db => Offboarding.CountRowsAsync(db, tenantId, TestContext.Current.CancellationToken));
        Assert.True(left.Sum(c => c.Rows) == 0, $"left: {string.Join(", ", left.Where(c => c.Rows > 0).Select(c => $"{c.Table} {c.Rows}"))}");
    }

    private static async Task AssertNeitherRevokedNorMarkedAsync(SignInHost host, SeededDevice device)
    {
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Null(row.RevokedAt);
        Assert.Null(row.TokenReuseSeenAt);
    }
}
