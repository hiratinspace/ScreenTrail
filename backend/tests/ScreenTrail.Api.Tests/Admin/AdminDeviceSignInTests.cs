using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Tests.Tenancy;

namespace ScreenTrail.Api.Tests.Admin;

/// <summary>
/// What the owner's device list says about each PC's sign-in (ST-191): the version last seen, why it was
/// signed out, when a sign-in it had already replaced was used, and whether this deployment's minimum
/// version has passed it by. Never a token, a hash or text a caller wrote in a header.
/// </summary>
public sealed class AdminDeviceSignInTests(AdminApiFixture api) : IClassFixture<AdminApiFixture>
{
    private static readonly Uri List = new("/v1/admin/technicians", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A deployment that serves no client older than 0.1.1700.</summary>
    public sealed class WithFloor : AdminApiFixture
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            _ = builder.UseSetting("Clients:MinimumVersion", "0.1.1700");
        }
    }

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task AReplacedSignInIsShownAsTheModeRecordedIt(string mode)
    {
        using var host = new SignInHost(api, mode);
        var pc = await host.SeedAsync();
        var owner = await OwnerOfAsync(pc.TenantId);
        var next = (await host.ExchangeAsync(pc.Token)).RefreshToken ?? pc.Token;
        host.Later();
        Assert.True((await host.ExchangeAsync(next)).Ok);
        Assert.Null((await DeviceAsync(owner)).TokenReuseSeenAt);

        host.Later();
        var used = host.Clock.GetUtcNow();
        var answer = await host.ExchangeAsync(pc.Token);

        var shown = await DeviceAsync(owner);
        Assert.Equal(mode != "revoke", answer.Ok);
        Assert.Equal(SignInHost.Version, shown.ClientVersion);
        Assert.Equal(mode == "off" ? null : used.ToUnixTimeMilliseconds(), shown.TokenReuseSeenAt?.ToUnixTimeMilliseconds());
        Assert.Equal(mode == "revoke" ? DeviceRevocation.TokenReused : null, shown.RevokedReason);
        Assert.Equal(mode == "revoke", shown.RevokedAt is not null);
    }

    [Theory]
    [InlineData(DeviceRevocation.Owner)]
    [InlineData(DeviceRevocation.TechnicianOff)]
    [InlineData(DeviceRevocation.Idle)]
    [InlineData(DeviceRevocation.TokenReused)]
    [InlineData(null)]
    public async Task ARevokedDeviceSaysWhyWhenItIsKnown(string? reason)
    {
        var owner = await api.SeedOwnerAsync();
        var (_, id, _) = await api.SeedDeviceAsync(owner.TenantId);
        await SetAsync(id, d =>
        {
            d.RevokedAt = DateTimeOffset.UtcNow;
            d.RevokedReason = reason;
        });

        Assert.Equal(reason, (await DeviceAsync(owner)).RevokedReason);
    }

    [Fact]
    public async Task AnotherTenantsOwnerSeesNoneOfItAndNobodySeesATokenOrAHash()
    {
        using var host = new SignInHost(api);
        var pc = await host.SeedAsync();
        var next = (await host.ExchangeAsync(pc.Token)).RefreshToken!;
        var mine = await OwnerOfAsync(pc.TenantId);
        using var client = api.Owner(mine);
        using var other = api.Owner(await api.SeedOwnerAsync("Birch Legal"));

        var body = await client.GetStringAsync(List, Ct);
        var theirs = await other.GetStringAsync(List, Ct);

        foreach (var secret in new[] { pc.Token, next, DeviceTokens.Hash(pc.Token), DeviceTokens.Hash(next) })
        {
            Assert.DoesNotContain(secret, body, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(pc.DeviceId.ToString(), theirs, StringComparison.Ordinal);
        Assert.DoesNotContain(SignInHost.Version, theirs, StringComparison.Ordinal);

        // The whole of what a device is to the page. A field added to the row is not added here by itself.
        using var json = JsonDocument.Parse(body);
        var device = json.RootElement.GetProperty("technicians")[0].GetProperty("devices")[0];
        Assert.Equal(
            ["activatedAt", "clientVersion", "id", "lastSeenAt", "name", "needsUpdate", "revokedAt", "revokedReason", "tokenReuseSeenAt"],
            device.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<b>latest</b>")]
    [InlineData("0.1")]
    public async Task ARowWithoutAVersionThatIsThreeNumbersShowsNone(string? stored)
    {
        var owner = await api.SeedOwnerAsync();
        var (_, id, _) = await api.SeedDeviceAsync(owner.TenantId);
        await SetAsync(id, d => d.ClientVersion = stored);

        var shown = await DeviceAsync(owner);

        Assert.Null(shown.ClientVersion);
        Assert.False(shown.NeedsUpdate);
    }

    [Fact]
    public async Task WithNoMinimumVersionNothingNeedsAnUpdate()
    {
        var owner = await api.SeedOwnerAsync();
        var (_, id, _) = await api.SeedDeviceAsync(owner.TenantId);
        await SetAsync(id, d => d.ClientVersion = "0.0.1");

        Assert.False((await DeviceAsync(owner)).NeedsUpdate);
    }

    internal static async Task<AdminDevice> DeviceAsync(AdminApiFixture api, OwnerSession owner)
    {
        using var client = api.Owner(owner);
        var list = await client.GetFromJsonAsync<TechniciansResponse>(List, Ct);
        return Assert.Single(Assert.Single(list!.Technicians).Devices);
    }

    internal static async Task SetAsync(AdminApiFixture api, Guid deviceId, Action<Device> change) =>
        _ = await api.UseAsync(async db =>
        {
            change(await db.Devices.SingleAsync(d => d.Id == deviceId));
            return await db.SaveChangesAsync();
        });

    private Task<AdminDevice> DeviceAsync(OwnerSession owner) => DeviceAsync(api, owner);

    private Task SetAsync(Guid deviceId, Action<Device> change) => SetAsync(api, deviceId, change);

    /// <summary>An owner, with a session, for a tenant <see cref="SignInHost.SeedAsync"/> made.</summary>
    private async Task<OwnerSession> OwnerOfAsync(Guid tenantId)
    {
        var session = await api.SeedOwnerAsync();
        _ = await api.UseAsync(db => db.Owners.Where(o => o.Id == session.OwnerId).ExecuteUpdateAsync(set => set.SetProperty(o => o.TenantId, tenantId)));
        var csrf = AdminSession.NewCsrf();
        return new OwnerSession(tenantId, session.OwnerId, api.Issuer.ForOwner(tenantId, session.OwnerId, 0, csrf, TimeSpan.FromHours(1)).Token, csrf);
    }
}

/// <summary>The same list on a deployment with a minimum version (ST-162).</summary>
public sealed class AdminDeviceMinimumVersionTests(AdminDeviceSignInTests.WithFloor api) : IClassFixture<AdminDeviceSignInTests.WithFloor>
{
    [Theory]
    [InlineData("0.1.1699", false, true)]
    [InlineData("0.1.999", false, true)] // below as numbers, above as text
    [InlineData("0.1.1700", false, false)]
    [InlineData("0.1.10000", false, false)]
    [InlineData(null, false, false)] // it may have been updated since: nothing is claimed
    [InlineData("0.1.1699", true, false)] // signed out: an update alone would not bring it back
    public async Task ADeviceLastSeenBelowTheMinimumNeedsAnUpdate(string? version, bool revoked, bool expected)
    {
        var owner = await api.SeedOwnerAsync();
        var (_, id, _) = await api.SeedDeviceAsync(owner.TenantId);
        await AdminDeviceSignInTests.SetAsync(api, id, d =>
        {
            d.ClientVersion = version;
            d.RevokedAt = revoked ? DateTimeOffset.UtcNow : null;
        });

        Assert.Equal(expected, (await AdminDeviceSignInTests.DeviceAsync(api, owner)).NeedsUpdate);
    }
}
