using System.Globalization;
using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Tenancy;

/// <summary>
/// The operator's <c>--set-policy &lt;tenant-id&gt; key=value ...</c> (ST-047, ST-113) until the web admin
/// exists. It starts from the tenant's latest policy and changes only the fields it names (security review
/// D-02): a field left out keeps its value, where it used to be written back as its default, so setting
/// retention alone lifted a locked local-only.
///
/// An unknown key, a malformed value or a key given twice is refused and nothing is written. Turning
/// <c>locked</c> or <c>local-only</c> off where it is on is refused unless the arguments also hold
/// <c>--confirm-unlock</c>: devices leave local-only within the hour and drafting resumes.
/// </summary>
public static class PolicyArguments
{
    /// <summary>The operator's word that lifting a local-only lock is meant.</summary>
    public const string ConfirmUnlock = "--confirm-unlock";

    public const string Usage = "--set-policy <tenant-id> [retention=1-365] [local-only=true|false] [locked=true|false] [all-windows=true|false] [update-channel=stable|pilot] [update-channel-locked=true|false] [update-hours=0-168] [update-local-only=true|false] [time-increment=1-60] [time-minimum=0-240] [send-wait=0-120] [mask-ssn=true|false] [mask-cards=true|false] [mask-api-keys=true|false] [mask-passwords=true|false] [mask-emails=true|false] [review-before-drafting=true|false] [--confirm-unlock]";

    /// <summary>One field the new row changed, before and after, as the operator typed them.</summary>
    public sealed record Change(string Field, string Before, string After);

    /// <summary>The row written, or null when no field changed and nothing was written.</summary>
    public sealed record Result(Policy? Policy, IReadOnlyList<Change> Changes);

    private static readonly string[] Keys = ["retention", "local-only", "locked", "all-windows", "update-channel", "update-channel-locked", "update-hours", "update-local-only", "time-increment", "time-minimum", "send-wait", "mask-ssn", "mask-cards", "mask-api-keys", "mask-passwords", "mask-emails", "review-before-drafting"];

    /// <summary>The arguments after the tenant id that belong to the flag: up to the next other <c>--</c> option.</summary>
    public static IReadOnlyList<string> Of(IEnumerable<string> afterTenant) =>
        [.. afterTenant.TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal) || a == ConfirmUnlock)];

    /// <exception cref="ArgumentException">An argument the flag does not take, or a lock lifted without <see cref="ConfirmUnlock"/>. Nothing is written.</exception>
    public static async Task<Result> SetAsync(ScreenTrailContext db, Guid tenantId, IReadOnlyList<string> arguments, TimeProvider time, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(time);

        var confirmUnlock = false;
        var named = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var argument in arguments)
        {
            if (argument == ConfirmUnlock)
            {
                confirmUnlock = true;
                continue;
            }

            var parts = argument.Split('=', 2);
            var key = parts[0].ToLowerInvariant();
            if (parts.Length != 2 || Array.IndexOf(Keys, key) < 0)
            {
                throw new ArgumentException($"'{argument}' is not a setting this flag takes. Usage: {Usage}", nameof(arguments));
            }

            if (!named.TryAdd(key, parts[1]))
            {
                throw new ArgumentException($"'{key}' is given twice.", nameof(arguments));
            }
        }

        // No policy yet is the defaults a device already has: the same values GET /v1/policy answers.
        var latest = await Policies.LatestAsync(db, tenantId, ct).ConfigureAwait(false);
        var defaults = new Policies.UpdateSettings();
        var retention = latest?.RetentionDays ?? 7;
        var localOnly = latest?.LocalOnly ?? false;
        var locked = latest?.LocalOnlyLocked ?? false;
        var allWindows = latest?.CaptureAllWindows ?? false;
        var channel = latest?.UpdateChannel ?? defaults.Channel;
        var channelLocked = latest?.UpdateChannelLocked ?? defaults.ChannelLocked;
        var hours = latest?.UpdateCheckHours ?? defaults.CheckHours;
        var underLocalOnly = latest?.UpdateChecksUnderLocalOnly ?? defaults.UnderLocalOnly;

        var rounding = new Policies.TimeEntrySettings();
        rounding = new Policies.TimeEntrySettings(latest?.TimeIncrementMinutes ?? rounding.IncrementMinutes, latest?.TimeMinimumMinutes ?? rounding.MinimumMinutes);

        int? sendWait = null;

        // Unlike the wait, PCs follow these from an answer with no saved policy too, so the default is no change.
        var masking = latest is null
            ? new Policies.MaskingSettings()
            : new Policies.MaskingSettings(latest.RedactSsnRequired, latest.RedactCardsRequired, latest.RedactApiKeysRequired, latest.RedactPasswordsRequired, latest.RedactEmailsRequired);

        var review = latest?.ReviewBeforeDrafting ?? false;

        var changes = new List<Change>();
        void Note(string field, object before, object after)
        {
            var b = Text(before);
            var a = Text(after);
            if (b != a)
            {
                changes.Add(new Change(field, b, a));
            }
        }

        foreach (var (key, value) in named)
        {
            switch (key)
            {
                case "retention":
                    var days = Number(key, value, 1, 365);
                    Note(key, retention, days);
                    retention = days;
                    break;
                case "local-only":
                    var lo = Flag(key, value);
                    Note(key, localOnly, lo);
                    localOnly = lo;
                    break;
                case "locked":
                    var lk = Flag(key, value);
                    Note(key, locked, lk);
                    locked = lk;
                    break;
                case "all-windows":
                    var aw = Flag(key, value);
                    Note(key, allWindows, aw);
                    allWindows = aw;
                    break;
                case "update-channel":
                    if (value is not ("stable" or "pilot"))
                    {
                        throw new ArgumentException($"update-channel is stable or pilot, not '{value}'.", nameof(arguments));
                    }

                    Note(key, channel, value);
                    channel = value;
                    break;
                case "update-channel-locked":
                    var ucl = Flag(key, value);
                    Note(key, channelLocked, ucl);
                    channelLocked = ucl;
                    break;
                case "update-hours":
                    var h = Number(key, value, 0, 168);
                    Note(key, hours, h);
                    hours = h;
                    break;
                case "time-increment":
                    var step = Number(key, value, Policies.TimeEntrySettings.IncrementMin, Policies.TimeEntrySettings.IncrementMax);
                    Note(key, rounding.IncrementMinutes, step);
                    rounding = rounding with { IncrementMinutes = step };
                    break;
                case "time-minimum":
                    var shortest = Number(key, value, 0, Policies.TimeEntrySettings.MinimumMax);
                    Note(key, rounding.MinimumMinutes, shortest);
                    rounding = rounding with { MinimumMinutes = shortest };
                    break;
                case "send-wait":
                    // PCs hold to a wait only from a saved policy (tenant-policy.v1.json), so with no row
                    // yet even the default is a change, and is written.
                    sendWait = Number(key, value, 0, Policies.SendHoldMax);
                    Note(key, latest is null ? "none" : latest.SendHoldSeconds, sendWait);
                    break;
                case "mask-ssn":
                    var maskSsn = Flag(key, value);
                    Note(key, masking.Ssn, maskSsn);
                    masking = masking with { Ssn = maskSsn };
                    break;
                case "mask-cards":
                    var maskCards = Flag(key, value);
                    Note(key, masking.Cards, maskCards);
                    masking = masking with { Cards = maskCards };
                    break;
                case "mask-api-keys":
                    var maskApiKeys = Flag(key, value);
                    Note(key, masking.ApiKeys, maskApiKeys);
                    masking = masking with { ApiKeys = maskApiKeys };
                    break;
                case "mask-passwords":
                    var maskPasswords = Flag(key, value);
                    Note(key, masking.Passwords, maskPasswords);
                    masking = masking with { Passwords = maskPasswords };
                    break;
                case "mask-emails":
                    var maskEmails = Flag(key, value);
                    Note(key, masking.Emails, maskEmails);
                    masking = masking with { Emails = maskEmails };
                    break;
                case "review-before-drafting":
                    var rv = Flag(key, value);
                    Note(key, review, rv);
                    review = rv;
                    break;
                default:
                    var ulo = Flag(key, value);
                    Note(key, underLocalOnly, ulo);
                    underLocalOnly = ulo;
                    break;
            }
        }

        var lifts = changes.Where(c => c is { Field: "locked" or "local-only", Before: "true", After: "false" }).Select(c => c.Field).ToList();
        if (lifts.Count > 0 && !confirmUnlock)
        {
            throw new ArgumentException(
                $"This turns {string.Join(" and ", lifts)} off: within the hour the tenant's devices leave local-only and send sessions for drafting again. Nothing was written. Add {ConfirmUnlock} if that is meant.",
                nameof(arguments));
        }

        // The two belong together: a step alone can leave the shortest entry between two of its multiples.
        var roundingNamed = named.ContainsKey("time-increment") || named.ContainsKey("time-minimum");
        if (roundingNamed && rounding.Problem() is { } problem)
        {
            throw new ArgumentException($"{problem} Nothing was written. time-increment and time-minimum can be given together.", nameof(arguments));
        }

        if (changes.Count == 0)
        {
            return new Result(null, changes);
        }

        var set = await Policies.SetAsync(db, tenantId, retention, localOnly, locked, allWindows, new Policies.UpdateSettings(channel, channelLocked, hours, underLocalOnly), roundingNamed ? rounding : null, sendWait, masking, review, time, ct).ConfigureAwait(false);
        return new Result(set, changes);

        int Number(string key, string value, int min, int max) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max
                ? n
                : throw new ArgumentException($"{key} is a whole number from {min} to {max}, not '{value}'.", nameof(arguments));

        bool Flag(string key, string value) =>
            bool.TryParse(value, out var b) ? b : throw new ArgumentException($"{key} is true or false, not '{value}'.", nameof(arguments));
    }

    private static string Text(object value) => value switch
    {
        bool b => b ? "true" : "false",
        int i => i.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
