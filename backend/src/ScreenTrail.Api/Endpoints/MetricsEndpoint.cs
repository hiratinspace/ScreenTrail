using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Summarize;

namespace ScreenTrail.Api.Endpoints;

/// <summary>
/// One session's metric as the client posts it: <c>shared/contracts/session-metric.v1.json</c> (ST-098).
/// The one string is the session's id; the shape has no room for content (INV-10).
/// </summary>
public sealed record SessionMetricRequest(
    [property: JsonPropertyName("session_id")] string SessionId,
    [property: JsonPropertyName("started_at")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("duration_ms")] long DurationMs,
    [property: JsonPropertyName("frames")] int Frames,
    [property: JsonPropertyName("transcript_segments")] int TranscriptSegments,
    [property: JsonPropertyName("frames_purged_unredacted")] long FramesPurgedUnredacted,
    [property: JsonPropertyName("edit_ratio")] double? EditRatio,
    [property: JsonPropertyName("published")] bool Published);

/// <summary>
/// Metrics ingestion for the pilot's numbers (ST-098): one row per session per tenant, replaced on a
/// retry rather than added to. The weekly view over it is in the migration.
///
/// A row is its device's (D-05): another device of the tenant posting the same session id is answered
/// 409 and changes nothing. The id is held to drafting's rule (<see cref="BundleLimits.IsSessionId"/>),
/// the start time is stored in UTC, a new row spends the device's <see cref="CallerLimits.MetricRows"/>,
/// and two posts of one new session at once make one row and two 204s.
/// </summary>
public static class MetricsEndpoint
{
    public static RouteGroupBuilder MapMetrics(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapPost("/metrics/sessions", async (SessionMetricRequest request, Caller who, ScreenTrailContext db, CallerLimits limits, HttpContext http, CancellationToken ct) =>
        {
            if (!BundleLimits.IsSessionId(request.SessionId))
            {
                return Results.BadRequest(new { error = "bad_session_id", message = "A metric names its session by id." });
            }

            if (request.DurationMs < 0 || request.Frames < 0 || request.TranscriptSegments < 0 || request.FramesPurgedUnredacted < 0 || request.EditRatio is < 0 or > 1)
            {
                return Results.BadRequest(new { error = "bad_metric", message = "Counts are not negative and the edit ratio is between 0 and 1." });
            }

            var row = await db.SessionMetrics.SingleOrDefaultAsync(m => m.TenantId == who.TenantId && m.SessionId == request.SessionId, ct).ConfigureAwait(false);
            if (row is not null && row.DeviceId != who.DeviceId)
            {
                return AnotherDevices();
            }

            if (row is null)
            {
                if (limits.TryTake(who.TenantId, who.DeviceId, [CallerLimits.MetricRows]) is { } refused)
                {
                    http.Response.Headers.RetryAfter = ((long)Math.Ceiling(refused.Wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return Results.Json(new { error = "too_many_requests", message = refused.Budget.Refusal(refused.Wait) }, statusCode: StatusCodes.Status429TooManyRequests);
                }

                row = db.SessionMetrics.Add(new SessionMetric { Id = Guid.NewGuid(), TenantId = who.TenantId, DeviceId = who.DeviceId, SessionId = request.SessionId }).Entity;
            }

            // Postgres stores a timestamp with time zone in UTC only, and refuses any other offset.
            row.StartedAt = request.StartedAt.ToUniversalTime();
            row.DurationMs = request.DurationMs;
            row.Frames = request.Frames;
            row.TranscriptSegments = request.TranscriptSegments;
            row.FramesPurgedUnredacted = request.FramesPurgedUnredacted;
            row.EditRatio = request.EditRatio;
            row.Published = request.Published;
            try
            {
                _ = await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // Two posts of one new session at once: the unique index let the other through. Any other
                // failure finds no row here and goes on as the error it is.
                db.ChangeTracker.Clear();
                var owner = await db.SessionMetrics
                    .AsNoTracking()
                    .Where(m => m.TenantId == who.TenantId && m.SessionId == request.SessionId)
                    .Select(m => (Guid?)m.DeviceId)
                    .SingleOrDefaultAsync(ct)
                    .ConfigureAwait(false);
                if (owner is null)
                {
                    throw;
                }

                return owner == who.DeviceId ? Results.NoContent() : AnotherDevices();
            }

            return Results.NoContent();
        })
        .WithName("PostSessionMetric")
        .WithSummary("Records one session's counts and times. Never content.");

        return group;
    }

    private static IResult AnotherDevices() =>
        Results.Json(new { error = "session_of_another_device", message = "Another PC reported this session." }, statusCode: StatusCodes.Status409Conflict);
}
