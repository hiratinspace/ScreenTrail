using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Tests.Tenancy;

namespace ScreenTrail.Api.Tests.Metrics;

/// <summary>
/// ST-098: <c>POST /v1/metrics/sessions</c> writes one row per session per tenant, replaces it on a
/// retry rather than double-counting, and accepts nothing that is content (INV-10). The weekly view
/// is Postgres SQL in the migration, checked by CI against the real database.
/// </summary>
public sealed class SessionMetricsEndpointTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task TheContractIsWhatMetricsAcceptAndARetryReplacesTheRow()
    {
        var (tenantId, userId, deviceId) = await SeedAsync();
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);

        using var first = await client.PostAsync(new Uri("/v1/metrics/sessions", UriKind.Relative), new StringContent(Contract("request"), Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        using var again = await client.PostAsync(new Uri("/v1/metrics/sessions", UriKind.Relative), new StringContent(Contract("request").Replace("\"published\": true", "\"published\": false", StringComparison.Ordinal), Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        var rows = await api.UseAsync(db => db.SessionMetrics.Where(m => m.TenantId == tenantId).ToListAsync());
        var row = Assert.Single(rows);
        Assert.Equal("s-0001", row.SessionId);
        Assert.Equal(deviceId, row.DeviceId);
        Assert.Equal(613000, row.DurationMs);
        Assert.Equal(0.5, row.EditRatio);
        Assert.False(row.Published);
    }

    [Fact]
    public void TheRequestHasNoContentFieldAtAll()
    {
        var strings = typeof(SessionMetricRequest).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string))
            .Select(p => p.Name);

        Assert.Equal(["SessionId"], strings);
    }

    [Fact]
    public async Task AMetricWithoutASessionIdIsRefused()
    {
        var (tenantId, userId, deviceId) = await SeedAsync();
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);

        using var response = await client.PostAsync(new Uri("/v1/metrics/sessions", UriKind.Relative), new StringContent("{\"session_id\":\"\",\"started_at\":\"2026-09-25T14:02:00+00:00\",\"duration_ms\":1,\"frames\":0,\"transcript_segments\":0,\"frames_purged_unredacted\":0,\"edit_ratio\":null,\"published\":false}", Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task OneDeviceCannotRewriteAnotherDevicesMetricRow()
    {
        // D-05. Device A reports a session with three frames purged; device B of the same tenant posts
        // the same session id with zeros. The row stays A's, with A's numbers.
        var (tenantId, userId, first) = await SeedAsync();
        var second = await SeedDeviceAsync(tenantId, userId);
        using var a = Client(api.Issuer.ForDevice(tenantId, userId, first).Token);
        using var b = Client(api.Issuer.ForDevice(tenantId, userId, second).Token);

        using var written = await a.PostAsync(Metrics, Metric("session-of-a", frames: 25, purged: 3), TestContext.Current.CancellationToken);
        using var overwritten = await b.PostAsync(Metrics, Metric("session-of-a", frames: 0, purged: 0), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, written.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, overwritten.StatusCode);
        var row = await api.UseAsync(db => db.SessionMetrics.SingleAsync(m => m.TenantId == tenantId && m.SessionId == "session-of-a"));
        Assert.Equal(first, row.DeviceId);
        Assert.Equal(3, row.FramesPurgedUnredacted);
        Assert.Equal(25, row.Frames);
    }

    [Theory]
    [InlineData(65)]
    [InlineData(100)]
    public async Task ASessionIdWiderThanItsColumnIsRefused(int length)
    {
        // D-05. The column is 64 characters, as drafting's and publishing's rule says (BundleLimits).
        var (tenantId, userId, deviceId) = await SeedAsync();
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        var column = await api.UseAsync(db => Task.FromResult(db.Model.FindEntityType(typeof(SessionMetric))!.FindProperty(nameof(SessionMetric.SessionId))!.GetMaxLength()));
        Assert.Equal(64, column);

        using var response = await client.PostAsync(Metrics, Metric(new string('s', length), 1, 0), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await api.UseAsync(db => db.SessionMetrics.CountAsync(m => m.TenantId == tenantId)));
    }

    [Theory]
    [InlineData("a session")]
    [InlineData("s-0001\n")]
    [InlineData("../s-0001")]
    public async Task ASessionIdThatIsNotAnIdentifierIsRefused(string sessionId)
    {
        var (tenantId, userId, deviceId) = await SeedAsync();
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);

        using var response = await client.PostAsync(Metrics, Metric(sessionId, 1, 0), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ADeviceStopsAddingSessionsPastItsDailyRowsAndMayStillUpdateItsOwn()
    {
        // D-05. New rows are counted per device per day; a retry or the published update of a session
        // already recorded is not a new row and still lands.
        var (tenantId, userId, deviceId) = await SeedAsync();
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        using var kept = await client.PostAsync(Metrics, Metric("kept", 1, 0), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, kept.StatusCode);

        var limits = api.Services.GetRequiredService<CallerLimits>();
        for (var taken = 0; taken <= CallerLimits.MetricRows.Permits && limits.TryTake(tenantId, deviceId, [CallerLimits.MetricRows]) is null; taken++)
        {
        }

        using var refused = await client.PostAsync(Metrics, Metric("one-too-many", 1, 0), TestContext.Current.CancellationToken);
        using var updated = await client.PostAsync(Metrics, Metric("kept", 9, 0), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter is not null);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        Assert.Equal(9, await api.UseAsync(db => db.SessionMetrics.Where(m => m.TenantId == tenantId && m.SessionId == "kept").Select(m => m.Frames).SingleAsync()));
        Assert.Equal(0, await api.UseAsync(db => db.SessionMetrics.CountAsync(m => m.TenantId == tenantId && m.SessionId == "one-too-many")));
    }

    private static readonly Uri Metrics = new("/v1/metrics/sessions", UriKind.Relative);

    /// <summary>A metric started a minute ago, written with the offset given (UTC when none).</summary>
    internal static StringContent Metric(string sessionId, int frames, long purged, TimeSpan? offset = null) => new(
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["session_id"] = sessionId,
            ["started_at"] = (DateTimeOffset.UtcNow - TimeSpan.FromMinutes(1)).ToOffset(offset ?? TimeSpan.Zero).ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            ["duration_ms"] = 1000,
            ["frames"] = frames,
            ["transcript_segments"] = 0,
            ["frames_purged_unredacted"] = purged,
            ["edit_ratio"] = null,
            ["published"] = false,
        }),
        Encoding.UTF8,
        "application/json");

    private async Task<Guid> SeedDeviceAsync(Guid tenantId, Guid userId)
    {
        var deviceId = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            db.Devices.Add(new Device { Id = deviceId, TenantId = tenantId, UserId = userId, Name = "SECOND-LAPTOP", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        return deviceId;
    }

    private HttpClient Client(string token)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<(Guid TenantId, Guid UserId, Guid DeviceId)> SeedAsync()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Acme IT", Seats = 5, CreatedAt = DateTimeOffset.UtcNow });
            db.Users.Add(new User { Id = userId, TenantId = tenantId, Email = $"{userId:N}@acme.example", DisplayName = "A Technician", CreatedAt = DateTimeOffset.UtcNow });
            db.Devices.Add(new Device { Id = deviceId, TenantId = tenantId, UserId = userId, Name = "TECH-LAPTOP", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        return (tenantId, userId, deviceId);
    }

    private static string Contract(string property)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScreenTrail.Api.Tests.session-metric.v1.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty(property).GetRawText();
    }
}

/// <summary>
/// D-05 on a real Postgres, where SQLite's leniency hid three bare 500s: a start time with an offset
/// (timestamp with time zone takes UTC only), an id wider than its column, and two posts of one new
/// session at once meeting on the unique index. Skips without <c>SCREENTRAIL_TEST_POSTGRES</c>, fails
/// on CI without it, like <see cref="Tenancy.PostgresActivationRaceTests"/>.
/// </summary>
public sealed class SessionMetricsPostgresTests(PostgresApiFixture api) : IClassFixture<PostgresApiFixture>
{
    private static readonly Uri Metrics = new("/v1/metrics/sessions", UriKind.Relative);

    [Fact]
    public async Task AStartTimeWithAnOffsetIsStoredAsTheSameInstantOnPostgres()
    {
        api.RequirePostgres();
        var (tenantId, token) = await DeviceAsync();
        using var client = Client(token);
        using var content = SessionMetricsEndpointTests.Metric("with-offset", 1, 0, TimeSpan.FromHours(1));
        var sent = DateTimeOffset.Parse(JsonDocument.Parse(await content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("started_at").GetString()!, System.Globalization.CultureInfo.InvariantCulture);

        using var response = await client.PostAsync(Metrics, content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var stored = await api.UseAsync(db => db.SessionMetrics.Where(m => m.TenantId == tenantId && m.SessionId == "with-offset").Select(m => m.StartedAt).SingleAsync());
        Assert.Equal(sent.UtcTicks / 10, stored.UtcTicks / 10);
    }

    [Fact]
    public async Task ASessionIdWiderThanItsColumnIsAnAnswerOnPostgres()
    {
        api.RequirePostgres();
        var (_, token) = await DeviceAsync();
        using var client = Client(token);

        using var response = await client.PostAsync(Metrics, SessionMetricsEndpointTests.Metric(new string('s', 100), 1, 0), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TwoPostsOfOneNewSessionAtOnceLandAsOneRowOnPostgres()
    {
        // The second post is sent once the first has looked for the row and found none, and is given ten
        // seconds to land first: the first then meets the unique index on its insert.
        api.RequirePostgres();
        var (tenantId, token) = await DeviceAsync();
        using var rival = api.CreateClient();
        rival.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Task<HttpResponseMessage>? rivalCall = null;
        var racer = new ActivationRaceTests.AfterRead(
            sql => sql.Contains("session_metrics", StringComparison.Ordinal) && sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase),
            () =>
            {
                rivalCall = rival.PostAsync(Metrics, SessionMetricsEndpointTests.Metric("at-once", 2, 0), TestContext.Current.CancellationToken);
                return rivalCall;
            },
            waitFor: TimeSpan.FromSeconds(10));
        using var host = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.ConfigureDbContext<ScreenTrailContext>(o => o.AddInterceptors(racer))));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var mine = await client.PostAsync(Metrics, SessionMetricsEndpointTests.Metric("at-once", 2, 0), TestContext.Current.CancellationToken);
        Assert.True(racer.Fired);
        using var theirs = await rivalCall!.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, mine.StatusCode);
        Assert.Equal(1, await api.UseAsync(db => db.SessionMetrics.CountAsync(m => m.TenantId == tenantId && m.SessionId == "at-once")));
    }

    private async Task<(Guid TenantId, string Token)> DeviceAsync()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Postgres Metrics IT", Seats = 5, CreatedAt = DateTimeOffset.UtcNow });
            db.Users.Add(new User { Id = userId, TenantId = tenantId, Email = $"{userId:N}@metrics.example", DisplayName = "A Technician", CreatedAt = DateTimeOffset.UtcNow });
            db.Devices.Add(new Device { Id = deviceId, TenantId = tenantId, UserId = userId, Name = "PG-LAPTOP", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        return (tenantId, api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
    }

    private HttpClient Client(string token)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
