using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Tests;

/// <summary>
/// A tenant for a test that needs only its id. Every tenant-owned row is a key to its tenant (ST-180), so
/// an id nobody made is refused by the database here as it is in a deployment.
/// </summary>
internal static class SeedTenants
{
    public static async Task<Guid> NewTenantAsync(this ScreenTrailContext db)
    {
        var id = Guid.NewGuid();
        await db.AddTenantsAsync(id);
        return id;
    }

    public static async Task AddTenantsAsync(this ScreenTrailContext db, params Guid[] ids)
    {
        db.Tenants.AddRange(ids.Select(id => new Tenant { Id = id, Name = "Seeded IT", Seats = 5, CreatedAt = DateTimeOffset.UtcNow }));
        _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
