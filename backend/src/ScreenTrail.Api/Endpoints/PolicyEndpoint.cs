using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Endpoints;

/// <summary>
/// What the client applies (ST-047). The shape <c>client/ScreenTrail.Core/Net/PolicySync.cs</c> reads:
/// <c>shared/contracts/tenant-policy.v1.json</c>. The client refuses an answer with a field missing, so a
/// renamed property here stops policy sync rather than unlocking a locked field (INV-11).
/// </summary>
public sealed record TenantPolicyResponse(
    string Version,
    int RetentionDays,
    bool LocalOnly,
    bool LocalOnlyLocked,
    bool CaptureAllWindows,
    string UpdateChannel,
    bool UpdateChannelLocked,
    int UpdateCheckHours,
    bool UpdateChecksUnderLocalOnly,
    int TimeIncrementMinutes,
    int TimeMinimumMinutes,
    int SendHoldSeconds,
    bool RedactSsnRequired,
    bool RedactCardsRequired,
    bool RedactApiKeysRequired,
    bool RedactPasswordsRequired,
    bool RedactEmailsRequired,
    bool ReviewBeforeDrafting);

public static class PolicyEndpoint
{
    public static RouteGroupBuilder MapPolicy(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/policy", async (Caller who, ScreenTrailContext db, CancellationToken ct) =>
        {
            var latest = await Policies.LatestAsync(db, who.TenantId, ct).ConfigureAwait(false);
            return Results.Ok(Describe(latest));
        })
        .WithName("GetPolicy")
        .WithSummary("The tenant's policy for this device: retention, local-only and whether it is locked, capture scope, updates, how time entries are rounded, the shortest wait before a session is sent for drafting, the masking rules every PC keeps on, and whether a technician reviews a session before it is sent for drafting.");

        return group;
    }

    /// <summary>A policy row on the wire, or the defaults for none. The web admin reads the same shape (ST-099).</summary>
    public static TenantPolicyResponse Describe(Policy? latest) => latest is null
        ? new TenantPolicyResponse(Policies.DefaultVersion, 7, false, false, false, "stable", false, 24, false, 15, 15, Policies.SendHoldDefault, true, true, true, true, false, false)
        : new TenantPolicyResponse(latest.Version, latest.RetentionDays, latest.LocalOnly, latest.LocalOnlyLocked, latest.CaptureAllWindows, latest.UpdateChannel, latest.UpdateChannelLocked, latest.UpdateCheckHours, latest.UpdateChecksUnderLocalOnly, latest.TimeIncrementMinutes, latest.TimeMinimumMinutes, latest.SendHoldSeconds, latest.RedactSsnRequired, latest.RedactCardsRequired, latest.RedactApiKeysRequired, latest.RedactPasswordsRequired, latest.RedactEmailsRequired, latest.ReviewBeforeDrafting);
}
