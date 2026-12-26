using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// The exchange of a device's refresh token, one rule at a time (ST-181): what each kind of token is
/// answered in each mode, what the device's rows say afterwards, and that the column a build from before
/// the token table reads always names the newest token issued.
/// </summary>
public sealed class DeviceTokenExchangeTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static readonly TimeSpan PastTheGrace = DeviceTokenExchange.JustReplacedGrace + TimeSpan.FromSeconds(1);

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task TheCurrentTokenIsAnsweredWithTheNextOneAndStaysCurrent(string mode)
    {
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();

        var answer = await host.ExchangeAsync(device.Token);

        Assert.True(answer.Ok);
        Assert.NotEmpty(answer.AccessToken!);
        Assert.True(DeviceTokens.IsWellFormed(answer.RefreshToken));
        Assert.NotEqual(device.Token, answer.RefreshToken);
        Assert.Equal(TokenState.Current, await host.StateAsync(device.DeviceId, device.Token));
        Assert.Equal(TokenState.Waiting, await host.StateAsync(device.DeviceId, answer.RefreshToken!));
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(DeviceTokens.Hash(answer.RefreshToken!), row.TokenHash);
        Assert.Equal(host.Clock.GetUtcNow(), row.LastSeenAt);
        Assert.Null(row.RevokedAt);
        Assert.Null(row.TokenReuseSeenAt);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task AWaitingTokenPresentedBecomesTheCurrentOneAndReplacesTheOthers(string mode)
    {
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();
        var first = (await host.ExchangeAsync(device.Token)).RefreshToken!;
        host.Later();
        var sibling = (await host.ExchangeAsync(device.Token)).RefreshToken!;
        host.Later();

        var answer = await host.ExchangeAsync(first);

        Assert.True(answer.Ok);
        Assert.Equal(TokenState.Current, await host.StateAsync(device.DeviceId, first));
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, device.Token));
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, sibling));
        Assert.Equal(TokenState.Waiting, await host.StateAsync(device.DeviceId, answer.RefreshToken!));
        var rows = await host.TokensAsync(device.DeviceId);
        Assert.Equal(host.Clock.GetUtcNow(), rows.Single(r => r.State == TokenState.Current).FirstUsedAt);
        Assert.Equal(DeviceTokens.Hash(answer.RefreshToken!), (await host.DeviceAsync(device.DeviceId)).TokenHash);
    }

    [Fact]
    public async Task InRevokeModeAReplacedTokenRevokesTheDeviceAndSaysWhy()
    {
        using var host = new SignInHost(api, "revoke");
        var device = await host.SeedAsync();
        var next = (await host.ExchangeAsync(device.Token)).RefreshToken!;
        host.Later();
        var newest = (await host.ExchangeAsync(next)).RefreshToken!;
        host.Later(PastTheGrace);

        var answer = await host.ExchangeAsync(device.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Empty(answer.Body);
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(host.Clock.GetUtcNow(), row.RevokedAt);
        Assert.Equal(DeviceRevocation.TokenReused, row.RevokedReason);
        Assert.Equal(host.Clock.GetUtcNow(), row.TokenReuseSeenAt);

        // Revoked is revoked: the tokens that were good a moment ago are refused too.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(next)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(newest)).Status);
    }

    [Fact]
    public async Task InReportModeAReplacedTokenStillSignsInAndTheDeviceSaysWhenItWasPresented()
    {
        using var host = new SignInHost(api, "report");
        var device = await host.SeedAsync();
        var next = (await host.ExchangeAsync(device.Token)).RefreshToken!;
        host.Later();
        _ = await host.ExchangeAsync(next);
        host.Later(PastTheGrace);

        var answer = await host.ExchangeAsync(device.Token);

        Assert.True(answer.Ok);
        Assert.True(DeviceTokens.IsWellFormed(answer.RefreshToken));
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Null(row.RevokedAt);
        Assert.Null(row.RevokedReason);
        Assert.Equal(host.Clock.GetUtcNow(), row.TokenReuseSeenAt);
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, device.Token));
        Assert.Equal(TokenState.Current, await host.StateAsync(device.DeviceId, next));

        // The token it was given works, and using it makes it the current one.
        host.Later();
        Assert.True((await host.ExchangeAsync(answer.RefreshToken!)).Ok);
        Assert.Equal(TokenState.Current, await host.StateAsync(device.DeviceId, answer.RefreshToken!));
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ATokenReplacedAMomentAgoChangesNothingAndMarksNothing(string mode)
    {
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();
        var next = (await host.ExchangeAsync(device.Token)).RefreshToken!;
        host.Later();
        _ = await host.ExchangeAsync(next);
        host.Later(DeviceTokenExchange.JustReplacedGrace - TimeSpan.FromSeconds(1));
        var before = await host.TokensAsync(device.DeviceId);
        var seen = (await host.DeviceAsync(device.DeviceId)).LastSeenAt;

        var answer = await host.ExchangeAsync(device.Token);

        Assert.Equal(HttpStatusCode.Conflict, answer.Status);
        Assert.Equal(DevicesEndpoint.TokenReplacedCode, answer.Error);
        Assert.Null(answer.RefreshToken);
        Assert.Equal(before, await host.TokensAsync(device.DeviceId));
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Null(row.RevokedAt);
        Assert.Null(row.TokenReuseSeenAt);
        Assert.Equal(seen, row.LastSeenAt);

        // The device's own token is untouched by it.
        Assert.True((await host.ExchangeAsync(next)).Ok);
    }

    [Fact]
    public async Task WithRotationOffAnyTokenOnRecordSignsInAndNothingIsIssuedOrReplaced()
    {
        var clock = new HeldClock();
        SeededDevice device;
        string waiting, current;
        using (var rotating = new SignInHost(api, "report", clock: clock))
        {
            device = await rotating.SeedAsync();
            current = (await rotating.ExchangeAsync(device.Token)).RefreshToken!;
            rotating.Later();
            waiting = (await rotating.ExchangeAsync(current)).RefreshToken!;
            rotating.Later();
        }

        using var host = new SignInHost(api, "off", clock: clock);
        var before = await host.TokensAsync(device.DeviceId);
        foreach (var token in (string[])[device.Token, current, waiting])
        {
            host.Later();
            var answer = await host.ExchangeAsync(token);

            Assert.True(answer.Ok);
            Assert.NotEmpty(answer.AccessToken!);
            Assert.Null(answer.RefreshToken);
            Assert.DoesNotContain("refreshToken", answer.Body, StringComparison.OrdinalIgnoreCase);
            var row = await host.DeviceAsync(device.DeviceId);
            Assert.Equal(DeviceTokens.Hash(token), row.TokenHash);
            Assert.Equal(host.Clock.GetUtcNow(), row.LastSeenAt);
            Assert.Null(row.RevokedAt);
            Assert.Null(row.TokenReuseSeenAt);
        }

        Assert.Equal(before, await host.TokensAsync(device.DeviceId));
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ATokenNobodyWasIssuedIsRefusedWithNothingSaid(string mode)
    {
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();

        var unknown = await host.ExchangeAsync(DeviceTokens.Create());
        var malformed = await host.ExchangeAsync("not-a-token");

        Assert.Equal(HttpStatusCode.Unauthorized, unknown.Status);
        Assert.Empty(unknown.Body);
        Assert.Equal(HttpStatusCode.Unauthorized, malformed.Status);
        Assert.Empty(malformed.Body);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ADeviceWithOnlyItsColumnGetsItsFirstRowAtItsFirstExchange(string mode)
    {
        // Activated by a build that writes only the column: that token is its one token.
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync(row: false);

        var answer = await host.ExchangeAsync(device.Token);

        Assert.True(answer.Ok);
        var rows = await host.TokensAsync(device.DeviceId);
        Assert.Equal(2, rows.Count);
        Assert.Equal(TokenState.Current, await host.StateAsync(device.DeviceId, device.Token));
        Assert.Equal(TokenState.Waiting, await host.StateAsync(device.DeviceId, answer.RefreshToken!));

        // And from there it is a device like any other.
        host.Later();
        Assert.True((await host.ExchangeAsync(answer.RefreshToken!)).Ok);
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, device.Token));
    }

    [Theory]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task OnlyADeviceWithNoRowsIsGivenItsFirstRowFromTheColumn(string mode)
    {
        // The column names a token the table does not hold, on a device that has rows: the rows are
        // what the device was issued, and the column adds nothing to them.
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();
        var stray = DeviceTokens.Create();
        _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == device.DeviceId)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.TokenHash, DeviceTokens.Hash(stray)), TestContext.Current.CancellationToken));

        var answer = await host.ExchangeAsync(stray);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Single(await host.TokensAsync(device.DeviceId));
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
        Assert.True((await host.ExchangeAsync(device.Token)).Ok);
    }

    [Fact]
    public async Task WithRotationOffADeviceWithOnlyItsColumnSignsInAndStaysAsItIs()
    {
        using var host = new SignInHost(api, "off");
        var device = await host.SeedAsync(row: false);

        var answer = await host.ExchangeAsync(device.Token);

        Assert.True(answer.Ok);
        Assert.Null(answer.RefreshToken);
        Assert.Empty(await host.TokensAsync(device.DeviceId));
        Assert.Equal(DeviceTokens.Hash(device.Token), (await host.DeviceAsync(device.DeviceId)).TokenHash);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ARevokedDeviceIsRefusedWhateverItPresents(string mode)
    {
        using var host = new SignInHost(api, mode);
        var withRows = await host.SeedAsync();
        var columnOnly = await host.SeedAsync(row: false);
        _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == withRows.DeviceId || d.Id == columnOnly.DeviceId)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, host.Clock.GetUtcNow())));

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(withRows.Token)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(columnOnly.Token)).Status);
        Assert.Empty(await host.TokensAsync(columnOnly.DeviceId));
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task InAPausedTenantAGoodTokenIsToldSoAndCountsAsSeenAndNothingRotates(string mode)
    {
        using var host = new SignInHost(api, mode);
        var device = await host.SeedAsync();
        _ = await api.UseAsync(db => db.Tenants.Where(t => t.Id == device.TenantId).ExecuteUpdateAsync(set => set.SetProperty(t => t.DisabledAt, host.Clock.GetUtcNow())));
        var before = await host.TokensAsync(device.DeviceId);
        host.Later(TimeSpan.FromDays(3));

        var answer = await host.ExchangeAsync(device.Token);

        Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
        Assert.Equal("tenant_suspended", answer.Error);
        Assert.Null(answer.RefreshToken);
        Assert.Equal(before, await host.TokensAsync(device.DeviceId));
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(host.Clock.GetUtcNow(), row.LastSeenAt);
        Assert.Equal(DeviceTokens.Hash(device.Token), row.TokenHash);
        Assert.Null(row.RevokedAt);

        // A token nobody was issued learns nothing about the pause.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(DeviceTokens.Create())).Status);
    }

    [Fact]
    public async Task APauseLongerThanTheIdleLimitDoesNotSignOutADeviceThatKeptAsking()
    {
        using var host = new SignInHost(api, "revoke", idleDays: 7);
        var device = await host.SeedAsync();
        _ = await api.UseAsync(db => db.Tenants.Where(t => t.Id == device.TenantId).ExecuteUpdateAsync(set => set.SetProperty(t => t.DisabledAt, host.Clock.GetUtcNow())));
        for (var day = 0; day < 30; day++)
        {
            host.Later(TimeSpan.FromDays(1));
            Assert.Equal(HttpStatusCode.Forbidden, (await host.ExchangeAsync(device.Token)).Status);
        }

        _ = await api.UseAsync(db => db.Tenants.Where(t => t.Id == device.TenantId).ExecuteUpdateAsync(set => set.SetProperty(t => t.DisabledAt, (DateTimeOffset?)null)));
        host.Later(TimeSpan.FromDays(6));

        var answer = await host.ExchangeAsync(device.Token);

        Assert.True(answer.Ok);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
        Assert.Equal(1, (await host.TokensAsync(device.DeviceId)).Count(t => t.State == TokenState.Waiting));
    }

    [Fact]
    public async Task APausedTenantsDeviceIsNotSignedOutForIdlenessWhileThePauseLasts()
    {
        // Past the limit when it first asks during the pause: told of the pause, and counted as seen.
        using var host = new SignInHost(api, "revoke", idleDays: 7);
        var device = await host.SeedAsync();
        host.Later(TimeSpan.FromDays(8));
        _ = await api.UseAsync(db => db.Tenants.Where(t => t.Id == device.TenantId).ExecuteUpdateAsync(set => set.SetProperty(t => t.DisabledAt, host.Clock.GetUtcNow())));

        var answer = await host.ExchangeAsync(device.Token);

        Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task ADeviceThatHasNotExchangedForTheLimitIsSignedOutAndSaysWhy(string mode)
    {
        using var host = new SignInHost(api, mode, idleDays: 60);
        var device = await host.SeedAsync();
        var atTheLimit = await host.SeedAsync();
        host.Later(TimeSpan.FromDays(60));

        // Exactly the limit is not past it.
        Assert.True((await host.ExchangeAsync(atTheLimit.Token)).Ok);
        host.Later(TimeSpan.FromSeconds(1));
        var answer = await host.ExchangeAsync(device.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Empty(answer.Body);
        var row = await host.DeviceAsync(device.DeviceId);
        Assert.Equal(host.Clock.GetUtcNow(), row.RevokedAt);
        Assert.Equal(DeviceRevocation.Idle, row.RevokedReason);
        Assert.Null(row.TokenReuseSeenAt);
        Assert.Null((await host.DeviceAsync(atTheLimit.DeviceId)).RevokedAt);
        Assert.Contains($"Device {device.DeviceId} of tenant {device.TenantId} was signed out after 60 days", host.Log, StringComparison.Ordinal);

        // Signed out stays signed out.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(device.Token)).Status);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task APcTooOldToBeServedKeepsItsTokenAndIsNotSignedOutAsIdleOnceUpdated(string mode)
    {
        using var host = new SignInHost(api, mode, idleDays: 7, minimumVersion: "0.1.1800");
        var device = await host.SeedAsync();
        for (var day = 0; day < 30; day++)
        {
            host.Later(TimeSpan.FromDays(1));
            var refused = await host.ExchangeAsync(device.Token, day % 2 == 0 ? "0.1.1799" : null);
            Assert.Equal(HttpStatusCode.UpgradeRequired, refused.Status);
            Assert.Equal(ClientVersionFloor.Code, refused.Error);
        }

        Assert.All(await host.TokensAsync(device.DeviceId), t => Assert.Equal(TokenState.Current, t.State));
        Assert.True((await host.ExchangeAsync(device.Token, "0.1.1800")).Ok);

        // Idle or unknown is still refused with nothing said, whatever the version.
        host.Later(TimeSpan.FromDays(8));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(device.Token, "0.1.1799")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(DeviceTokens.Create(), "0.1.1799")).Status);
    }

    [Fact]
    public async Task ADeviceNeverSeenSinceItsActivationIsCountedFromTheActivation()
    {
        using var host = new SignInHost(api, "report", idleDays: 30);
        var device = await host.SeedAsync();
        _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == device.DeviceId).ExecuteUpdateAsync(set => set.SetProperty(d => d.LastSeenAt, (DateTimeOffset?)null)));
        var fresh = await host.SeedAsync();
        _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == fresh.DeviceId).ExecuteUpdateAsync(set => set.SetProperty(d => d.LastSeenAt, (DateTimeOffset?)null)));

        host.Later(TimeSpan.FromDays(29));
        Assert.True((await host.ExchangeAsync(fresh.Token)).Ok);
        host.Later(TimeSpan.FromDays(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(device.Token)).Status);
        Assert.Equal(DeviceRevocation.Idle, (await host.DeviceAsync(device.DeviceId)).RevokedReason);
    }

    [Fact]
    public async Task WithTheIdleLimitAtZeroNoDeviceIsSignedOutForIdleness()
    {
        using var host = new SignInHost(api, "revoke", idleDays: 0);
        var device = await host.SeedAsync();
        host.Later(TimeSpan.FromDays(3650));

        Assert.True((await host.ExchangeAsync(device.Token)).Ok);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
    }

    [Fact]
    public async Task ADeviceMayExchangeTwelveTimesInTenMinutesAndIsThenToldToWait()
    {
        using var host = new SignInHost(api, "revoke");
        var device = await host.SeedAsync();
        var other = await host.SeedAsync();
        for (var i = 0; i < 12; i++)
        {
            Assert.True((await host.ExchangeAsync(device.Token)).Ok);
            host.Later(TimeSpan.FromSeconds(10));
        }

        var before = await host.TokensAsync(device.DeviceId);
        var seen = (await host.DeviceAsync(device.DeviceId)).LastSeenAt;

        var refused = await host.ExchangeAsync(device.Token);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Equal("too_many_requests", refused.Error);
        Assert.Equal("480", refused.RetryAfter);
        Assert.Null(refused.RefreshToken);
        Assert.Equal(before, await host.TokensAsync(device.DeviceId));
        Assert.Equal(seen, (await host.DeviceAsync(device.DeviceId)).LastSeenAt);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);

        // Another device is not counted with it, and this one has room again once the window has passed.
        Assert.True((await host.ExchangeAsync(other.Token)).Ok);
        host.Later(TimeSpan.FromSeconds(481));
        Assert.True((await host.ExchangeAsync(device.Token)).Ok);
    }

    [Fact]
    public async Task ADeviceHasAtMostFourWaitingTokensAndTheOldestPastThatIsReplacedNotForgotten()
    {
        using var host = new SignInHost(api, "report");
        var device = await host.SeedAsync();
        var issued = new List<string>();
        for (var i = 0; i < 7; i++)
        {
            issued.Add((await host.ExchangeAsync(device.Token)).RefreshToken!);
            host.Later();
        }

        var rows = await host.TokensAsync(device.DeviceId);
        Assert.Equal(8, rows.Count);
        Assert.Equal(TokenState.Current, await host.StateAsync(device.DeviceId, device.Token));
        foreach (var old in issued[..3])
        {
            Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, old));
        }

        foreach (var live in issued[3..])
        {
            Assert.Equal(TokenState.Waiting, await host.StateAsync(device.DeviceId, live));
        }
    }

    [Fact]
    public async Task AReplacedTokenIsKeptNinetyDaysAndIsThenATokenNobodyIssued()
    {
        using var host = new SignInHost(api, "revoke", idleDays: 0);
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        _ = await pc.SignInAsync(host);
        host.Later();
        _ = await pc.SignInAsync(host);
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, device.Token));

        host.Later(TimeSpan.FromDays(89));
        _ = await pc.SignInAsync(host);
        Assert.Equal(TokenState.Replaced, await host.StateAsync(device.DeviceId, device.Token));
        host.Later(TimeSpan.FromDays(2));
        _ = await pc.SignInAsync(host);

        Assert.Null(await host.StateAsync(device.DeviceId, device.Token));
        var stale = await host.ExchangeAsync(device.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, stale.Status);
        Assert.Null((await host.DeviceAsync(device.DeviceId)).RevokedAt);
        Assert.True((await pc.SignInAsync(host)).Ok);
    }

    [Theory]
    [InlineData("0.1.1800", "0.1.1800")]
    [InlineData("12.0.3", "12.0.3")]
    [InlineData("007.01.0002", "7.1.2")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("latest", null)]
    [InlineData("1.2", null)]
    [InlineData("1.2.3.4", null)]
    [InlineData("1.2.3-beta", null)]
    [InlineData("1.2.3 <script>", null)]
    [InlineData("1.2.-3", null)]
    [InlineData("99999999999.1.1", null)]
    public async Task TheVersionRecordedIsThreeParsedNumbersOrNothing(string? stated, string? recorded)
    {
        foreach (var mode in (string[])["off", "report"])
        {
            using var host = new SignInHost(api, mode);
            var device = await host.SeedAsync();
            _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == device.DeviceId).ExecuteUpdateAsync(set => set.SetProperty(d => d.ClientVersion, "9.9.9")));

            Assert.True((await host.ExchangeAsync(device.Token, stated)).Ok);

            Assert.Equal(recorded, (await host.DeviceAsync(device.DeviceId)).ClientVersion);
        }
    }

    [Fact]
    public async Task ActivationWritesTheDevicesFirstTokenAsItsCurrentOneAndItsVersion()
    {
        using var host = new SignInHost(api, "revoke");
        var seeded = await host.SeedAsync();
        var invite = await api.UseAsync(db => Invites.CreateAsync(db, seeded.TenantId, "new@rotating.example", "New Technician", host.Clock));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/devices/activate", UriKind.Relative)) { Content = JsonContent.Create(new ActivateDeviceRequest(invite.Code, "NEW-LAPTOP")) };
        request.Headers.Add(ClientVersionFloor.Header, "0.1.1801");

        using var response = await host.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var activated = await response.Content.ReadFromJsonAsync<ActivatedDevice>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = Assert.Single(await host.TokensAsync(activated!.DeviceId));
        Assert.Equal(TokenState.Current, row.State);
        Assert.Equal(DeviceTokens.Hash(activated.RefreshToken), row.Hash);
        var device = await host.DeviceAsync(activated.DeviceId);
        Assert.Equal(row.Hash, device.TokenHash);
        Assert.Equal("0.1.1801", device.ClientVersion);
        Assert.Equal(seeded.TenantId, await api.UseAsync(db => db.DeviceTokens.Where(t => t.DeviceId == activated.DeviceId).Select(t => t.TenantId).SingleAsync()));

        // The token it was activated with is exchanged like any other.
        host.Later();
        var next = await host.ExchangeAsync(activated.RefreshToken);
        Assert.True(next.Ok);
        Assert.Equal(2, (await host.TokensAsync(activated.DeviceId)).Count);
    }

    [Fact]
    public async Task AnActivationThatStatesNoVersionRecordsNone()
    {
        using var host = new SignInHost(api, "report");
        var seeded = await host.SeedAsync();
        var invite = await api.UseAsync(db => Invites.CreateAsync(db, seeded.TenantId, "plain@rotating.example", "Plain Technician", host.Clock));

        using var response = await host.Http.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "PLAIN"), TestContext.Current.CancellationToken);
        var activated = await response.Content.ReadFromJsonAsync<ActivatedDevice>(TestContext.Current.CancellationToken);

        Assert.Null((await host.DeviceAsync(activated!.DeviceId)).ClientVersion);
    }

    [Fact]
    public async Task NoTokenAndNoHashIsEverLogged()
    {
        // Every kind of answer once, in the mode that says the most, and then the whole log is searched
        // for every token and every hash this device ever had.
        using var host = new SignInHost(api, "report", idleDays: 7);
        var device = await host.SeedAsync();
        var tokens = new List<string> { device.Token };
        for (var i = 0; i < 3; i++)
        {
            var answer = await host.ExchangeAsync(tokens[^1]);
            tokens.Add(answer.RefreshToken!);
            host.Later();
        }

        host.Later(PastTheGrace);
        tokens.Add((await host.ExchangeAsync(device.Token)).RefreshToken!);
        _ = await host.ExchangeAsync(DeviceTokens.Create());
        host.Later(TimeSpan.FromDays(8));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.ExchangeAsync(tokens[^1])).Status);

        var log = host.Log;
        Assert.Contains($"Device {device.DeviceId} of tenant {device.TenantId} presented a refresh token it had already replaced (reported)", log, StringComparison.Ordinal);
        Assert.Contains("was signed out after 7 days", log, StringComparison.Ordinal);
        foreach (var token in tokens)
        {
            Assert.DoesNotContain(token, log, StringComparison.Ordinal);
            Assert.DoesNotContain(DeviceTokens.Hash(token), log, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task TheAnswerCarriesTheNextTokenUnderTheNameTheClientReads()
    {
        using var host = new SignInHost(api, "report");
        var device = await host.SeedAsync();

        var answer = await host.ExchangeAsync(device.Token);

        var body = JsonDocument.Parse(answer.Body).RootElement;
        Assert.Equal(answer.RefreshToken, body.GetProperty("refreshToken").GetString());
        Assert.Equal(answer.AccessToken, body.GetProperty("accessToken").GetString());
        Assert.True(body.TryGetProperty("expiresAt", out _));
        Assert.Equal(3, body.EnumerateObject().Count());
    }

    [Fact]
    public async Task ADeviceWhoseTenantRowIsGoneIsRefusedAndNothingIsWritten()
    {
        // A row from before the database held devices to their tenant. Planted with the keys off.
        using var host = new SignInHost(api, "report");
        var token = DeviceTokens.Create();
        var deviceId = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            await db.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            _ = await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;", TestContext.Current.CancellationToken);
            try
            {
                db.Devices.Add(new Device { Id = deviceId, TenantId = Guid.NewGuid(), UserId = Guid.NewGuid(), Name = "ORPHAN", TokenHash = DeviceTokens.Hash(token), ActivatedAt = host.Clock.GetUtcNow() });
                return await db.SaveChangesAsync();
            }
            finally
            {
                // The connection goes back to the pool as it came.
                _ = await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;", CancellationToken.None);
            }
        });

        var answer = await host.ExchangeAsync(token);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Empty(await host.TokensAsync(deviceId));
        _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == deviceId).ExecuteDeleteAsync());
    }
}
