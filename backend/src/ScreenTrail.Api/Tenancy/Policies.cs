using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Tenancy;

/// <summary>
/// The tenant's policy rows (ST-047): every change is a new row with a new version, so a session's
/// audit log can name the policy it ran under and an admin can see what changed when. The latest row
/// is the policy; none means the defaults.
/// </summary>
public static class Policies
{
    public const string DefaultVersion = "default";

    /// <summary>The version's resolution: two rows in the same millisecond would share a version.</summary>
    private static DateTimeOffset ToMillisecond(DateTimeOffset at) =>
        new(at.UtcTicks - (at.UtcTicks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero);

    public static Task<Policy?> LatestAsync(ScreenTrailContext db, Guid tenantId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Policies.Where(p => p.TenantId == tenantId).OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Version).FirstOrDefaultAsync(ct);
    }

    public static Task<Policy> SetAsync(ScreenTrailContext db, Guid tenantId, int retentionDays, bool localOnly, bool localOnlyLocked, bool captureAllWindows, TimeProvider time, CancellationToken ct = default) =>
        SetAsync(db, tenantId, retentionDays, localOnly, localOnlyLocked, captureAllWindows, null, null, null, null, null, time, ct);

    public static Task<Policy> SetAsync(ScreenTrailContext db, Guid tenantId, int retentionDays, bool localOnly, bool localOnlyLocked, bool captureAllWindows, UpdateSettings updates, TimeProvider time, CancellationToken ct = default) =>
        SetAsync(db, tenantId, retentionDays, localOnly, localOnlyLocked, captureAllWindows, updates, null, null, null, null, time, ct);

    /// <summary>ST-113's update fields, as an admin sets them. The defaults are the client's own.</summary>
    /// <param name="Channel">"stable" or "pilot"; anything else is refused.</param>
    /// <param name="CheckHours">0 to 168; 0 turns update checks off.</param>
    public sealed record UpdateSettings(string Channel = "stable", bool ChannelLocked = false, int CheckHours = 24, bool UnderLocalOnly = false);

    /// <summary>
    /// How a session's time becomes a time entry (ST-187): rounded up to a whole number of increments, and
    /// never less than the shortest entry. The defaults are the client's own.
    /// </summary>
    public sealed record TimeEntrySettings(int IncrementMinutes = 15, int MinimumMinutes = 15)
    {
        public const int IncrementMin = 1;

        /// <summary>An hour: the longest step anybody bills in.</summary>
        public const int IncrementMax = 60;

        /// <summary>Half a working day, for a call-out charge. 0 is no shortest entry.</summary>
        public const int MinimumMax = 240;

        /// <summary>
        /// Why these cannot be set, in words for whoever set them, or null. The shortest entry is a whole
        /// number of increments, so the shortest entry a customer is billed is the number that was typed:
        /// 15 in steps of 6 would be entered as 18.
        /// </summary>
        public string? Problem()
        {
            if (IncrementMinutes is < IncrementMin or > IncrementMax)
            {
                return string.Create(CultureInfo.InvariantCulture, $"Round time entries up to a multiple of {IncrementMin} to {IncrementMax} minutes.");
            }

            if (MinimumMinutes is < 0 or > MinimumMax)
            {
                return string.Create(CultureInfo.InvariantCulture, $"The shortest time entry is 0 to {MinimumMax} minutes. 0 sets none.");
            }

            var below = MinimumMinutes - (MinimumMinutes % IncrementMinutes);
            if (below == MinimumMinutes)
            {
                return null;
            }

            int[] near = [.. new[] { 0, below, below + IncrementMinutes }.Distinct().Where(m => m <= MinimumMax)];
            var choices = near.Length == 1 ? "0" : $"{string.Join(", ", near[..^1])} or {near[^1]}";
            return string.Create(CultureInfo.InvariantCulture, $"When time is rounded up to a multiple of {IncrementMinutes} minutes, the shortest time entry can be {choices} minutes, not {MinimumMinutes}.");
        }
    }

    /// <summary>The shortest wait before a session is sent for drafting, in seconds, when nobody chose one (ST-190). The client's own.</summary>
    public const int SendHoldDefault = 30;

    /// <summary>The longest wait a client takes (<c>ClientSettings.MaxSendHoldSeconds</c>).</summary>
    public const int SendHoldMax = 120;

    /// <summary>Why this cannot be the shortest wait before sending (ST-190), in words for whoever set it, or null.</summary>
    public static string? SendHoldProblem(int seconds) => seconds is >= 0 and <= SendHoldMax
        ? null
        : string.Create(CultureInfo.InvariantCulture, $"The shortest wait before a session is sent for drafting is 0 to {SendHoldMax} seconds. 0 sets none.");

    /// <summary>
    /// The masking rules every PC of the tenant keeps on (ST-192), one for each switch the client has. False
    /// requires nothing and turns nothing off: the rule is then the technician's, and an installed client
    /// keeps the first four on by itself.
    /// </summary>
    public sealed record MaskingSettings(bool Ssn = true, bool Cards = true, bool ApiKeys = true, bool Passwords = true, bool Emails = false);

    /// <summary>
    /// Writes a new row from the latest one. <paramref name="updates"/>, <paramref name="timeEntries"/>,
    /// <paramref name="sendHoldSeconds"/>, <paramref name="masking"/> or <paramref name="reviewBeforeDrafting"/> left null keep the latest
    /// row's values (ST-187), so a caller that knows some of the policy never puts the rest back to its defaults.
    /// </summary>
    /// <exception cref="ArgumentException">An update channel, a rounding or a wait that cannot be set. Nothing is written.</exception>
    public static async Task<Policy> SetAsync(ScreenTrailContext db, Guid tenantId, int retentionDays, bool localOnly, bool localOnlyLocked, bool captureAllWindows, UpdateSettings? updates, TimeEntrySettings? timeEntries, int? sendHoldSeconds, MaskingSettings? masking, bool? reviewBeforeDrafting, TimeProvider time, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(time);
        if (updates is { Channel: not ("stable" or "pilot") })
        {
            throw new ArgumentException("The update channel is stable or pilot.", nameof(updates));
        }

        if (timeEntries?.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(timeEntries));
        }

        if (sendHoldSeconds is { } hold && SendHoldProblem(hold) is { } holdProblem)
        {
            throw new ArgumentException(holdProblem, nameof(sendHoldSeconds));
        }

        // A version is the time to the millisecond, and two saves from the web admin can land in the same
        // one (a double click). Each new row is at least a millisecond after the latest, so its version is
        // new and it sorts last (ST-099). Two saves that are truly concurrent both read the same latest
        // and pick the same version; the unique index lets one through, and the other goes again once
        // from the new latest. A second collision is a conflict the caller answers as one.
        for (var attempt = 1; ; attempt++)
        {
            var now = ToMillisecond(time.GetUtcNow());
            var latest = await LatestAsync(db, tenantId, ct).ConfigureAwait(false);
            if (latest is not null && now <= ToMillisecond(latest.CreatedAt))
            {
                now = ToMillisecond(latest.CreatedAt).AddMilliseconds(1);
            }

            // A tenant with no row yet has the defaults, which are the entity's own.
            var from = latest ?? new Policy { Version = DefaultVersion };
            var policy = new Policy
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Version = "p" + now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture),
                RetentionDays = Math.Clamp(retentionDays, 1, 365),
                LocalOnly = localOnly,
                LocalOnlyLocked = localOnlyLocked,
                CaptureAllWindows = captureAllWindows,
                UpdateChannel = updates?.Channel ?? from.UpdateChannel,
                UpdateChannelLocked = updates?.ChannelLocked ?? from.UpdateChannelLocked,
                UpdateCheckHours = Math.Clamp(updates?.CheckHours ?? from.UpdateCheckHours, 0, 168),
                UpdateChecksUnderLocalOnly = updates?.UnderLocalOnly ?? from.UpdateChecksUnderLocalOnly,
                TimeIncrementMinutes = timeEntries?.IncrementMinutes ?? from.TimeIncrementMinutes,
                TimeMinimumMinutes = timeEntries?.MinimumMinutes ?? from.TimeMinimumMinutes,
                RedactSsnRequired = masking?.Ssn ?? from.RedactSsnRequired,
                RedactCardsRequired = masking?.Cards ?? from.RedactCardsRequired,
                RedactApiKeysRequired = masking?.ApiKeys ?? from.RedactApiKeysRequired,
                RedactPasswordsRequired = masking?.Passwords ?? from.RedactPasswordsRequired,
                RedactEmailsRequired = masking?.Emails ?? from.RedactEmailsRequired,
                ReviewBeforeDrafting = reviewBeforeDrafting ?? from.ReviewBeforeDrafting,
                SendHoldSeconds = sendHoldSeconds ?? from.SendHoldSeconds,
                CreatedAt = now,
            };
            db.Policies.Add(policy);
            try
            {
                _ = await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return policy;
            }
            catch (DbUpdateException)
            {
                db.Entry(policy).State = EntityState.Detached;
                var taken = await db.Policies.AsNoTracking().AnyAsync(p => p.TenantId == tenantId && p.Version == policy.Version, ct).ConfigureAwait(false);
                if (!taken)
                {
                    // Not a version collision: the error it is.
                    throw;
                }

                if (attempt >= 2)
                {
                    throw new PolicyVersionConflictException();
                }
            }
        }
    }
}

/// <summary>Another save took this policy's version twice running. The caller says so and asks for another try.</summary>
public sealed class PolicyVersionConflictException : Exception
{
    public PolicyVersionConflictException()
        : base("Another policy change was saved at the same moment.")
    {
    }

    public PolicyVersionConflictException(string message)
        : base(message)
    {
    }

    public PolicyVersionConflictException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
