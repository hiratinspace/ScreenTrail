using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Auth;

/// <summary>Why a device was revoked, as <see cref="Device.RevokedReason"/> holds it.</summary>
public static class DeviceRevocation
{
    /// <summary>The owner revoked this device.</summary>
    public const string Owner = "owner";

    /// <summary>The owner switched the device's technician off.</summary>
    public const string TechnicianOff = "technician_off";

    /// <summary>A refresh token the device had already replaced was presented (<see cref="TokenRotation.Revoke"/>).</summary>
    public const string TokenReused = "token_reused";

    /// <summary>The device had not exchanged its token for <see cref="DeviceOptions.IdleSignOutDays"/> days.</summary>
    public const string Idle = "idle";
}

/// <summary>How an exchange ended. Only <see cref="SignedIn"/> carries anything a caller is given.</summary>
public enum ExchangeResult
{
    /// <summary>401: not a token of a device that may sign in.</summary>
    Refused,

    /// <summary>403 <c>tenant_suspended</c>: a good token while the tenant is paused. Nothing is issued.</summary>
    Paused,

    /// <summary>429: this device has exchanged as often as it may for now.</summary>
    Limited,

    /// <summary>409 <c>token_replaced</c>: the token was replaced moments ago. Nothing changed; the device asks again with the token it holds.</summary>
    JustReplaced,

    /// <summary>426 <c>client_too_old</c>: the version is below the deployment's floor. The device keeps its token and counts as seen.</summary>
    TooOld,

    SignedIn,
}

/// <param name="RefreshToken">The device's next refresh token, or null when none was issued (<see cref="TokenRotation.Off"/>).</param>
/// <param name="RetryAfter">With <see cref="ExchangeResult.Limited"/>, how long until there is room.</param>
public sealed record ExchangeOutcome(ExchangeResult Result, Guid TenantId = default, Guid UserId = default, Guid DeviceId = default, string? RefreshToken = null, TimeSpan RetryAfter = default);

/// <summary>
/// The exchange of a device's refresh token (ST-181).
///
/// <b>Each exchange answers with the device's next refresh token, and the one presented stays good until
/// the device has presented the next.</b> A device's tokens are rows of <see cref="DeviceToken"/>:
/// <list type="bullet">
/// <item><b>current</b>: the last one the device proved it holds (presented, not replaced). Exactly one.</item>
/// <item><b>waiting</b>: issued in an answer and not presented yet. At most <see cref="MostWaiting"/>.</item>
/// <item><b>replaced</b>: everything else, kept <see cref="KeepReplaced"/> so that presenting one is noticed.</item>
/// </list>
/// Presenting the current token issues a waiting one. Presenting a waiting token makes it the current one
/// and replaces the old current and every other waiting token, then issues the next. So an answer that
/// never arrived, a token file that could not be written and a client that never stores the new token all
/// leave the device holding a token that still works, for as long as it likes: there is no time limit on
/// the old token. What a device that keeps up never presents is a replaced token, and that is what
/// <see cref="TokenRotation"/> decides about.
///
/// <b>One transaction under the device's row lock</b> (<see cref="DeviceLock"/>): every decision is made
/// on what is read after the lock is held, so two exchanges of one device at the same moment take turns.
/// A token is in an answer only after its row is committed.
///
/// <see cref="Device.TokenHash"/> is still written: the hash of the newest token issued, or under
/// <see cref="TokenRotation.Off"/> of the token presented. A build from before this table reads only that
/// column, and a device such a build activated has no rows here; its first exchange gives it one.
///
/// Nothing here logs a token or a hash (INV-10): a line names the device and its tenant by id.
/// </summary>
public static partial class DeviceTokenExchange
{
    /// <summary>Tokens issued and not yet presented that one device may have. The oldest past this is replaced unseen.</summary>
    public const int MostWaiting = 4;

    /// <summary>How long a replaced token stays on record. Presented after that, it is a token nobody issued.</summary>
    public static readonly TimeSpan KeepReplaced = TimeSpan.FromDays(90);

    /// <summary>
    /// How long after a token was replaced presenting it changes nothing and marks nothing. A request can
    /// be on its way while the same device, restarted, signs in twice more; it then arrives with a token
    /// replaced a moment ago. The answer is 409 and no token, so a copy gains nothing from the window, and
    /// a device that still holds the replaced token asks again later and is then answered by the mode.
    /// </summary>
    public static readonly TimeSpan JustReplacedGrace = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Exchanges by one device: 12 in ten minutes. The client exchanges every 50 minutes, every 5 after a
    /// failure and once for a publish that finds its access token run out, so this is six times its
    /// busiest ten minutes. It is what bounds the rows one token holder can add.
    /// </summary>
    public static readonly RequestBudget Budget = new("device-exchange", LimitScope.Caller, 12, TimeSpan.FromMinutes(10), wait =>
        $"This PC has signed in more often in the last ten minutes than ScreenTrail allows. Wait {CallerLimits.Seconds(wait)}, then try again.");

    private static readonly ExchangeOutcome Refused = new(ExchangeResult.Refused);

    /// <param name="refreshToken">Well-formed (<see cref="DeviceTokens.IsWellFormed"/>); the caller has refused anything else.</param>
    /// <param name="clientVersion">The version the client stated, parsed (<see cref="ClientVersionFloor.Read"/>), or null when it stated none.</param>
    /// <param name="floor">The lowest version served (<see cref="ClientOptions.Floor"/>), or null for no floor.</param>
    public static async Task<ExchangeOutcome> RunAsync(
        ScreenTrailContext db,
        DeviceOptions options,
        CallerLimits limits,
        TimeProvider time,
        ILogger logger,
        string refreshToken,
        Version? clientVersion,
        Version? floor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(time);
        var rotation = options.Rotation;
        var hash = DeviceTokens.Hash(refreshToken);

        // Whose token it is, before any lock: by its own row, or by the column a build from before the
        // table wrote. Nothing is decided on this read except which device's lock to take.
        var owner = await db.DeviceTokens.AsNoTracking().Where(t => t.TokenHash == hash).Select(t => new { t.DeviceId, t.TenantId }).SingleOrDefaultAsync(ct).ConfigureAwait(false)
            ?? await db.Devices.AsNoTracking().Where(d => d.TokenHash == hash).Select(d => new { DeviceId = d.Id, d.TenantId }).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (owner is null)
        {
            return Refused;
        }

        if (limits.TryTake(owner.TenantId, owner.DeviceId, [Budget]) is { } over)
        {
            return new ExchangeOutcome(ExchangeResult.Limited, RetryAfter: over.Wait);
        }

        // Left by any return below without a commit, the transaction rolls back when it is disposed.
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (!await DeviceLock.TakeAsync(db, owner.DeviceId, ct).ConfigureAwait(false))
        {
            return Refused;
        }

        // Everything from here is read under the lock, so it is what this exchange is held to.
        var device = await db.Devices.AsNoTracking()
            .Where(d => d.Id == owner.DeviceId)
            .Select(d => new
            {
                d.TenantId,
                d.UserId,
                d.TokenHash,
                d.ActivatedAt,
                d.LastSeenAt,
                d.RevokedAt,
                TenantExists = db.Tenants.Any(t => t.Id == d.TenantId),
                TenantDisabled = db.Tenants.Any(t => t.Id == d.TenantId && t.DisabledAt != null),
                TechnicianExists = db.Users.Any(u => u.Id == d.UserId && u.TenantId == d.TenantId),
                TechnicianDisabled = db.Users.Any(u => u.Id == d.UserId && u.TenantId == d.TenantId && u.DisabledAt != null),
            })
            .SingleAsync(ct)
            .ConfigureAwait(false);
        if (device.RevokedAt is not null || !device.TenantExists || !device.TechnicianExists || (device.TenantDisabled && device.TechnicianDisabled))
        {
            return Refused;
        }

        var presented = await db.DeviceTokens.AsNoTracking()
            .Where(t => t.TokenHash == hash && t.DeviceId == owner.DeviceId)
            .Select(t => new { t.Id, t.FirstUsedAt, t.RetiredAt })
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);

        // A device with no token rows was activated by a build that writes only the column, and the
        // column's token is its one token. With rotation off the column is honoured as that build
        // honours it, rows or no rows.
        var inColumn = DeviceTokens.Matches(hash, device.TokenHash);
        var adopt = presented is null && inColumn && rotation != TokenRotation.Off
            && !await db.DeviceTokens.AnyAsync(t => t.DeviceId == owner.DeviceId, ct).ConfigureAwait(false);
        if (presented is null && !adopt && !(inColumn && rotation == TokenRotation.Off))
        {
            return Refused;
        }

        var now = time.GetUtcNow();
        var thisDevice = db.Devices.Where(d => d.Id == owner.DeviceId);

        // The holder of a good refresh token in a paused tenant is told so and keeps it (ST-171). Nothing
        // is issued or replaced, and the device counts as seen, so the pause is not later read as idleness.
        if (device.TenantDisabled)
        {
            _ = await thisDevice.ExecuteUpdateAsync(set => set.SetProperty(d => d.LastSeenAt, now), ct).ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return new ExchangeOutcome(ExchangeResult.Paused);
        }

        if (options.IdleLimit is { } limit && (device.LastSeenAt ?? device.ActivatedAt) < now - limit)
        {
            _ = await thisDevice.ExecuteUpdateAsync(
                set => set.SetProperty(d => d.RevokedAt, now).SetProperty(d => d.RevokedReason, DeviceRevocation.Idle), ct).ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            SignedOutIdle(logger, owner.DeviceId, device.TenantId, options.IdleSignOutDays);
            return Refused;
        }

        var version = clientVersion?.ToString(3);

        // Told to update, and nothing is issued or replaced. It counts as seen, so a PC in daily use that
        // is updated months later is not then signed out as idle.
        if (floor is not null && (clientVersion is null || clientVersion < floor))
        {
            _ = await thisDevice.ExecuteUpdateAsync(
                set => set.SetProperty(d => d.LastSeenAt, now).SetProperty(d => d.ClientVersion, version), ct).ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return new ExchangeOutcome(ExchangeResult.TooOld, DeviceId: owner.DeviceId);
        }

        if (rotation == TokenRotation.Off)
        {
            // No token row is read for a decision or written: whatever the device holds keeps working,
            // and the column names it, which is all a build from before the table needs.
            _ = await thisDevice.ExecuteUpdateAsync(
                set => set.SetProperty(d => d.LastSeenAt, now).SetProperty(d => d.TokenHash, hash).SetProperty(d => d.ClientVersion, version), ct).ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return new ExchangeOutcome(ExchangeResult.SignedIn, device.TenantId, device.UserId, owner.DeviceId);
        }

        var reused = false;
        if (presented is null)
        {
            db.DeviceTokens.Add(new DeviceToken { Id = Guid.NewGuid(), TenantId = device.TenantId, DeviceId = owner.DeviceId, TokenHash = hash, IssuedAt = device.ActivatedAt, FirstUsedAt = now });
        }
        else if (presented.RetiredAt is { } replacedAt)
        {
            if (now - replacedAt < JustReplacedGrace)
            {
                return new ExchangeOutcome(ExchangeResult.JustReplaced);
            }

            if (rotation == TokenRotation.Revoke)
            {
                _ = await thisDevice.ExecuteUpdateAsync(
                    set => set.SetProperty(d => d.RevokedAt, now).SetProperty(d => d.RevokedReason, DeviceRevocation.TokenReused).SetProperty(d => d.TokenReuseSeenAt, now),
                    ct).ConfigureAwait(false);
                await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                ReplacedTokenPresented(logger, owner.DeviceId, device.TenantId, "revoked");
                return Refused;
            }

            // Report: the device's row says when, and the exchange goes on as if the token were current.
            reused = true;
        }
        else if (presented.FirstUsedAt is null)
        {
            // A waiting token, presented: the device holds it, so it is the current one from now. The
            // others go first, in a statement of their own, so the index that allows one current token
            // per device never sees two.
            _ = await db.DeviceTokens
                .Where(t => t.DeviceId == owner.DeviceId && t.RetiredAt == null && t.Id != presented.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.RetiredAt, now), ct).ConfigureAwait(false);
            _ = await db.DeviceTokens
                .Where(t => t.Id == presented.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.FirstUsedAt, now), ct).ConfigureAwait(false);
        }

        var next = DeviceTokens.Create();
        var nextHash = DeviceTokens.Hash(next);
        db.DeviceTokens.Add(new DeviceToken { Id = Guid.NewGuid(), TenantId = device.TenantId, DeviceId = owner.DeviceId, TokenHash = nextHash, IssuedAt = now });
        _ = await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Room for MostWaiting. One past that is replaced, not deleted, so that presenting it later is
        // still noticed: asking many times does not make an issued token forgotten.
        var waiting = await db.DeviceTokens.AsNoTracking()
            .Where(t => t.DeviceId == owner.DeviceId && t.RetiredAt == null && t.FirstUsedAt == null && t.TokenHash != nextHash)
            .OrderByDescending(t => t.IssuedAt)
            .Select(t => t.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (waiting.Count > MostWaiting - 1)
        {
            var oldest = waiting.Skip(MostWaiting - 1).ToList();
            _ = await db.DeviceTokens.Where(t => oldest.Contains(t.Id)).ExecuteUpdateAsync(set => set.SetProperty(t => t.RetiredAt, now), ct).ConfigureAwait(false);
        }

        var forgetBefore = now - KeepReplaced;
        _ = await db.DeviceTokens.Where(t => t.DeviceId == owner.DeviceId && t.RetiredAt != null && t.RetiredAt < forgetBefore).ExecuteDeleteAsync(ct).ConfigureAwait(false);

        _ = reused
            ? await thisDevice.ExecuteUpdateAsync(
                set => set.SetProperty(d => d.LastSeenAt, now).SetProperty(d => d.TokenHash, nextHash).SetProperty(d => d.ClientVersion, version).SetProperty(d => d.TokenReuseSeenAt, now),
                ct).ConfigureAwait(false)
            : await thisDevice.ExecuteUpdateAsync(
                set => set.SetProperty(d => d.LastSeenAt, now).SetProperty(d => d.TokenHash, nextHash).SetProperty(d => d.ClientVersion, version), ct).ConfigureAwait(false);

        // Not cancellable, as activation's is not: once the commit is sent it may land whatever happens
        // to the request. A caller who gave up then simply never sees this answer, and the token it
        // presented still works.
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        if (reused)
        {
            ReplacedTokenPresented(logger, owner.DeviceId, device.TenantId, "reported");
        }

        return new ExchangeOutcome(ExchangeResult.SignedIn, device.TenantId, device.UserId, owner.DeviceId, next);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Device {DeviceId} of tenant {TenantId} presented a refresh token it had already replaced ({Action}).")]
    private static partial void ReplacedTokenPresented(ILogger logger, Guid deviceId, Guid tenantId, string action);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {DeviceId} of tenant {TenantId} was signed out after {Days} days without an exchange.")]
    private static partial void SignedOutIdle(ILogger logger, Guid deviceId, Guid tenantId, int days);
}
