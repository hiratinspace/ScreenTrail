using System.Net;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// The token exchange as whole stories (ST-181): a PC that keeps its token the way the Windows client
/// does, through lost answers, a token file it cannot write, restarts and changes of mode; and a second
/// holder of a copy of its token. The rule the stories are held to: <b>a PC that only ever presents the
/// token it has stored is never signed out and never marked</b>, in any mode and across any change of
/// mode, and a copy used after the PC has moved on is noticed.
/// </summary>
public sealed class DeviceTokenScenarioTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static readonly TimeSpan PastTheGrace = DeviceTokenExchange.JustReplacedGrace + TimeSpan.FromSeconds(1);

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task AnAnswerThatNeverArrivedCostsNothingHoweverLongThePcWaits(string mode)
    {
        using var host = new SignInHost(api, mode, idleDays: 60);
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        Assert.True((await pc.SignInAsync(host)).Ok);
        host.Later();

        // It presents its waiting token, which becomes current, and the answer is lost. Five weeks pass.
        Assert.True((await pc.SignInAsync(host, lost: true)).Ok);
        host.Later(TimeSpan.FromDays(35));
        var back = await pc.SignInAsync(host);

        Assert.True(back.Ok);
        await AssertInGoodStandingAsync(host, device);

        // And the same when the lost answer was to the current token.
        host.Later();
        Assert.True((await pc.SignInAsync(host)).Ok);
        host.Later();
        Assert.True((await pc.SignInAsync(host, lost: true)).Ok);
        host.Later(TimeSpan.FromDays(35));
        Assert.True((await pc.SignInAsync(host)).Ok);
        await AssertInGoodStandingAsync(host, device);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task APcThatCannotWriteItsTokenFileKeepsWorkingAndRecoversWhenItCan(string mode)
    {
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);

        // Every five minutes, as the client retries, for five hours.
        for (var i = 0; i < 60; i++)
        {
            Assert.True((await pc.SignInAsync(host, cannotSave: true)).Ok);
            host.Later(TimeSpan.FromMinutes(5));
        }

        Assert.Equal(device.Token, pc.Stored);
        var rows = await host.TokensAsync(device.DeviceId);
        Assert.Equal(1, rows.Count(r => r.State == TokenState.Current));
        Assert.Equal(DeviceTokenExchange.MostWaiting, rows.Count(r => r.State == TokenState.Waiting));
        await AssertInGoodStandingAsync(host, device);

        // The file can be written again: the PC stores the newest token and goes on from it.
        Assert.True((await pc.SignInAsync(host)).Ok);
        Assert.NotEqual(device.Token, pc.Stored);
        for (var i = 0; i < 3; i++)
        {
            host.Later();
            Assert.True((await pc.SignInAsync(host)).Ok);
        }

        await AssertInGoodStandingAsync(host, device);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task AClientThatNeverStoresTheNewTokenWorksIndefinitelyAndItsRowsStayBounded(string mode)
    {
        // A client from before the answer carried a refresh token presents its activation token for ever.
        using var host = new SignInHost(api, mode, idleDays: 60);
        var device = await host.SeedAsync();
        for (var i = 0; i < 100; i++)
        {
            var answer = await host.ExchangeAsync(device.Token, version: null);
            Assert.True(answer.Ok);
            host.Later();
        }

        var mostRows = (await host.TokensAsync(device.DeviceId)).Count;

        // Then two hundred days of one exchange a day: nothing older than the ninety days is kept.
        for (var day = 0; day < 200; day++)
        {
            Assert.True((await host.ExchangeAsync(device.Token, version: null)).Ok);
            if (day % 10 == 0)
            {
                mostRows = Math.Max(mostRows, (await host.TokensAsync(device.DeviceId)).Count);
            }

            host.Later(TimeSpan.FromDays(1));
        }

        var rows = await host.TokensAsync(device.DeviceId);
        Assert.Equal(TokenState.Current, await host.StateAsync(device.DeviceId, device.Token));
        Assert.Equal(DeviceTokenExchange.MostWaiting, rows.Count(r => r.State == TokenState.Waiting));
        Assert.InRange(rows.Count, 1 + DeviceTokenExchange.MostWaiting, 1 + DeviceTokenExchange.MostWaiting + 91);
        Assert.InRange(mostRows, 1, 200);
        Assert.All(rows.Where(r => r.State == TokenState.Replaced), r => Assert.True(r.RetiredAt >= host.Clock.GetUtcNow() - DeviceTokenExchange.KeepReplaced - TimeSpan.FromDays(1)));
        await AssertInGoodStandingAsync(host, device);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task OfTwoAnswersToTheSameTokenThePcKeepsTheFirstAndGoesOn(string mode)
    {
        // The client can send two exchanges with one token at the same moment: a publish does not wait
        // for a renewal already on its way.
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        for (var round = 0; round < 5; round++)
        {
            var presented = pc.Stored;
            var one = await host.ExchangeAsync(presented);
            var two = await host.ExchangeAsync(presented);
            Assert.True(one.Ok && two.Ok);

            // Either order of arrival.
            pc.Receive(presented, round % 2 == 0 ? one : two);
            pc.Receive(presented, round % 2 == 0 ? two : one);
            host.Later();
            Assert.True((await pc.SignInAsync(host)).Ok);
            host.Later();
        }

        await AssertInGoodStandingAsync(host, device);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ARequestStillOnItsWayWhileThePcRestartsTwiceIsNotTakenForACopy(string mode)
    {
        // The service is restarted with a request in flight, signs in at its start, is restarted again
        // and signs in again; then the first request arrives, with a token replaced seconds ago.
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        var onItsWay = pc.Stored;
        Assert.True((await pc.SignInAsync(host)).Ok);
        host.Later(TimeSpan.FromSeconds(3));
        Assert.True((await pc.SignInAsync(host)).Ok);
        host.Later(TimeSpan.FromSeconds(3));
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, onItsWay));

        var late = await host.ExchangeAsync(onItsWay);
        pc.Receive(onItsWay, late);

        Assert.Equal(HttpStatusCode.Conflict, late.Status);
        await AssertInGoodStandingAsync(host, device);
        host.Later();
        Assert.True((await pc.SignInAsync(host)).Ok);
        await AssertInGoodStandingAsync(host, device);
    }

    [Fact]
    public async Task ACopyUsedAfterThePcHasMovedOnRevokesTheDeviceAndSaysWhy()
    {
        using var host = new SignInHost(api, "revoke");
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        var copy = new Pc(device.Token);
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await pc.SignInAsync(host)).Ok);
            host.Later();
        }

        var answer = await copy.SignInAsync(host);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(DeviceRevocation.TokenReused, row.RevokedReason);
        Assert.NotNull(row.TokenReuseSeenAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pc.SignInAsync(host)).Status);
    }

    [Fact]
    public async Task InReportModeACopyUsedAfterThePcHasMovedOnLeavesAMarkAndNobodyIsSignedOut()
    {
        using var host = new SignInHost(api, "report");
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        var copy = new Pc(device.Token);
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await pc.SignInAsync(host)).Ok);
            host.Later();
        }

        Assert.True((await copy.SignInAsync(host)).Ok);
        var marked = (await host.DeviceAsync(device.DeviceId)).TokenReuseSeenAt;
        host.Later();
        Assert.True((await pc.SignInAsync(host)).Ok);

        Assert.Equal(host.Clock.GetUtcNow() - TimeSpan.FromMinutes(50), marked);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
    }

    [Fact]
    public async Task ACopyUsedFirstIsNoticedWhenThePcNextSignsIn()
    {
        using var host = new SignInHost(api, "revoke");
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        Assert.True((await pc.SignInAsync(host)).Ok);
        var copy = new Pc(pc.Stored);
        host.Later();

        // The copy presents the PC's waiting token and moves on with what it is answered.
        Assert.True((await copy.SignInAsync(host)).Ok);
        host.Later();
        Assert.True((await copy.SignInAsync(host)).Ok);
        host.Later();
        var answer = await pc.SignInAsync(host);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Equal(DeviceRevocation.TokenReused, (await host.DeviceAsync(device.DeviceId)).RevokedReason);
        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.SignInAsync(host)).Status);
    }

    [Fact]
    public async Task OfTwoHoldersOfSiblingTokensTheSecondToPresentItsOwnIsNoticed()
    {
        // Both used the current token before either moved on, so each holds a waiting token.
        using var host = new SignInHost(api, "revoke");
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        var copy = new Pc(device.Token);
        Assert.True((await pc.SignInAsync(host)).Ok);
        Assert.True((await copy.SignInAsync(host)).Ok);
        host.Later();

        Assert.True((await copy.SignInAsync(host)).Ok);
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, pc.Stored));

        // Within moments the other is told to ask again, and nothing is decided on it; after that it is
        // a replaced token like any other.
        var atOnce = await pc.SignInAsync(host);
        Assert.Equal(HttpStatusCode.Conflict, atOnce.Status);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
        host.Later(TimeSpan.FromMinutes(5));
        var later = await pc.SignInAsync(host);

        Assert.Equal(HttpStatusCode.Unauthorized, later.Status);
        Assert.Equal(DeviceRevocation.TokenReused, (await host.DeviceAsync(device.DeviceId)).RevokedReason);
    }

    [Fact]
    public async Task AskingManyTimesWithTheCurrentTokenDoesNotMakeThePcsWaitingTokenForgotten()
    {
        using var host = new SignInHost(api, "revoke");
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        var copy = new Pc(device.Token);
        Assert.True((await pc.SignInAsync(host)).Ok);
        var pcs = pc.Stored;
        for (var i = 0; i < 10; i++)
        {
            host.Later(TimeSpan.FromMinutes(1));
            Assert.True((await host.ExchangeAsync(copy.Stored)).Ok);
        }

        // Pushed out of the waiting four, and still on record: presenting it is noticed, not unknown.
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, pcs));
        host.Later();
        var answer = await pc.SignInAsync(host);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(DeviceRevocation.TokenReused, row.RevokedReason);
        Assert.NotNull(row.RevokedAt);
    }

    [Fact]
    public async Task TheColumnABuildFromBeforeTheTableReadsNamesTheTokenThePcHolds()
    {
        // While tokens rotate, a PC that stored its last answer holds the newest token issued, which is
        // what the column names. One that did not is named again by one exchange with rotation off.
        var clock = new HeldClock();
        SeededDevice device, unlucky;
        Pc pc, missed;
        using (var rotating = new SignInHost(api, "report", clock: clock))
        {
            device = await rotating.SeedAsync();
            unlucky = await rotating.SeedAsync();
            pc = new Pc(device.Token);
            missed = new Pc(unlucky.Token);
            for (var i = 0; i < 4; i++)
            {
                Assert.True((await pc.SignInAsync(rotating)).Ok);
                Assert.True(await rotating.ThePreviousBuildWouldSignInAsync(pc.Stored));
                rotating.Later();
            }

            Assert.True((await missed.SignInAsync(rotating)).Ok);
            rotating.Later();
            Assert.True((await missed.SignInAsync(rotating, lost: true)).Ok);
            Assert.False(await rotating.ThePreviousBuildWouldSignInAsync(missed.Stored));
            rotating.Later();
        }

        using (var off = new SignInHost(api, "off", clock: clock))
        {
            Assert.True((await pc.SignInAsync(off)).Ok);
            Assert.True((await missed.SignInAsync(off)).Ok);
            Assert.True(await off.ThePreviousBuildWouldSignInAsync(pc.Stored));
            Assert.True(await off.ThePreviousBuildWouldSignInAsync(missed.Stored));
            off.Later();
        }

        // The previous build runs for a while: it signs both in by the column and changes no token row.
        // It activates a device, which has only its column, and its owner revokes another.
        SeededDevice activatedMeanwhile, revokedMeanwhile;
        using (var back = new SignInHost(api, "report", clock: clock))
        {
            activatedMeanwhile = await back.SeedAsync(row: false);
            revokedMeanwhile = await back.SeedAsync(row: false);
            _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == revokedMeanwhile.DeviceId).ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, clock.GetUtcNow())));
            back.Later(TimeSpan.FromDays(2));

            // Rolled forward again: everyone signs in with the token they hold, and rotation resumes.
            var newcomer = new Pc(activatedMeanwhile.Token);
            foreach (var each in (Pc[])[pc, missed, newcomer])
            {
                Assert.True((await each.SignInAsync(back)).Ok);
            }

            back.Later();
            foreach (var each in (Pc[])[pc, missed, newcomer])
            {
                Assert.True((await each.SignInAsync(back)).Ok);
                Assert.True(await back.ThePreviousBuildWouldSignInAsync(each.Stored));
            }

            Assert.Equal(HttpStatusCode.Unauthorized, (await back.ExchangeAsync(revokedMeanwhile.Token)).Status);
            await AssertInGoodStandingAsync(back, device);
            await AssertInGoodStandingAsync(back, unlucky);
            await AssertInGoodStandingAsync(back, activatedMeanwhile);
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task AnHonestPcIsNeverSignedOutOrMarkedThroughAnyRunOfMishapsAndModeChanges(int seed)
    {
        // A PC that keeps its token as the client does, through a random run of lost answers, a token
        // file it cannot write, two answers to one token, a request that arrives after two restarts, and
        // the deployment restarted in another mode at any moment. Every exchange with the token it has
        // stored signs it in; it is never revoked and never marked.
        var random = new Random(seed);
        string[] modes = ["off", "report", "revoke"];
        var clock = new HeldClock();

        // One deployment per mode over the one database and the one clock: going from one to another is
        // the deployment restarted with the other setting.
        var deployments = modes.ToDictionary(mode => mode, mode => new SignInHost(api, mode, idleDays: 60, clock: clock));
        try
        {
            var host = deployments[modes[random.Next(3)]];
            var device = await host.SeedAsync(row: random.Next(2) == 0);
            var pc = new Pc(device.Token);
            for (var step = 0; step < 60; step++)
            {
                var what = random.Next(100);
                if (what < 12)
                {
                    host = deployments[modes[random.Next(3)]];
                    Assert.True((await pc.SignInAsync(host)).Ok, $"seed {seed} step {step}: after a change of mode");
                }
                else if (what < 27)
                {
                    Assert.True((await pc.SignInAsync(host, lost: true)).Ok, $"seed {seed} step {step}: lost answer");
                }
                else if (what < 42)
                {
                    Assert.True((await pc.SignInAsync(host, cannotSave: true)).Ok, $"seed {seed} step {step}: cannot save");
                }
                else if (what < 54)
                {
                    var presented = pc.Stored;
                    var one = await host.ExchangeAsync(presented);
                    var two = await host.ExchangeAsync(presented);
                    Assert.True(one.Ok && two.Ok, $"seed {seed} step {step}: two at once");
                    pc.Receive(presented, random.Next(2) == 0 ? one : two);
                    pc.Receive(presented, two);
                }
                else if (what < 66)
                {
                    var onItsWay = pc.Stored;
                    for (var restart = random.Next(1, 4); restart > 0; restart--)
                    {
                        Assert.True((await pc.SignInAsync(host)).Ok, $"seed {seed} step {step}: restart");
                        clock.Advance(TimeSpan.FromSeconds(random.Next(1, 20)));
                    }

                    var late = await host.ExchangeAsync(onItsWay);
                    pc.Receive(onItsWay, late);
                    Assert.True(late.Status is HttpStatusCode.OK or HttpStatusCode.Conflict, $"seed {seed} step {step}: late request answered {late.Status}");
                }
                else
                {
                    Assert.True((await pc.SignInAsync(host)).Ok, $"seed {seed} step {step}: plain");
                }

                var row = await host.DeviceAsync(device.DeviceId);
                Assert.True(row.RevokedAt is null && row.TokenReuseSeenAt is null, $"seed {seed} step {step}: revoked {row.RevokedReason}, marked {row.TokenReuseSeenAt}");
                Assert.True((await host.TokensAsync(device.DeviceId)).Count(r => r.State == TokenState.Current) <= 1);
                clock.Advance(random.Next(4) switch
                {
                    0 => TimeSpan.FromMinutes(11),
                    1 => TimeSpan.FromMinutes(50),
                    2 => TimeSpan.FromDays(3),
                    _ => TimeSpan.FromDays(20),
                });
            }

            // Whatever happened, it ends able to sign in under the strictest mode.
            host = deployments["revoke"];
            Assert.True((await pc.SignInAsync(host)).Ok);
            clock.Advance(TimeSpan.FromMinutes(50));
            Assert.True((await pc.SignInAsync(host)).Ok);
            await AssertInGoodStandingAsync(host, device);
        }
        finally
        {
            foreach (var deployment in deployments.Values)
            {
                deployment.Dispose();
            }
        }
    }

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 30)];

    [Fact]
    public async Task ChangingTheModeNeverSignsOutAPcWhateverItHoldsAtThatMoment()
    {
        // Every pair of modes, with the PC holding each kind of live token when the mode changes: its
        // current token, a waiting token it stored, and its current token with a waiting one it never got.
        string[] modes = ["off", "report", "revoke"];
        var clock = new HeldClock();
        var deployments = modes.ToDictionary(mode => mode, mode => new SignInHost(api, mode, clock: clock));
        try
        {
            foreach (var from in modes)
            {
                foreach (var to in modes)
                {
                    foreach (var holding in (string[])["current", "waiting", "current with a lost answer"])
                    {
                        var before = deployments[from];
                        var device = await before.SeedAsync();
                        var pc = new Pc(device.Token);
                        if (holding != "current")
                        {
                            Assert.True((await pc.SignInAsync(before, lost: holding != "waiting")).Ok);
                        }

                        before.Later();
                        var after = deployments[to];
                        for (var i = 0; i < 3; i++)
                        {
                            Assert.True((await pc.SignInAsync(after)).Ok, $"{from} to {to}, holding {holding}, exchange {i}");
                            after.Later();
                        }

                        await AssertInGoodStandingAsync(after, device);
                    }
                }
            }
        }
        finally
        {
            foreach (var deployment in deployments.Values)
            {
                deployment.Dispose();
            }
        }
    }

    private static async Task AssertInGoodStandingAsync(SignInHost host, SeededDevice device)
    {
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Null(row.RevokedAt);
        Assert.Null(row.RevokedReason);
        Assert.Null(row.TokenReuseSeenAt);
    }
}
