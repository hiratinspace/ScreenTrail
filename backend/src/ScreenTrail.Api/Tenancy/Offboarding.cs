using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Tenancy;

/// <param name="Rows">How many rows went, across every table, so the receipt can say so.</param>
/// <param name="Found">False when there was no such tenant, so nothing was deleted (D-09).</param>
public sealed record Offboarded(Guid TenantId, int Rows, bool Found = true);

/// <summary>
/// Tenant offboarding (ST-010 AC4): every row of the tenant, in every table, in one transaction, the
/// credentials in the vault included, since a sealed credential with no tenant is a credential nobody
/// can rotate. Nothing is kept; a tenant that comes back starts again. The receipt email waits for a mail
/// provider; the CLI prints the count instead.
/// </summary>
public static class Offboarding
{
    public static async Task<Offboarded> DeleteTenantAsync(ScreenTrailContext db, Guid tenantId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        // The tenant's row first, the order activation takes its locks in (TenantLock), so an activation
        // and an offboarding of one tenant queue rather than each holding a row the other waits for.
        // No such tenant (never was, or offboarded since the operator looked) is not a tenant offboarded.
        if (!await TenantLock.TakeAsync(db, tenantId, ct).ConfigureAwait(false))
        {
            return new Offboarded(tenantId, 0, Found: false);
        }

        // Then every device's row, before its tokens are deleted: the order a token exchange takes them in
        // (DeviceLock), so an exchange in flight finishes first and one that starts now waits and finds
        // no device.
        await DeviceLock.TakeAllAsync(db, tenantId, ct).ConfigureAwait(false);

        var rows = 0;
        rows += await db.PublishEvents.Where(p => p.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.DraftCosts.Where(c => c.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.SessionMetrics.Where(m => m.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.Policies.Where(p => p.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.CompanyMappings.Where(m => m.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.IntegrationChanges.Where(c => c.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.Integrations.Where(i => i.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.Invites.Where(i => i.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.DeviceTokens.Where(t => t.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.Devices.Where(d => d.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.Users.Where(u => u.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.Owners.Where(o => o.TenantId == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        rows += await db.Tenants.Where(t => t.Id == tenantId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new Offboarded(tenantId, rows);
    }

    /// <summary>
    /// What <see cref="DeleteTenantAsync"/> would delete, table by table, for the operator to read before
    /// confirming (D-09). The same tables in the same order.
    /// </summary>
    public static async Task<IReadOnlyList<(string Table, int Rows)>> CountRowsAsync(ScreenTrailContext db, Guid tenantId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return
        [
            ("publish_events", await db.PublishEvents.CountAsync(p => p.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("draft_costs", await db.DraftCosts.CountAsync(c => c.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("session_metrics", await db.SessionMetrics.CountAsync(m => m.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("policies", await db.Policies.CountAsync(p => p.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("company_mappings", await db.CompanyMappings.CountAsync(m => m.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("integration_changes", await db.IntegrationChanges.CountAsync(c => c.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("integrations", await db.Integrations.CountAsync(i => i.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("invites", await db.Invites.CountAsync(i => i.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("device_tokens", await db.DeviceTokens.CountAsync(t => t.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("devices", await db.Devices.CountAsync(d => d.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("users", await db.Users.CountAsync(u => u.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("owners", await db.Owners.CountAsync(o => o.TenantId == tenantId, ct).ConfigureAwait(false)),
            ("tenants", await db.Tenants.CountAsync(t => t.Id == tenantId, ct).ConfigureAwait(false)),
        ];
    }
}
