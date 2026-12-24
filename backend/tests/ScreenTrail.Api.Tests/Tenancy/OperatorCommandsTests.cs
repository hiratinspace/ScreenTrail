using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// The operator's switches at the server (ST-010, D-09): <c>--offboard-tenant</c> says what it would
/// delete and deletes it only when the tenant's name is given back with <c>--confirm</c>, and never
/// reports an unknown tenant as offboarded; <c>--invite</c> holds the address, the tenant and the seats
/// to the rules the web admin holds them to; <c>--set-seats</c> (ST-161) changes a tenant's seats within
/// the same range and switches no device off. Each returns the exit code the process ends with.
/// </summary>
public sealed class OperatorCommandsTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task AnUnknownTenantIsNotReportedAsOffboarded()
    {
        var unknown = Guid.NewGuid();

        var (exit, output, error) = await OffboardAsync(unknown.ToString(), confirm: "Anything");

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("offboarded", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(unknown.ToString(), error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATenantIdThatIsNotOneIsRefused()
    {
        var (exit, output, _) = await OffboardAsync("acme-it", confirm: null);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("offboarded", output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WithoutTheTenantsNameNothingIsDeletedAndWhatWouldGoIsShown()
    {
        var (tenant, name) = await TenantWithADeviceAsync();

        var (exit, output, _) = await OffboardAsync(tenant.ToString(), confirm: null);

        Assert.NotEqual(0, exit);
        Assert.Contains(name, output, StringComparison.Ordinal);
        Assert.Contains("devices: 1", output, StringComparison.Ordinal);
        Assert.Contains("--confirm", output, StringComparison.Ordinal);
        Assert.Equal(1, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Id == tenant)));
        Assert.Equal(1, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == tenant)));
    }

    [Theory]
    [InlineData("Another Tenant")]
    [InlineData("")]
    public async Task WithAnotherNameNothingIsDeleted(string confirm)
    {
        var (tenant, _) = await TenantWithADeviceAsync();

        var (exit, _, _) = await OffboardAsync(tenant.ToString(), confirm);

        Assert.NotEqual(0, exit);
        Assert.Equal(1, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Id == tenant)));
        Assert.Equal(1, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == tenant)));
    }

    [Fact]
    public async Task WithTheTenantsNameEveryRowOfItGoes()
    {
        var (tenant, name) = await TenantWithADeviceAsync();
        var (other, _) = await TenantWithADeviceAsync();

        var (exit, output, _) = await OffboardAsync(tenant.ToString(), name);

        Assert.Equal(0, exit);
        Assert.Contains("offboarded", output, StringComparison.Ordinal);
        Assert.Equal(0, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Id == tenant)));
        Assert.Equal(0, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == tenant)));
        Assert.Equal(1, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == other)));
    }

    [Fact]
    public async Task OffboardingATenantThatIsNotThereSaysSo()
    {
        // The tenant's row lock answers false when there is no such tenant (TenantLock), for example one
        // offboarded between the operator's look and the delete; that is not a tenant offboarded.
        var gone = await api.UseAsync(db => Offboarding.DeleteTenantAsync(db, Guid.NewGuid()));

        Assert.False(gone.Found);
        Assert.Equal(0, gone.Rows);
    }

    [Fact]
    public async Task TheAddressIsStoredTheWayTheWebAdminStoresIt()
    {
        var tenant = await TenantAsync();

        var (exit, output, _) = await InviteAsync(tenant.ToString(), "  T.Ortiz@Acme.Example ", displayName: null);

        Assert.Equal(0, exit);
        Assert.Contains("code    ", output, StringComparison.Ordinal);
        var invite = await api.UseAsync(db => db.Invites.SingleAsync(i => i.TenantId == tenant));
        Assert.Equal("t.ortiz@acme.example", invite.Email);
        Assert.Equal("t.ortiz@acme.example", invite.DisplayName);
    }

    [Theory]
    [InlineData("no-at-sign.example")]
    [InlineData("two@@acme.example")]
    [InlineData("a tech@acme.example")]
    [InlineData("@acme.example")]
    public async Task AnAddressTheWebAdminRefusesIsRefused(string email)
    {
        var tenant = await TenantAsync();

        var (exit, output, _) = await InviteAsync(tenant.ToString(), email, displayName: null);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("code ", output, StringComparison.Ordinal);
        Assert.Equal(0, await api.UseAsync(db => db.Invites.CountAsync(i => i.TenantId == tenant)));
    }

    [Fact]
    public async Task ATenantThatDoesNotExistGetsNoInvite()
    {
        var unknown = Guid.NewGuid();

        var (exit, output, error) = await InviteAsync(unknown.ToString(), "tech@acme.example", displayName: null);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("code ", output, StringComparison.Ordinal);
        Assert.Contains(unknown.ToString(), error, StringComparison.Ordinal);
        Assert.Equal(0, await api.UseAsync(db => db.Invites.CountAsync(i => i.TenantId == unknown)));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("1001")]
    [InlineData("lots")]
    public async Task SeatsOutsideOneToAThousandAreRefusedAndNoTenantIsMade(string seats)
    {
        var name = $"Seats {Guid.NewGuid():N}";

        var (exit, output, _) = await InviteAsync($"new:{name}:{seats}", "tech@acme.example", displayName: null);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("code ", output, StringComparison.Ordinal);
        Assert.Equal(0, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Name == name)));
    }

    [Theory]
    [InlineData("1000", 1000)]
    [InlineData("1", 1)]
    [InlineData(null, 5)]
    public async Task SeatsInsideTheRangeAreKeptAndNoneGiveFive(string? seats, int expected)
    {
        var name = $"Seats {Guid.NewGuid():N}";

        var (exit, _, _) = await InviteAsync(seats is null ? $"new:{name}" : $"new:{name}:{seats}", "tech@acme.example", displayName: null);

        Assert.Equal(0, exit);
        Assert.Equal(expected, await api.UseAsync(db => db.Tenants.Where(t => t.Name == name).Select(t => t.Seats).SingleAsync()));
    }

    [Fact]
    public async Task ATenantNameOrADisplayNameLongerThanItsColumnIsRefused()
    {
        var tenant = await TenantAsync();
        var longName = new string('a', 201);

        var (newTenant, _, _) = await InviteAsync($"new:{longName}:5", "tech@acme.example", displayName: null);
        var (longDisplay, _, _) = await InviteAsync(tenant.ToString(), "tech@acme.example", longName);

        Assert.NotEqual(0, newTenant);
        Assert.NotEqual(0, longDisplay);
        Assert.Equal(0, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Name == longName)));
        Assert.Equal(0, await api.UseAsync(db => db.Invites.CountAsync(i => i.TenantId == tenant)));
    }

    [Fact]
    public async Task SettingSeatsPrintsTheOldTheNewAndTheNumberInUse()
    {
        var tenant = await TenantAsync();
        var other = await TenantAsync();
        await DevicesAsync(tenant, active: 2, revoked: 1);

        var (exit, output, error) = await SetSeatsAsync(tenant.ToString(), "8");

        Assert.Equal(0, exit);
        Assert.Equal($"tenant  {tenant}  seats 5 -> 8  2 in use{Environment.NewLine}", output);
        Assert.Empty(error);
        Assert.Equal(8, await SeatsAsync(tenant));
        Assert.Equal(5, await SeatsAsync(other));
    }

    [Fact]
    public async Task ASuspendedTenantIsRefusedWithTheReasonAndWorksAgainOnceResumed()
    {
        // ST-171, with a real activation: the refresh token the PC holds is the same one after the pause.
        var tenant = await TenantAsync();
        var name = await api.UseAsync(db => db.Tenants.Where(t => t.Id == tenant).Select(t => t.Name).SingleAsync());
        var invite = await api.UseAsync(db => Invites.CreateAsync(db, tenant, "paused@acme.example", "Paused", TimeProvider.System));
        using var client = api.CreateClient();
        using var activated = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "PC"), TestContext.Current.CancellationToken);
        var refresh = (await activated.Content.ReadFromJsonAsync<ActivatedDevice>(TestContext.Current.CancellationToken))!.RefreshToken;

        var unconfirmed = await RunAsync((db, output, error) => OperatorCommands.SuspendAsync(db, tenant.ToString(), null, TimeProvider.System, output, error, TestContext.Current.CancellationToken));
        Assert.Equal(2, unconfirmed.Exit);
        Assert.Contains(name, unconfirmed.Output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(client, refresh)).Status);

        var suspended = await RunAsync((db, output, error) => OperatorCommands.SuspendAsync(db, tenant.ToString(), name, TimeProvider.System, output, error, TestContext.Current.CancellationToken));
        Assert.Equal(0, suspended.Exit);
        var refused = await SignInAsync(client, refresh);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Contains("tenant_suspended", refused.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(name, refused.Body, StringComparison.Ordinal);

        var resumed = await RunAsync((db, output, error) => OperatorCommands.ResumeAsync(db, tenant.ToString(), output, error, TestContext.Current.CancellationToken));
        var again = await RunAsync((db, output, error) => OperatorCommands.ResumeAsync(db, tenant.ToString(), output, error, TestContext.Current.CancellationToken));
        Assert.Equal((0, 0), (resumed.Exit, again.Exit));
        Assert.Contains("already active", again.Output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(client, refresh)).Status);
    }

    [Fact]
    public async Task SuspendingAgainKeepsTheFirstDateAndAnUnknownTenantIsSaidToBeUnknown()
    {
        var tenant = await TenantAsync();
        var name = await api.UseAsync(db => db.Tenants.Where(t => t.Id == tenant).Select(t => t.Name).SingleAsync());
        _ = await RunAsync((db, output, error) => OperatorCommands.SuspendAsync(db, tenant.ToString(), name, TimeProvider.System, output, error, TestContext.Current.CancellationToken));
        var first = await api.UseAsync(db => db.Tenants.Where(t => t.Id == tenant).Select(t => t.DisabledAt).SingleAsync());

        var second = await RunAsync((db, output, error) => OperatorCommands.SuspendAsync(db, tenant.ToString(), name, TimeProvider.System, output, error, TestContext.Current.CancellationToken));
        var unknown = await RunAsync((db, output, error) => OperatorCommands.SuspendAsync(db, Guid.NewGuid().ToString(), name, TimeProvider.System, output, error, TestContext.Current.CancellationToken));
        var notAnId = await RunAsync((db, output, error) => OperatorCommands.ResumeAsync(db, "acme-it", output, error, TestContext.Current.CancellationToken));

        Assert.Contains("already suspended", second.Output, StringComparison.Ordinal);
        Assert.Equal(first, await api.UseAsync(db => db.Tenants.Where(t => t.Id == tenant).Select(t => t.DisabledAt).SingleAsync()));
        Assert.Equal((1, 2), (unknown.Exit, notAnId.Exit));
        Assert.Contains(OperatorCommands.ResumeUsage, notAnId.Error, StringComparison.Ordinal);
    }

    private static async Task<(HttpStatusCode Status, string Body)> SignInAsync(HttpClient client, string refresh)
    {
        using var response = await client.PostAsJsonAsync(new Uri("/v1/devices/token", UriKind.Relative), new RefreshRequest(refresh), TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private Task<(int Exit, string Output, string Error)> RunAsync(Func<ScreenTrailContext, TextWriter, TextWriter, Task<int>> command) =>
        api.UseAsync(async db =>
        {
            await using var output = new StringWriter();
            await using var error = new StringWriter();
            var exit = await command(db, output, error);
            return (exit, output.ToString(), error.ToString());
        });

    [Theory]
    [InlineData("1", 1)]
    [InlineData("1000", 1000)]
    public async Task SeatsAtEitherEndOfTheRangeAreSet(string seats, int expected)
    {
        var tenant = await TenantAsync();

        var (exit, _, _) = await SetSeatsAsync(tenant.ToString(), seats);

        Assert.Equal(0, exit);
        Assert.Equal(expected, await SeatsAsync(tenant));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1001")]
    [InlineData("-3")]
    [InlineData("2.5")]
    [InlineData("99999999999")]
    [InlineData("lots")]
    [InlineData("")]
    [InlineData(null)]
    public async Task SeatsOutsideOneToAThousandChangeNothingAndShowTheUsage(string? seats)
    {
        var tenant = await TenantAsync();

        var (exit, output, error) = await SetSeatsAsync(tenant.ToString(), seats);

        Assert.Equal(2, exit);
        Assert.Empty(output);
        Assert.Contains(OperatorCommands.SetSeatsUsage, error, StringComparison.Ordinal);
        Assert.Equal(5, await SeatsAsync(tenant));
    }

    [Theory]
    [InlineData("acme-it")]
    [InlineData(null)]
    public async Task SettingSeatsWithoutATenantIdShowsTheUsage(string? tenantId)
    {
        var (exit, output, error) = await SetSeatsAsync(tenantId, "8");

        Assert.Equal(2, exit);
        Assert.Empty(output);
        Assert.Contains(OperatorCommands.SetSeatsUsage, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingSeatsOfATenantThatDoesNotExistSaysSo()
    {
        var unknown = Guid.NewGuid();

        var (exit, output, error) = await SetSeatsAsync(unknown.ToString(), "8");

        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains($"there is no tenant {unknown}", error, StringComparison.Ordinal);
        Assert.Equal(0, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Id == unknown)));
    }

    [Fact]
    public async Task SeatsSetBelowTheNumberInUseRevokeNothingAndRefuseTheNextActivation()
    {
        var tenant = await TenantAsync();
        await DevicesAsync(tenant, active: 5, revoked: 0);
        var invite = await api.UseAsync(db => Invites.CreateAsync(db, tenant, "next@acme.example", "Next", TimeProvider.System));

        var (exit, output, _) = await SetSeatsAsync(tenant.ToString(), "3");

        Assert.Equal(0, exit);
        Assert.Contains("seats 5 -> 3", output, StringComparison.Ordinal);
        Assert.Contains("5 in use, over the new limit by 2", output, StringComparison.Ordinal);
        Assert.Equal(3, await SeatsAsync(tenant));
        Assert.Equal(5, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == tenant && d.RevokedAt == null)));

        using var client = api.CreateClient();
        using var refused = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "NEXT"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains(DevicesEndpoint.SeatLimitMessage, await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SeatsSetToExactlyTheNumberInUseAreNotOverTheLimit()
    {
        var tenant = await TenantAsync();
        await DevicesAsync(tenant, active: 3, revoked: 0);

        var (exit, output, _) = await SetSeatsAsync(tenant.ToString(), "3");

        Assert.Equal(0, exit);
        Assert.Contains("3 in use", output, StringComparison.Ordinal);
        Assert.DoesNotContain("over the new limit", output, StringComparison.Ordinal);
    }

    private async Task<(int Exit, string Output, string Error)> SetSeatsAsync(string? tenantId, string? seats)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await api.UseAsync(db => OperatorCommands.SetSeatsAsync(db, tenantId, seats, output, error, TestContext.Current.CancellationToken));
        return (exit, output.ToString(), error.ToString());
    }

    private Task<int> SeatsAsync(Guid tenant) => api.UseAsync(db => db.Tenants.Where(t => t.Id == tenant).Select(t => t.Seats).SingleAsync());

    private async Task DevicesAsync(Guid tenant, int active, int revoked)
    {
        var user = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            db.Users.Add(new User { Id = user, TenantId = tenant, Email = $"{user:N}@acme.example", DisplayName = "A Technician", CreatedAt = DateTimeOffset.UtcNow });
            for (var i = 0; i < active + revoked; i++)
            {
                db.Devices.Add(new Device
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenant,
                    UserId = user,
                    Name = $"PC-{i}",
                    TokenHash = DeviceTokens.Hash(DeviceTokens.Create()),
                    ActivatedAt = DateTimeOffset.UtcNow,
                    RevokedAt = i < active ? null : DateTimeOffset.UtcNow,
                });
            }

            return await db.SaveChangesAsync();
        });
    }

    private async Task<(int Exit, string Output, string Error)> OffboardAsync(string tenantId, string? confirm)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await api.UseAsync(db => OperatorCommands.OffboardAsync(db, tenantId, confirm, output, error, TestContext.Current.CancellationToken));
        return (exit, output.ToString(), error.ToString());
    }

    private async Task<(int Exit, string Output, string Error)> InviteAsync(string target, string email, string? displayName)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await api.UseAsync(db => OperatorCommands.InviteAsync(db, target, email, displayName, TimeProvider.System, output, error, TestContext.Current.CancellationToken));
        return (exit, output.ToString(), error.ToString());
    }

    private async Task<Guid> TenantAsync()
    {
        var tenant = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenant, Name = "Acme IT", Seats = 5, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        return tenant;
    }

    private async Task<(Guid TenantId, string Name)> TenantWithADeviceAsync()
    {
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        var name = $"Acme IT {tenant:N}"[..20];
        _ = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenant, Name = name, Seats = 5, CreatedAt = DateTimeOffset.UtcNow });
            db.Users.Add(new User { Id = user, TenantId = tenant, Email = $"{user:N}@acme.example", DisplayName = "A Technician", CreatedAt = DateTimeOffset.UtcNow });
            db.Devices.Add(new Device { Id = Guid.NewGuid(), TenantId = tenant, UserId = user, Name = "PC", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        return (tenant, name);
    }
}
