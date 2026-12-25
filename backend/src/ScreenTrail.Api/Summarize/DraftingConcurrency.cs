using ScreenTrail.Api.Endpoints;

namespace ScreenTrail.Api.Summarize;

/// <summary>
/// How many drafts one device and one tenant may have in flight at once (ST-063; 2026-10-12 review).
///
/// A drafting request binds a bundle of up to 16 MB before anything else looks at it, and holds it,
/// with a UTF-8 copy for the model, for as long as the model takes: up to a minute. The only bound on
/// how many of those were in memory together was the per-tenant cost reservation, about a hundred
/// sessions' worth, and nothing across tenants. A looping client, or a compromised one, could hold
/// gigabytes. So the endpoint is gated <b>before the body is read</b>, by
/// <see cref="Use"/>, and a request over the limit is answered 429 busy, which the
/// client's outbox queues and asks again.
///
/// Two per device, because a device finishes a session at a time and two covers a retry overlapping a
/// new one. Ten per tenant, because a tenant is a team, and ten is more technicians finishing in the
/// same minute than an MSP has.
///
/// <b>A count, not a timer.</b> The framework's rate limiter keeps partitions on a heartbeat and sweeps
/// idle ones; this keeps an entry only while something is in flight and removes it when the last one
/// leaves, so what it holds is bounded by the requests running now rather than by every device that has
/// ever asked, and nothing runs while nobody is drafting.
/// </summary>
public sealed class DraftingConcurrency() : InFlightGate(
    PerDevice,
    PerTenant,
    "This device is already drafting as many sessions as it may at once. The session is queued and will be drafted shortly.",
    "This tenant is already drafting as many sessions as it may at once. The session is queued and will be drafted shortly.")
{
    /// <summary>Drafts one device may have in flight.</summary>
    public const int PerDevice = 2;

    /// <summary>Drafts one tenant may have in flight, across all its devices.</summary>
    public const int PerTenant = 10;

    /// <summary>Marks an endpoint the gate applies to. <see cref="SummarizeEndpoint"/> carries it.</summary>
    public static readonly object Gated = new GatedEndpoint();

    /// <summary>Where the request's lease waits, so the endpoint can tell it went through the gate.</summary>
    private static readonly object LeaseKey = new();

    /// <summary>
    /// Gates every endpoint carrying <see cref="Gated"/>. After authorization, so the caller is known,
    /// and before the endpoint, so the body has not been read.
    /// </summary>
    public static IApplicationBuilder Use(IApplicationBuilder app) =>
        // One gate per application: a test host gets its own, and nothing in the container has to know.
        UseGate<GatedEndpoint>(app, new DraftingConcurrency(), LeaseKey);

    /// <summary>
    /// Whether this request holds a place. The endpoint refuses to draft without one, so a deployment
    /// that lost the middleware line fails closed rather than drafting without a limit.
    /// </summary>
    public static bool Holds(HttpContext context) => HoldsLease(context, LeaseKey);

    /// <summary>The busy answer, in drafting's own shape, which the client's outbox queues on and asks again.</summary>
    protected override Task RefuseAsync(HttpContext context, string? refusal) =>
        Results.Json(new SummarizeResponse("busy", refusal), statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context);

    private sealed class GatedEndpoint;
}
