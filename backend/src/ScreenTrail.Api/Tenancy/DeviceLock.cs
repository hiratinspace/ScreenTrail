using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Tenancy;

/// <summary>
/// The lock a device's token exchange runs under (ST-181): the device's own row, taken as the first
/// statement of the transaction, so the exchanges of one device take turns and each reads the device's
/// tokens only after the one before it has committed. Exchanges of different devices do not wait for each
/// other.
///
/// Where it stands in the lock order (<see cref="TenantLock"/>): <b>the tenant's row, then the device's
/// row, then the device's tokens</b>. An exchange takes no tenant lock. Offboarding, which holds the
/// tenant's and deletes the tokens, takes every device's lock in between (<see cref="TakeAllAsync"/>), so
/// it and an exchange never each hold a row the other waits for.
/// </summary>
public static class DeviceLock
{
    /// <summary>
    /// Locks the device's row until the current transaction ends, by writing it unchanged
    /// (<c>UPDATE devices SET Name = Name</c>), as <see cref="TenantLock.TakeAsync"/> does for a tenant.
    ///
    /// <b>Do not remove this as a no-op.</b> On Postgres it is what stops two exchanges of one device from
    /// both reading the same token as unused; on SQLite, where the transaction alone serialises, the tests
    /// would not notice it gone. <c>DeviceTokenRaceTests</c> checks it is the first statement of the
    /// transaction, and <c>PostgresDeviceTokenRaceTests</c> runs the races against a real Postgres.
    /// </summary>
    /// <returns>False when there is no such device (its tenant was offboarded since it was read).</returns>
    public static async Task<bool> TakeAsync(ScreenTrailContext db, Guid deviceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        RequireTransaction(db);
        var rows = await db.Devices.Where(d => d.Id == deviceId).ExecuteUpdateAsync(set => set.SetProperty(d => d.Name, d => d.Name), ct).ConfigureAwait(false);
        return rows == 1;
    }

    /// <summary>The same for every device of a tenant, for the caller that already holds the tenant's lock.</summary>
    public static async Task TakeAllAsync(ScreenTrailContext db, Guid tenantId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        RequireTransaction(db);
        _ = await db.Devices.Where(d => d.TenantId == tenantId).ExecuteUpdateAsync(set => set.SetProperty(d => d.Name, d => d.Name), ct).ConfigureAwait(false);
    }

    private static void RequireTransaction(ScreenTrailContext db)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A device's row lock lasts only as long as a transaction; take it inside one.");
        }
    }
}
