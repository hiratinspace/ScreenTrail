using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Intel;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Settings;

namespace ScreenTrail.Core.Net;

/// <summary>
/// The tenant's policy as the backend states it (ST-047): what the admin decided about this device.
/// <paramref name="LocalOnlyLocked"/> is INV-11's word: locked, the technician cannot change it here.
/// The wire shape is <c>shared/contracts/tenant-policy.v1.json</c>, which the backend's response is tested against too.
///
/// The four update fields (ST-113) are optional, with the product's defaults, so a backend from before
/// them still syncs: the stable channel, the technician's to change, a check a day, and no update checks
/// under local-only. Only the admin can allow those (<paramref name="UpdateChecksUnderLocalOnly"/>).
/// The two time fields (ST-187) are optional the same way: 15 and 15. So is the shortest wait before a
/// session is sent for drafting (ST-190): 30 seconds.
///
/// The five masking fields (ST-192) are optional too, and null when the backend did not say: then what was
/// last said stands (<see cref="PolicySync"/>), and <see cref="PolicyApplication.RequiredMasking"/> is what applies.
/// So is <paramref name="ReviewBeforeDrafting"/> (ST-193); <see cref="PolicySync.ReviewRequired"/> is what applies.
/// </summary>
/// <param name="UpdateChannel">"stable" or "pilot"; the admin's choice when <paramref name="UpdateChannelLocked"/>.</param>
/// <param name="UpdateCheckHours">How often the client checks for an update, in hours; 0 turns checks off.</param>
/// <param name="TimeIncrementMinutes">What a time entry is rounded up to a multiple of. As it arrived; <see cref="PolicyApplication.TimeEntries"/> is what applies.</param>
/// <param name="TimeMinimumMinutes">The shortest time entry, 0 for none. As it arrived, the same way.</param>
/// <param name="SendHoldSeconds">The shortest wait before a session is sent for drafting, 0 for none. As it arrived; <see cref="PolicyApplication.SendHold"/> is what applies.</param>
public sealed record TenantPolicy(
    string Version,
    int RetentionDays,
    bool LocalOnly,
    bool LocalOnlyLocked,
    bool CaptureAllWindows,
    string UpdateChannel = "stable",
    bool UpdateChannelLocked = false,
    int UpdateCheckHours = 24,
    bool UpdateChecksUnderLocalOnly = false,
    int TimeIncrementMinutes = 15,
    int TimeMinimumMinutes = 15,
    int SendHoldSeconds = ClientSettings.DefaultSendHoldSeconds,
    bool? RedactSsnRequired = null,
    bool? RedactCardsRequired = null,
    bool? RedactApiKeysRequired = null,
    bool? RedactPasswordsRequired = null,
    bool? RedactEmailsRequired = null,
    bool? ReviewBeforeDrafting = null)
{
    /// <summary>What applies until a policy has ever been synced: the product's own defaults, named as such. No company, so no masking rule is required.</summary>
    public static TenantPolicy Default { get; } = new("default", 7, false, false, false, RedactSsnRequired: false, RedactCardsRequired: false, RedactApiKeysRequired: false, RedactPasswordsRequired: false, RedactEmailsRequired: false, ReviewBeforeDrafting: false);

    /// <summary>
    /// What applies when a policy was synced and the copy kept of it is lost (ST-192): the defaults, with
    /// every masking rule required and every session held for review (ST-193), since what the company required
    /// is not known until the next answer.
    /// </summary>
    public static TenantPolicy Lost { get; } = Default with { RedactSsnRequired = true, RedactCardsRequired = true, RedactApiKeysRequired = true, RedactPasswordsRequired = true, RedactEmailsRequired = true, ReviewBeforeDrafting = true };
}

/// <summary>Where the last synced policy lives between runs, so a backend that does not answer changes nothing (AC2).</summary>
public interface IPolicyCache
{
    TenantPolicy? Load();

    /// <summary>Whether there is a kept policy at all, readable or not (ST-192).</summary>
    bool Exists => Load() is not null;

    void Save(TenantPolicy policy);
}

/// <summary>
/// A JSON file beside the store. Not a secret: a policy says what the client does, not what it saw.
///
/// Read as strictly as the backend's answer (security review F-06): every member the contract requires,
/// numbers as numbers, a version that is not blank. A file that breaks any of that is no policy, and the
/// defaults apply until the first fetch, with every masking rule required (<see cref="TenantPolicy.Lost"/>).
/// What this build writes, and a file from before the update fields (ST-113), still load.
/// </summary>
public sealed class FilePolicyCache(string path) : IPolicyCache
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public bool Exists => File.Exists(path);

    public TenantPolicy? Load()
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<TenantPolicy>(File.ReadAllText(path), Json) is { } policy && !string.IsNullOrWhiteSpace(policy.Version)
                ? policy
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(TenantPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(policy, Json));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The policy still applies for this run; the next fetch writes it again.
        }
    }
}

/// <param name="Enforced">The admin locked local-only, so Settings shows it read-only with "Set by your ScreenTrail admin".</param>
/// <param name="RetentionEnforced">An admin policy is in force, so retention is the admin's and Settings shows it read-only.</param>
public sealed record AppliedPolicy(string Version, TimeSpan Retention, bool LocalOnly, bool Enforced, bool CaptureAllWindows, bool RetentionEnforced);

/// <summary>
/// What a policy means for this client, next to what the technician chose (INV-11). With an admin
/// policy in force retention is the admin's; local-only is the admin's only when locked. With no policy
/// beyond the defaults, both are the technician's own settings (ST-081), retention inside the technician's
/// 1 to 30 days wherever the document came from.
/// </summary>
public static class PolicyApplication
{
    /// <summary>How this tenant's time entries are rounded (ST-187): the policy's numbers, or 15 and 15 when they are out of range.</summary>
    public static TimeEntryOptions TimeEntries(TenantPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return TimeEntryOptions.OrDefault(policy.TimeIncrementMinutes, policy.TimeMinimumMinutes);
    }

    /// <summary>
    /// The company's shortest wait before a session is sent for drafting, in seconds, 0 for none (ST-190).
    /// Only a policy the admin saved sets one, as with retention. A saved one whose number is out of range,
    /// or from a backend that does not send it, is the product's 30.
    /// </summary>
    public static int SendHoldMinimumSeconds(TenantPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.Version == TenantPolicy.Default.Version ? 0
            : policy.SendHoldSeconds is >= 0 and <= ClientSettings.MaxSendHoldSeconds ? policy.SendHoldSeconds
            : ClientSettings.DefaultSendHoldSeconds;
    }

    /// <summary>
    /// How long a session that ends now waits before it is sent (ST-173, ST-190): the technician's own
    /// wait, and never less than the company's shortest. Asked once, as the draft is queued. The queue then
    /// keeps the moment it is due, so neither a policy that arrives later nor a restart moves it.
    /// </summary>
    public static TimeSpan SendHold(TenantPolicy policy, ClientSettings user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return TimeSpan.FromSeconds(Math.Max(SendHoldMinimumSeconds(policy), user.SendHoldSeconds));
    }

    /// <summary>
    /// The masking rules the company requires (ST-192), whichever version the policy is: they only ever add
    /// masking, so nothing has to be saved first. A policy that never said, from a backend or a file from
    /// before the fields, requires the four built-in rules and not email addresses, as the backend does by default.
    /// </summary>
    public static RequiredMasking RequiredMasking(TenantPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new()
        {
            Ssn = policy.RedactSsnRequired ?? true,
            Cards = policy.RedactCardsRequired ?? true,
            ApiKeys = policy.RedactApiKeysRequired ?? true,
            Passwords = policy.RedactPasswordsRequired ?? true,
            Emails = policy.RedactEmailsRequired ?? false,
        };
    }

    /// <summary>
    /// Whether a finished session waits for its technician to review it before it is sent for drafting
    /// (ST-193). A policy that never said does not ask for it, as the backend's default does not.
    /// </summary>
    public static bool ReviewBeforeDrafting(TenantPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.ReviewBeforeDrafting ?? false;
    }

    public static AppliedPolicy Resolve(TenantPolicy policy, ClientSettings user)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(user);
        var adminSet = policy.Version != TenantPolicy.Default.Version;
        var days = adminSet
            ? Math.Clamp(policy.RetentionDays, 1, 365)
            : Math.Clamp(user.RetentionDays, ClientSettings.MinRetentionDays, ClientSettings.MaxRetentionDays);
        return new AppliedPolicy(
            policy.Version,
            TimeSpan.FromDays(days),
            policy.LocalOnlyLocked ? policy.LocalOnly : user.LocalOnly,
            policy.LocalOnlyLocked,
            policy.CaptureAllWindows,
            adminSet);
    }
}

/// <summary>
/// Fetches the tenant's policy at start and hourly and keeps the last one that arrived (ST-047). The
/// fetch goes under its own egress purpose, allowed in local-only mode, because the policy that turns
/// local-only on has to be able to turn it off again. Nothing here is content (INV-10).
/// </summary>
/// <param name="audit">
/// Where a policy that took effect is recorded, as <c>policy_applied</c> with its version (ST-045). The
/// store, in the service.
/// </param>
/// <param name="activated">
/// Whether this PC belongs to a company, asked when no policy is kept (ST-192): then the copy was lost and
/// <see cref="TenantPolicy.Lost"/> applies until the next answer, where a PC never activated has the defaults.
/// </param>
/// <param name="device">
/// The activation this PC runs under, by its device id, or null for none (ST-193). A new one, for another
/// company perhaps, is not answered for by the policy the one before it fetched.
/// </param>
public sealed class PolicySync(HttpClient http, Func<string?> token, IPolicyCache cache, TimeProvider? time = null, IAuditLog? audit = null, Func<bool>? activated = null, Func<Guid?>? device = null)
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

    // The wire shape is shared/contracts/tenant-policy.v1.json. A field missing from the answer would
    // otherwise read as false or zero, and a locked local-only would arrive unlocked (INV-11), so every
    // field is required and its type is read strictly (no number from a string): an answer that breaks
    // either is refused and the last synced policy stands. To grow the policy, give a new TenantPolicy
    // parameter a default (it is then optional), or make it required only in a v2 contract once every
    // backend sends it; a new parameter without a default would refuse every older backend's answer.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _token = token ?? throw new ArgumentNullException(nameof(token));
    private readonly IPolicyCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private TenantPolicy? _current;
    private bool _unapplied;

    /// <summary>The activation the last answer of this run was for, once there was one.</summary>
    private volatile Answered? _answered;

    private sealed record Answered(Guid? Device);

    /// <summary>Raised when a fetch brought a policy that differs from the one in force.</summary>
    public event Action<TenantPolicy>? Changed;

    /// <summary>
    /// The policy in force. While nothing is kept the activation is asked each time, not once: a PC activated
    /// while the service runs belongs to a company from then on, and what that company requires is not known
    /// until its first answer (ST-192).
    /// </summary>
    public TenantPolicy Current
    {
        get
        {
            var current = _current ??= _cache.Load() ?? (_cache.Exists ? TenantPolicy.Lost : TenantPolicy.Default);
            return ReferenceEquals(current, TenantPolicy.Default) && activated?.Invoke() == true ? TenantPolicy.Lost : current;
        }
    }

    /// <summary>
    /// Whether a session may be sent for drafting only once its technician has reviewed it (ST-193), asked
    /// where it would be sent. True too while what the company asks for is not known: its policy was lost
    /// (<see cref="TenantPolicy.Lost"/>), or this PC was activated again and has no answer for that yet.
    /// </summary>
    public bool ReviewRequired =>
        PolicyApplication.ReviewBeforeDrafting(Current) || (_answered is { } answered && answered.Device != device?.Invoke());

    public DateTimeOffset? LastSyncedAt { get; private set; }

    /// <summary>True when the backend answered with a policy; false leaves <see cref="Current"/> as it was.</summary>
    public async Task<bool> FetchAsync(CancellationToken ct = default)
    {
        // Before the token: an activation between the two leaves the answer counted for the one before it.
        var asking = new Answered(device?.Invoke());
        if (_http.BaseAddress is null || _token() is not { Length: > 0 } bearer)
        {
            return false;
        }

        using var request = EgressRequest.For(HttpMethod.Get, new Uri("v1/policy", UriKind.Relative), EgressPurpose.Policy);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested) || ex is EgressBlockedException)
        {
            return false;
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return false;
            }

            TenantPolicy? policy;
            try
            {
                policy = await response.Content.ReadFromJsonAsync<TenantPolicy>(Json, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return false;
            }

            if (policy is null || string.IsNullOrWhiteSpace(policy.Version))
            {
                return false;
            }

            LastSyncedAt = _time.GetUtcNow();
            var before = Current;
            policy = KeepingWhatIsNotSaid(policy, before) with
            {
                // ST-193. Kept the same way, from what this company said: the hold while a policy is lost, or
                // what another company asked for, is not that. A backend that does not know the setting could
                // never lift either.
                ReviewBeforeDrafting = policy.ReviewBeforeDrafting
                    ?? (ReferenceEquals(before, TenantPolicy.Lost) || (_answered is { } last && last != asking) ? null : before.ReviewBeforeDrafting),
            };
            _current = policy;
            _answered = asking;
            _cache.Save(policy);
            if (policy != before || _unapplied)
            {
                // An apply that throws has usually done part of its work, the guard first, so the
                // tenant's answer stays the policy every later apply resolves under: a technician's save
                // then cannot lift a lock the guard already holds (INV-8, INV-11). It is remembered as
                // not yet applied, so the next fetch of the same answer applies it again and only then
                // reports it fetched.
                _unapplied = true;
                Changed?.Invoke(policy);
                _unapplied = false;
                await RecordAppliedAsync(policy, ct).ConfigureAwait(false);
            }

            return true;
        }
    }

    /// <summary>
    /// A masking field the answer leaves out keeps what was last said (ST-192), so a backend put back to an
    /// older version does not stop requiring a rule. The product's own defaults are nobody's word.
    /// </summary>
    private static TenantPolicy KeepingWhatIsNotSaid(TenantPolicy said, TenantPolicy before) => ReferenceEquals(before, TenantPolicy.Default)
        ? said
        : said with
        {
            RedactSsnRequired = said.RedactSsnRequired ?? before.RedactSsnRequired,
            RedactCardsRequired = said.RedactCardsRequired ?? before.RedactCardsRequired,
            RedactApiKeysRequired = said.RedactApiKeysRequired ?? before.RedactApiKeysRequired,
            RedactPasswordsRequired = said.RedactPasswordsRequired ?? before.RedactPasswordsRequired,
            RedactEmailsRequired = said.RedactEmailsRequired ?? before.RedactEmailsRequired,
        };

    /// <summary>
    /// The policy that just took effect, in the audit log (ST-045). Its version is the detail when it is a
    /// label, as the backend's are; anything else is left out rather than written (INV-10). The version
    /// comes from the backend rather than from an enum or a host, so a line break in it is refused here as
    /// well as by the label rule.
    ///
    /// A store that cannot take the row does not stop the sync: the policy is already in force, and the
    /// loop that would end here is the one that lifts and sets local-only.
    /// </summary>
    private async Task RecordAppliedAsync(TenantPolicy policy, CancellationToken ct)
    {
        if (audit is null)
        {
            return;
        }

        try
        {
            await audit.RecordAsync(
                AuditTypes.PolicyApplied, null, null, AuditDetail.IsValid(policy.Version) && !policy.Version.Contains('\n', StringComparison.Ordinal) ? policy.Version : null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Kept from the loop on purpose; see above.
        }
    }

    /// <summary>
    /// The policy kept between runs, when there is one, in the audit log as the policy in force at start
    /// (security review F-06): until the first fetch it decides scope, retention and local-only. Once; a
    /// fetch that brings the same policy records nothing more. The host calls it after the first apply.
    /// </summary>
    public async Task RecordInForceAtStartAsync(CancellationToken ct = default)
    {
        if (Current is { } current && !ReferenceEquals(current, TenantPolicy.Default) && !ReferenceEquals(current, TenantPolicy.Lost))
        {
            await RecordAppliedAsync(current, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The hourly loop the host runs; sooner after a miss.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var fetched = await FetchAsync(ct).ConfigureAwait(false);
            try
            {
                await Task.Delay(fetched ? Every : RetryAfterFailure, _time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
