using ScreenTrail.Api.Auth;

namespace ScreenTrail.Api.Endpoints;

/// <summary>
/// How many requests of one kind a device and a tenant may have in flight at once, and the middleware
/// that refuses one over either limit <b>before its body is read</b>. <see cref="Publish.PublishConcurrency"/>
/// and <see cref="Summarize.DraftingConcurrency"/> are each one, with their own limits, sentences and
/// answer; each instance keeps its own count, so a publish in flight takes nothing from drafting.
///
/// <b>A count, not a timer</b>: an entry exists only while something is in flight and is removed when the
/// last one leaves, so what it holds is bounded by the requests running now.
/// </summary>
public abstract class InFlightGate
{
    private readonly int _perDevice;
    private readonly int _perTenant;
    private readonly string _deviceRefusal;
    private readonly string _tenantRefusal;
    private readonly Dictionary<Guid, int> _devices = [];
    private readonly Dictionary<Guid, int> _tenants = [];
    private readonly Lock _lock = new();

    protected InFlightGate(int perDevice, int perTenant, string deviceRefusal, string tenantRefusal)
    {
        _perDevice = perDevice;
        _perTenant = perTenant;
        _deviceRefusal = deviceRefusal;
        _tenantRefusal = tenantRefusal;
    }

    /// <summary>How many devices and tenants have something in flight. Zero when nothing is.</summary>
    public int Tracked
    {
        get
        {
            lock (_lock)
            {
                return _devices.Count + _tenants.Count;
            }
        }
    }

    /// <summary>
    /// A place for one request, or null with the reason when the device or its tenant has none left. Both
    /// limits are checked before either is counted, under one lock, so a request the tenant turns away
    /// never holds one of its device's places.
    /// </summary>
    public IDisposable? TryEnter(Guid tenantId, Guid deviceId, out string? refusal)
    {
        lock (_lock)
        {
            if (_devices.GetValueOrDefault(deviceId) >= _perDevice)
            {
                refusal = _deviceRefusal;
                return null;
            }

            if (_tenants.GetValueOrDefault(tenantId) >= _perTenant)
            {
                refusal = _tenantRefusal;
                return null;
            }

            _devices[deviceId] = _devices.GetValueOrDefault(deviceId) + 1;
            _tenants[tenantId] = _tenants.GetValueOrDefault(tenantId) + 1;
        }

        refusal = null;
        return new Lease(this, tenantId, deviceId);
    }

    /// <summary>The 429 for a refused request, in the shape the route's client reads. The body is already read into nothing.</summary>
    protected abstract Task RefuseAsync(HttpContext context, string? refusal);

    /// <summary>
    /// Gates every endpoint carrying a <typeparamref name="TGated"/> marker with <paramref name="gate"/>.
    /// After authorization, so the caller is known, and before the endpoint, so the body has not been
    /// read. The lease waits in the request's items under <paramref name="leaseKey"/> until it ends.
    /// </summary>
    protected static IApplicationBuilder UseGate<TGated>(IApplicationBuilder app, InFlightGate gate, object leaseKey)
        where TGated : class
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(gate);
        return app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<TGated>() is null)
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // Already proved by CallerPolicy, so this is a read of what it stashed. A route that reached
            // here without a caller is refused the way the policy would refuse it.
            if (await Caller.BindAsync(context).ConfigureAwait(false) is not { } who)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            using var lease = gate.TryEnter(who.TenantId, who.DeviceId, out var refusal);
            if (lease is null)
            {
                // The body is read into nothing first, holding no place and no memory, so a slow upload
                // gets this answer rather than a dropped connection (UnreadBody, 2026-11-15 review).
                if (!await UnreadBody.DiscardAsync(context).ConfigureAwait(false))
                {
                    return;
                }

                await gate.RefuseAsync(context, refusal).ConfigureAwait(false);
                return;
            }

            context.Items[leaseKey] = lease;
            await next(context).ConfigureAwait(false);
        });
    }

    /// <summary>Whether this request holds a place: whether the gate left a lease under <paramref name="leaseKey"/>.</summary>
    protected static bool HoldsLease(HttpContext context, object leaseKey)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.ContainsKey(leaseKey);
    }

    private void Exit(Guid tenantId, Guid deviceId)
    {
        lock (_lock)
        {
            Decrement(_devices, deviceId);
            Decrement(_tenants, tenantId);
        }
    }

    private static void Decrement(Dictionary<Guid, int> counts, Guid key)
    {
        var left = counts.GetValueOrDefault(key) - 1;
        if (left <= 0)
        {
            _ = counts.Remove(key);
        }
        else
        {
            counts[key] = left;
        }
    }

    /// <summary>One place, given back once however often it is disposed.</summary>
    private sealed class Lease(InFlightGate gate, Guid tenantId, Guid deviceId) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Exit(tenantId, deviceId);
            }
        }
    }
}
