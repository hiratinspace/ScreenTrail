using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Providers;

namespace ScreenTrail.Api.Publish;

/// <summary>One recorded publish with the names of who sent it and from which PC, as the owner's page shows it.</summary>
/// <param name="Unconfirmed">Destinations that neither landed nor failed: the publish ended before they answered, so they may be on the ticket.</param>
public sealed record PublishRecord(
    DateTimeOffset At,
    string Technician,
    string Device,
    string TicketId,
    string NoteType,
    IReadOnlyList<string> Destinations,
    int Minutes,
    int Landed,
    int Failed,
    int Unconfirmed);

/// <param name="Next">What to ask for to get the publishes before these; null when there are none.</param>
public sealed record PublishRecordPage(IReadOnlyList<PublishRecord> Publishes, string? Next);

/// <summary>
/// The record of publishes (ST-188): one row for each publish that was sent on to the tenant's PSA, so
/// that an owner can see who posted to which ticket, when, and what became of it. Ids, times and counts
/// only: never the note, the ticket's summary or a company's name (INV-7, INV-10). Kept
/// <see cref="KeptDays"/> days.
///
/// A row is one press of Publish or Retry, not one session: a retry sends only what had not landed, and a
/// second publish of the same session is a second note on the ticket, which is what an owner looks for.
/// The rows of one session share its id.
/// </summary>
public static partial class PublishRecords
{
    /// <summary>How long a row is kept: a year and a month, so a question about last year's bill can be answered.</summary>
    public const int KeptDays = 400;

    /// <summary>How many publishes one page of the owner's list holds.</summary>
    public const int PageSize = 25;

    /// <summary>
    /// Writes the row for one publish that has ended. Never throws: the note is on the ticket whatever
    /// happens here, and an error in its place would have the technician send it again. A row that could
    /// not be written is said in the log, by whose publish it was (ids only) and the exception's type.
    /// </summary>
    /// <param name="scopes">For a database context of the row's own, so nothing the publish left unsaved is saved with it or fails it.</param>
    /// <param name="answer">What became of each destination, or null when the publish ended with no answer (the caller had gone).</param>
    /// <param name="limit">How long the write may take. Not the request's own token, which may have ended already.</param>
    public static async Task WriteAsync(IServiceScopeFactory scopes, Caller who, PublishBundle bundle, DateTimeOffset at, PublishResponse? answer, TimeSpan limit, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(bundle);
        try
        {
            using var timer = new CancellationTokenSource(limit);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ScreenTrailContext>();
            var destinations = bundle.Destinations.Distinct(StringComparer.Ordinal).ToList();
            _ = db.PublishEvents.Add(new PublishEvent
            {
                Id = Guid.NewGuid(),
                TenantId = who.TenantId,
                UserId = who.UserId,
                DeviceId = who.DeviceId,
                At = at,
                SessionId = bundle.SessionId,
                TicketId = bundle.TicketId,
                NoteType = bundle.NoteType,
                Destinations = string.Join(',', destinations),
                Minutes = destinations.Contains(Destinations.TimeEntry, StringComparer.Ordinal) ? bundle.Minutes : 0,
                Landed = answer?.Results.Count(r => r.Ok) ?? 0,
                Failed = answer?.Results.Count(r => !r.Ok && !MayHaveLanded(r)) ?? 0,
            });
            _ = await db.SaveChangesAsync(timer.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            NotRecorded(log, who.TenantId, who.UserId, who.DeviceId, e.GetType().Name);
        }
    }

    /// <summary>One tenant's publishes, newest first, or null when <paramref name="before"/> is not a page's <see cref="PublishRecordPage.Next"/>.</summary>
    public static async Task<PublishRecordPage?> PageAsync(ScreenTrailContext db, Guid tenantId, string? before, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        // The index is (TenantId, At), so a page reads its own rows and not the tenant's whole history. The
        // sweep runs once a day; a row past its age is not shown while it waits for it.
        var kept = Oldest(now);
        var rows = db.PublishEvents.AsNoTracking().Where(p => p.TenantId == tenantId && p.At >= kept);
        if (before is not null)
        {
            if (!TryReadPlace(before, out var at, out var id))
            {
                return null;
            }

            // By time and then by id, so publishes of the same moment on either side of a page are each shown
            // once. The time stands on its own first, so the index starts at the page and not at today.
            rows = rows.Where(p => p.At <= at && (p.At < at || p.Id.CompareTo(id) < 0));
        }

        var page = await rows
            .OrderByDescending(p => p.At).ThenByDescending(p => p.Id)
            .Take(PageSize + 1)
            .Join(db.Users.Where(u => u.TenantId == tenantId), p => p.UserId, u => u.Id, (p, u) => new { Row = p, Technician = u.DisplayName })
            .Join(db.Devices.Where(d => d.TenantId == tenantId), p => p.Row.DeviceId, d => d.Id, (p, d) => new { p.Row, p.Technician, Device = d.Name })
            .OrderByDescending(p => p.Row.At).ThenByDescending(p => p.Row.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var shown = page.Take(PageSize).ToList();
        return new PublishRecordPage(
            [.. shown.Select(p =>
            {
                var destinations = p.Row.Destinations.Split(',', StringSplitOptions.RemoveEmptyEntries);
                return new PublishRecord(
                    p.Row.At,
                    p.Technician,
                    p.Device,
                    p.Row.TicketId,
                    p.Row.NoteType,
                    destinations,
                    p.Row.Minutes,
                    p.Row.Landed,
                    p.Row.Failed,
                    Math.Max(0, destinations.Length - p.Row.Landed - p.Row.Failed));
            })],
            page.Count > PageSize ? Place(shown[^1].Row) : null);
    }

    /// <summary>Deletes every tenant's rows older than <see cref="KeptDays"/> days, and says how many.</summary>
    public static Task<int> PruneAsync(ScreenTrailContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var kept = Oldest(now);
        return db.PublishEvents.Where(p => p.At < kept).ExecuteDeleteAsync(ct);
    }

    private static DateTimeOffset Oldest(DateTimeOffset now) => now.AddDays(-KeptDays);

    /// <summary>It was sent and nothing said whether it was taken: the note may be on the ticket, so it did not fail.</summary>
    private static bool MayHaveLanded(PublishResultJson result) =>
        result.Kind == Publisher.TimedOut || string.Equals(result.Kind, nameof(ProviderErrorKind.Unknown), StringComparison.OrdinalIgnoreCase);

    /// <summary>A row's place in the list. It names a time and a row, never a tenant: the list is always the session's own.</summary>
    private static string Place(PublishEvent row) => string.Create(CultureInfo.InvariantCulture, $"{row.At.UtcTicks}-{row.Id:N}");

    private static bool TryReadPlace(string place, out DateTimeOffset at, out Guid id)
    {
        at = default;
        id = default;
        var parts = place.Split('-');
        if (parts.Length != 2
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(parts[1], "N", out id))
        {
            return false;
        }

        at = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A publish by technician {UserId} of tenant {TenantId} from device {DeviceId} was not recorded ({ExceptionType}). The publish itself is unaffected.")]
    private static partial void NotRecorded(ILogger logger, Guid tenantId, Guid userId, Guid deviceId, string exceptionType);
}
