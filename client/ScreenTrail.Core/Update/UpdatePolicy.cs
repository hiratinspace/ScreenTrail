using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenTrail.Core.Net;

namespace ScreenTrail.Core.Update;

/// <summary>
/// What the tenant's policy and the technician's choice mean for updates, as they stand now (ST-113, INV-11).
/// </summary>
/// <param name="Channel">The channel to follow. Null when the admin set one this version does not know: no checks then.</param>
/// <param name="ChannelLocked">The admin chose the channel, so Settings shows it read-only.</param>
/// <param name="Every">How often to check. Null when the admin turned checks off (an MSP that pushes updates with its own tool).</param>
/// <param name="UnderLocalOnly">The admin allows update checks while local-only mode is on. Off unless they say so.</param>
/// <param name="Problem">Why there is no channel, when there is none.</param>
/// <param name="HeldByLocalOnly">Local-only holds every check, whatever the egress guard would allow: before this run has the tenant's policy (C-13, DEC-03).</param>
public sealed record UpdatePolicy(UpdateChannel? Channel, bool ChannelLocked, TimeSpan? Every, bool UnderLocalOnly, string? Problem = null, bool HeldByLocalOnly = false);

public static class UpdatePolicies
{
    /// <summary>
    /// Whether two tenant policies say the same about updates: the update fields and local-only, which
    /// decides whether a check may leave at all. A fetched policy that differs wakes the update loop at
    /// once (review finding C-12), rather than at the end of an interval set by the old one.
    /// </summary>
    public static bool SameForUpdates(TenantPolicy before, TenantPolicy after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return string.Equals(before.UpdateChannel, after.UpdateChannel, StringComparison.Ordinal)
            && before.UpdateChannelLocked == after.UpdateChannelLocked
            && before.UpdateCheckHours == after.UpdateCheckHours
            && before.UpdateChecksUnderLocalOnly == after.UpdateChecksUnderLocalOnly
            && before.LocalOnly == after.LocalOnly
            && before.LocalOnlyLocked == after.LocalOnlyLocked;
    }

    public const int DefaultCheckHours = 24;

    public const int MaxCheckHours = 168;

    public const string UnknownChannel = "Your ScreenTrail admin chose an update channel this version of ScreenTrail does not know, so it does not check for updates.";

    /// <summary>
    /// The policy in force now (C-13, DEC-03): the tenant's, resolved, once this run has fetched it;
    /// before that, <see cref="BeforeFetch"/> over the cached copy, if there is one.
    /// </summary>
    /// <param name="current">The policy sync's current policy: the fetched one, the cached copy, or <see cref="TenantPolicy.Default"/> when there is neither.</param>
    /// <param name="fetched">Whether this run has fetched the tenant's policy.</param>
    /// <param name="technicianChoice">The technician's own channel.</param>
    /// <param name="localOnly">Local-only is on in the technician's own setting or in the egress guard.</param>
    public static UpdatePolicy Now(TenantPolicy current, bool fetched, UpdateChannel technicianChoice, bool localOnly)
    {
        ArgumentNullException.ThrowIfNull(current);
        return fetched
            ? Resolve(current, technicianChoice)
            : BeforeFetch(ReferenceEquals(current, TenantPolicy.Default) ? null : current, technicianChoice, localOnly);
    }

    /// <summary>
    /// The policy for a run that has not fetched the tenant's (DEC-03): the built-in defaults, with every
    /// field of a cached policy that is stricter kept. Checks the cache turned off stay off; a channel it
    /// locked stays locked; its interval holds when longer than the default; local-only in the cache or
    /// in the technician's own setting holds every check; the admin's exception for checks under
    /// local-only is not used; with no cache the channel is stable whatever the technician chose. The
    /// cache is a file the technician can edit, so nothing in it can make a check more likely.
    /// </summary>
    public static UpdatePolicy BeforeFetch(TenantPolicy? cached, UpdateChannel technicianChoice, bool localOnly)
    {
        var held = localOnly || cached?.LocalOnly == true;
        if (cached is null)
        {
            return new UpdatePolicy(UpdateChannel.Stable, false, TimeSpan.FromHours(DefaultCheckHours), false, HeldByLocalOnly: held);
        }

        var hours = Math.Clamp(cached.UpdateCheckHours, 0, MaxCheckHours);
        TimeSpan? every = hours == 0 ? null : TimeSpan.FromHours(Math.Max(hours, DefaultCheckHours));
        if (!cached.UpdateChannelLocked)
        {
            return new UpdatePolicy(technicianChoice, false, every, false, HeldByLocalOnly: held);
        }

        return UpdateChannels.TryParse(cached.UpdateChannel, out var channel)
            ? new UpdatePolicy(channel, true, every, false, HeldByLocalOnly: held)
            : new UpdatePolicy(null, true, every, false, UnknownChannel, held);
    }

    /// <summary>
    /// The admin's policy where it says anything, the technician's channel otherwise. The interval and
    /// the local-only exception are the admin's alone: a technician cannot make their own machine check
    /// more often, or check at all under local-only.
    /// </summary>
    public static UpdatePolicy Resolve(TenantPolicy policy, UpdateChannel technicianChoice)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var hours = Math.Clamp(policy.UpdateCheckHours, 0, MaxCheckHours);
        TimeSpan? every = hours == 0 ? null : TimeSpan.FromHours(hours);
        if (!policy.UpdateChannelLocked)
        {
            return new UpdatePolicy(technicianChoice, false, every, policy.UpdateChecksUnderLocalOnly);
        }

        return UpdateChannels.TryParse(policy.UpdateChannel, out var channel)
            ? new UpdatePolicy(channel, true, every, policy.UpdateChecksUnderLocalOnly)
            : new UpdatePolicy(null, true, every, policy.UpdateChecksUnderLocalOnly, UnknownChannel);
    }
}

/// <summary>
/// The technician's own channel, in a file of its own beside the settings (ST-113 AC3).
///
/// Not a field of the Privacy settings document: that one is saved whole from whatever the panel last
/// read, so a Privacy save would put back the channel it read before this one changed.
/// </summary>
public sealed class UpdatePreferences(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Stable when there is no file or it will not read.</summary>
    public UpdateChannel Load()
    {
        try
        {
            if (!File.Exists(path))
            {
                return UpdateChannel.Stable;
            }

            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path), Json);
            return UpdateChannels.TryParse(stored?.Channel, out var channel) ? channel : UpdateChannel.Stable;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return UpdateChannel.Stable;
        }
    }

    /// <summary>False when the file could not be written; the choice then lasts until the service stops.</summary>
    public bool Save(UpdateChannel channel)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Stored { Channel = channel.ToWire() }, Json));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class Stored
    {
        [JsonPropertyName("channel")]
        public string? Channel { get; init; }
    }
}
