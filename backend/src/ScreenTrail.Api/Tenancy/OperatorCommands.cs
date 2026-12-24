using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;

namespace ScreenTrail.Api.Tenancy;

/// <summary>
/// The operator's <c>--invite</c> and <c>--offboard-tenant</c> (ST-010), out of <c>Program.cs</c> so they
/// can be tested (D-09). Each writes what it did to <c>output</c>, a refusal to <c>error</c>, and returns
/// the exit code the process ends with: 0 when it did what was asked, 1 when the tenant named does not
/// exist, 2 when the input was refused or the offboarding was not confirmed. A refusal writes nothing.
/// </summary>
public static class OperatorCommands
{
    /// <summary>Seats a tenant made with <c>new:Name</c> starts with when none are given, as signup's default (<c>Admin:NewTenantSeats</c>).</summary>
    public const int DefaultSeats = 5;

    /// <summary>The most seats <c>new:Name:seats</c> takes, the bound <c>Admin:NewTenantSeats</c> is held to.</summary>
    public const int MaxSeats = 1000;

    /// <summary>The width of a tenant's name and an invite's display name in the database.</summary>
    public const int MaxNameLength = 200;

    public const string InviteUsage = "--invite <tenant-id | new:Name[:seats]> <email> [display name]";

    public const string OffboardUsage = "--offboard-tenant <tenant-id> [--confirm <tenant name>]";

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
            if (parts.Length > 2 && !(int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out seats) && seats is >= 1 and <= MaxSeats))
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
    /// Sets how many devices a tenant may have active, 1 to <see cref="MaxSeats"/>.
    /// </summary>
    public static Task<int> SetSeatsAsync(
        ScreenTrailContext db,
        string? tenantId,
        string? seats,
        TextWriter output,
        TextWriter error,
        CancellationToken ct = default) => throw new NotImplementedException();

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
}
