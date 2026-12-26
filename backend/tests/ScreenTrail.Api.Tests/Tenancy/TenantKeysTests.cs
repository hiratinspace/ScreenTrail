using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// What the database refuses for the tables ST-180 adds, on the suite's own SQLite, which builds its schema
/// from the model: a row about another tenant's device or technician, and a second current token.
/// <c>TenantKeysMigrationTests</c> checks the same keys as the migration makes them on Postgres.
/// </summary>
public sealed class TenantKeysTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task ARowAboutAnotherTenantsDeviceOrTechnicianIsRefused()
    {
        var mine = await api.SeedTechnicianAsync();
        var theirs = await api.SeedTechnicianAsync();

        _ = await RefusedAsync(Token(mine.TenantId, theirs.DeviceId, used: true));
        _ = await RefusedAsync(Cost(mine.TenantId, theirs.DeviceId));
        _ = await RefusedAsync(Publish(mine.TenantId, mine.UserId, theirs.DeviceId));
        _ = await RefusedAsync(Publish(mine.TenantId, theirs.UserId, mine.DeviceId));

        // The same rows naming their own are written, and a cost may name no device.
        _ = await WriteAsync(Token(mine.TenantId, mine.DeviceId, used: true));
        _ = await WriteAsync(Cost(mine.TenantId, mine.DeviceId));
        _ = await WriteAsync(Cost(mine.TenantId, null));
        _ = await WriteAsync(Publish(mine.TenantId, mine.UserId, mine.DeviceId));
    }

    [Fact]
    public async Task ADeviceHasOneCurrentTokenAndAnyNumberWaitingOrRetired()
    {
        var (tenant, _, device) = await api.SeedTechnicianAsync();
        _ = await WriteAsync(Token(tenant, device, used: true));

        _ = await RefusedAsync(Token(tenant, device, used: true));

        _ = await WriteAsync(Token(tenant, device, used: false));
        _ = await WriteAsync(Token(tenant, device, used: false));
        _ = await WriteAsync(Token(tenant, device, used: true, retired: true));
        _ = await WriteAsync(Token(tenant, device, used: true, retired: true));
        Assert.Equal(5, await api.UseAsync(db => db.DeviceTokens.CountAsync(t => t.DeviceId == device)));
    }

    private static DeviceToken Token(Guid tenant, Guid device, bool used, bool retired = false) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant,
        DeviceId = device,
        TokenHash = DeviceTokens.Hash(DeviceTokens.Create()),
        IssuedAt = DateTimeOffset.UtcNow,
        FirstUsedAt = used ? DateTimeOffset.UtcNow : null,
        RetiredAt = retired ? DateTimeOffset.UtcNow : null,
    };

    private static DraftCost Cost(Guid tenant, Guid? device) =>
        new() { Id = Guid.NewGuid(), TenantId = tenant, DeviceId = device, SessionId = "s-1", Provider = "gemini", CostUsd = 0.01m, At = DateTimeOffset.UtcNow };

    private static PublishEvent Publish(Guid tenant, Guid user, Guid device) =>
        new() { Id = Guid.NewGuid(), TenantId = tenant, UserId = user, DeviceId = device, At = DateTimeOffset.UtcNow, SessionId = "s-1", TicketId = "10042", NoteType = "internal", Destinations = "ticket_note", Landed = 1 };

    private Task<int> WriteAsync(object row) => api.UseAsync(db =>
    {
        _ = db.Add(row);
        return db.SaveChangesAsync(TestContext.Current.CancellationToken);
    });

    private Task<DbUpdateException> RefusedAsync(object row) => Assert.ThrowsAsync<DbUpdateException>(() => WriteAsync(row));
}
