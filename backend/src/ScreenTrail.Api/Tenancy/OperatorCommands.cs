using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;

namespace ScreenTrail.Api.Tenancy;

/// <summary>
/// The operator's <c>--invite</c> and <c>--offboard-tenant</c> (ST-010) <c>--set-seats</c> (ST-161),
/// <c>--suspend-tenant</c> and <c>--resume-tenant</c> (ST-171),
/// out of <c>Program.cs</c> so they can be tested (D-09). Each writes what it did to <c>output</c>, a refusal to <c>error</c>, and returns
/// the exit code the process ends with: 0 when it did what was asked, 1 when the tenant named does not
/// exist, 2 when the input was refused or the offboarding was not confirmed. A refusal writes nothing.
/// </summary>
public static class OperatorCommands
{
    /// <summary>Seats a tenant made with <c>new:Name</c> starts with when none are given, as signup's default (<c>Admin:NewTenantSeats</c>).</summary>
    public const int DefaultSeats = 5;

    /// <summary>The most seats <c>new:Name:seats</c> and <c>--set-seats</c> take, the bound <c>Admin:NewTenantSeats</c> is held to.</summary>
    public const int MaxSeats = 1000;

    /// <summary>The width of a tenant's name and an invite's display name in the database.</summary>
    public const int MaxNameLength = 200;

    public const string InviteUsage = "--invite <tenant-id | new:Name[:seats]> <email> [display name]";

    public const string OffboardUsage = "--offboard-tenant <tenant-id> [--confirm <tenant name>]";

    public const string SuspendUsage = "--suspend-tenant <tenant-id> --confirm <tenant name>";

    public const string ResumeUsage = "--resume-tenant <tenant-id>";

    public const string SetSeatsUsage = "--set-seats <tenant-id> <seats>";

    /// <summary>
    /// Issues an invite for a tenant, or for a new one (<c>new:Name[:seats]</c>), and prints its code once.
    /// The address is held to the web admin's rule and lower-cased as the web admin stores it, so one
    /// person is one user however their address was typed; the tenant must exist; a new tenant's seats
    /// are 1 to <see cref="MaxSeats"/>.
    /// </summary>
    public static async Task<int> InviteAsync(
        ScreenTrailContext db,
        string target,
        string email,
        string? displayName,
        TimeProvider time,
        TextWriter output,
        TextWriter error,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var address = email?.Trim().ToLowerInvariant();
        if (!AdminEndpoint.LooksLikeAnAddress(address))
        {
            await error.WriteLineAsync($"--invite: \"{email}\" is not an email address. Nothing was written.").ConfigureAwait(false);
            return 2;
        }

        var name = string.IsNullOrWhiteSpace(displayName) ? address : displayName.Trim();
        if (name.Length > MaxNameLength)
        {
            await error.WriteLineAsync($"--invite: the display name can be up to {MaxNameLength} characters. Nothing was written.").ConfigureAwait(false);
            return 2;
        }

        Tenant? created = null;
        Guid tenantId;
        if (target.StartsWith("new:", StringComparison.Ordinal))
        {
            var parts = target.Split(':', 3);
            var tenantName = parts[1] is { Length: > 0 } given ? given.Trim() : "New tenant";
            if (tenantName.Length is 0 or > MaxNameLength)
            {
                await error.WriteLineAsync($"--invite: a tenant's name is 1 to {MaxNameLength} characters. Nothing was written.").ConfigureAwait(false);
                return 2;
            }

            var seats = DefaultSeats;
            if (parts.Length > 2 && !TryReadSeats(parts[2], out seats))
            {
                await error.WriteLineAsync($"--invite: seats are a whole number from 1 to {MaxSeats}, not \"{parts[2]}\". Nothing was written.").ConfigureAwait(false);
                return 2;
            }

            created = new Tenant { Id = Guid.NewGuid(), Name = tenantName, Seats = seats, CreatedAt = time.GetUtcNow() };
            db.Tenants.Add(created);
            _ = await db.SaveChangesAsync(ct).ConfigureAwait(false);
            tenantId = created.Id;
        }
        else if (!Guid.TryParse(target, out tenantId))
        {
            await error.WriteLineAsync($"--invite: \"{target}\" is not a tenant id or new:Name[:seats]. Usage: {InviteUsage}").ConfigureAwait(false);
            return 2;
        }
        else if (!await db.Tenants.AnyAsync(t => t.Id == tenantId, ct).ConfigureAwait(false))
        {
            await error.WriteLineAsync($"--invite: there is no tenant {tenantId}. Nothing was written.").ConfigureAwait(false);
            return 1;
        }

        if (created is not null)
        {
            await output.WriteLineAsync($"tenant  {created.Id}  {created.Name}  {created.Seats} seats").ConfigureAwait(false);
        }

        var issued = await Invites.CreateAsync(db, tenantId, address, name, time, ct).ConfigureAwait(false);
        await output.WriteLineAsync($"invite  {issued.Id}  for {address}  expires {issued.ExpiresAt:u}").ConfigureAwait(false);
        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteLineAsync($"code    {issued.Code}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Sets how many devices a tenant may have active, 1 to <see cref="MaxSeats"/>, and prints the old
    /// number, the new one and the devices in use. Fewer seats than devices in use is allowed and revokes
    /// none: activation refuses the next one until enough are revoked. Prints ids and numbers only (INV-10).
    /// </summary>
    public static async Task<int> SetSeatsAsync(
        ScreenTrailContext db,
        string? tenantId,
        string? seats,
        TextWriter output,
        TextWriter error,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (!Guid.TryParse(tenantId, out var id))
        {
            await error.WriteLineAsync($"--set-seats: the first value is not a tenant id. Nothing was written. Usage: {SetSeatsUsage}").ConfigureAwait(false);
            return 2;
        }

        if (!TryReadSeats(seats, out var wanted))
        {
            await error.WriteLineAsync($"--set-seats: seats are a whole number from 1 to {MaxSeats}. Nothing was written. Usage: {SetSeatsUsage}").ConfigureAwait(false);
            return 2;
        }

        // Under the tenant's row lock, as activation counts its seats: an activation at the same time is
        // either in the number printed or held to the new seats.
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (!await TenantLock.TakeAsync(db, id, ct).ConfigureAwait(false))
        {
            await error.WriteLineAsync($"--set-seats: there is no tenant {id}. Nothing was written.").ConfigureAwait(false);
            return 1;
        }

        var before = await db.Tenants.Where(t => t.Id == id).Select(t => t.Seats).SingleAsync(ct).ConfigureAwait(false);
        var inUse = await db.Devices.CountAsync(d => d.TenantId == id && d.RevokedAt == null, ct).ConfigureAwait(false);
        _ = await db.Tenants.Where(t => t.Id == id).ExecuteUpdateAsync(set => set.SetProperty(t => t.Seats, wanted), ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        var over = inUse > wanted ? $", over the new limit by {inUse - wanted}" : string.Empty;
        await output.WriteLineAsync($"tenant  {id}  seats {before} -> {wanted}  {inUse} in use{over}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Pauses a tenant, but only when <paramref name="confirm"/> is its name as stored. Its devices are
    /// refused from their next request and told why, its owner cannot sign in, and nothing is deleted or
    /// revoked. Without the name it prints the tenant and changes nothing.
    /// </summary>
    public static async Task<int> SuspendAsync(
        ScreenTrailContext db,
        string? tenantId,
        string? confirm,
        TimeProvider time,
        TextWriter output,
        TextWriter error,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var (tenant, exit) = await FindAsync(db, "--suspend-tenant", tenantId, SuspendUsage, error, ct).ConfigureAwait(false);
        if (tenant is null)
        {
            return exit;
        }

        if (!string.Equals(confirm, tenant.Name, StringComparison.Ordinal))
        {
            await output.WriteLineAsync($"tenant  {tenant.Id}  {tenant.Name}").ConfigureAwait(false);
            await output.WriteLineAsync(confirm is null
                ? $"Nothing was changed. To pause this tenant, run again with --confirm \"{tenant.Name}\"."
                : $"Nothing was changed: --confirm names \"{confirm}\", and this tenant is \"{tenant.Name}\".").ConfigureAwait(false);
            return 2;
        }

        var now = time.GetUtcNow();
        var changed = await db.Tenants.Where(t => t.Id == tenant.Id && t.DisabledAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.DisabledAt, now), ct).ConfigureAwait(false);
        await output.WriteLineAsync(changed == 1
            ? $"tenant  {tenant.Id}  suspended {now:u}. Nothing was deleted. To undo: --resume-tenant {tenant.Id}"
            : $"tenant  {tenant.Id}  already suspended").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Ends a pause. Devices sign in again by themselves, with no new invite.</summary>
    public static async Task<int> ResumeAsync(ScreenTrailContext db, string? tenantId, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var (tenant, exit) = await FindAsync(db, "--resume-tenant", tenantId, ResumeUsage, error, ct).ConfigureAwait(false);
        if (tenant is null)
        {
            return exit;
        }

        var changed = await db.Tenants.Where(t => t.Id == tenant.Id && t.DisabledAt != null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.DisabledAt, (DateTimeOffset?)null), ct).ConfigureAwait(false);
        await output.WriteLineAsync($"tenant  {tenant.Id}  {(changed == 1 ? "resumed" : "already active")}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>The tenant a switch names, or the exit code after saying why there is none.</summary>
    private static async Task<(Tenant? Tenant, int Exit)> FindAsync(ScreenTrailContext db, string name, string? tenantId, string usage, TextWriter error, CancellationToken ct)
    {
        if (!Guid.TryParse(tenantId, out var id))
        {
            await error.WriteLineAsync($"{name}: the first value is not a tenant id. Nothing was changed. Usage: {usage}").ConfigureAwait(false);
            return (null, 2);
        }

        if (await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false) is { } tenant)
        {
            return (tenant, 0);
        }

        await error.WriteLineAsync($"{name}: there is no tenant {id}. Nothing was changed.").ConfigureAwait(false);
        return (null, 1);
    }

    /// <summary>
    /// Deletes every row of a tenant, but only when <paramref name="confirm"/> is the tenant's name as
    /// stored. Without it, or with another name, it shows the tenant's name and the rows each table holds
    /// and deletes nothing. A tenant that does not exist is said to not exist, never "offboarded".
    /// </summary>
    public static async Task<int> OffboardAsync(
        ScreenTrailContext db,
        string tenantId,
        string? confirm,
        TextWriter output,
        TextWriter error,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (!Guid.TryParse(tenantId, out var id))
        {
            await error.WriteLineAsync($"--offboard-tenant: \"{tenantId}\" is not a tenant id. Usage: {OffboardUsage}").ConfigureAwait(false);
            return 2;
        }

        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == id).Select(t => new { t.Name }).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (tenant is null)
        {
            await error.WriteLineAsync($"--offboard-tenant: there is no tenant {id}. Nothing was deleted.").ConfigureAwait(false);
            return 1;
        }

        if (!string.Equals(confirm, tenant.Name, StringComparison.Ordinal))
        {
            await output.WriteLineAsync($"tenant  {id}  {tenant.Name}").ConfigureAwait(false);
            foreach (var (table, rows) in await Offboarding.CountRowsAsync(db, id, ct).ConfigureAwait(false))
            {
                await output.WriteLineAsync($"        {table}: {rows}").ConfigureAwait(false);
            }

            await output.WriteLineAsync(confirm is null
                ? $"Nothing was deleted. To delete every row of this tenant, run again with --confirm \"{tenant.Name}\"."
                : $"Nothing was deleted: --confirm names \"{confirm}\", and this tenant is \"{tenant.Name}\".").ConfigureAwait(false);
            return 2;
        }

        var gone = await Offboarding.DeleteTenantAsync(db, id, ct).ConfigureAwait(false);
        if (!gone.Found)
        {
            await error.WriteLineAsync($"--offboard-tenant: there is no tenant {id} any more. Nothing was deleted.").ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync($"offboarded {gone.TenantId}: {gone.Rows} row(s) deleted across every table").ConfigureAwait(false);
        return 0;
    }

    private static bool TryReadSeats(string? text, out int seats) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out seats) && seats is >= 1 and <= MaxSeats;
}
