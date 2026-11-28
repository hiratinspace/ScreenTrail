using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// The operator's switches at the server (ST-010, D-09): <c>--offboard-tenant</c> says what it would
/// delete and deletes it only when the tenant's name is given back with <c>--confirm</c>, and never
/// reports an unknown tenant as offboarded; <c>--invite</c> holds the address, the tenant and the seats
/// to the rules the web admin holds them to. Each returns the exit code the process ends with.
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
