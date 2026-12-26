using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Publish;
using ScreenTrail.Api.Tests.Tenancy;

namespace ScreenTrail.Api.Tests.Publish;

/// <summary>
/// The record of publishes on a real Postgres (ST-188): the page's place is a time and a uuid compared in
/// the database, which SQLite and Npgsql translate on their own, and Postgres keeps microseconds where the
/// service has finer ones. Skips without <see cref="PostgresApiFixture.Variable"/>; fails on CI without it.
/// </summary>
public sealed class PostgresPublishRecordTests(PostgresApiFixture api) : IClassFixture<PostgresApiFixture>
{
    [Fact]
    public async Task ThePagesShowEveryPublishOnceOnPostgres()
    {
        api.RequirePostgres();
        var who = await api.SeedTechnicianAsync();
        // Three publishes at each of twenty moments, none on a whole microsecond.
        var now = new DateTimeOffset((DateTimeOffset.UtcNow.UtcTicks / 10 * 10) + 7, TimeSpan.Zero);
        await SeedAsync(who, Enumerable.Range(0, 60).Select(i => (now.AddMinutes(-(i / 3)), $"T-{i}")));

        var seen = new List<PublishRecord>();
        string? next = null;
        do
        {
            var page = await api.UseAsync(db => PublishRecords.PageAsync(db, who.TenantId, next, now.AddMinutes(1), TestContext.Current.CancellationToken));
            seen.AddRange(page!.Publishes);
            next = page.Next;
        }
        while (next is not null && seen.Count < 200);

        Assert.Equal(60, seen.Count);
        Assert.Equal(60, seen.Select(p => p.TicketId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(seen.Select(p => p.At).OrderDescending(), seen.Select(p => p.At));
    }

    [Fact]
    public async Task ARecordIsWrittenAndDeletedAtItsAgeOnPostgres()
    {
        api.RequirePostgres();
        var who = await api.SeedTechnicianAsync();
        var now = DateTimeOffset.UtcNow;
        await SeedAsync(who, [(now.AddDays(-400).AddSeconds(1), "KEPT"), (now.AddDays(-400).AddSeconds(-1), "OLD")]);

        await WriteAsync(who, now);
        var removed = await api.UseAsync(db => PublishRecords.PruneAsync(db, now, TestContext.Current.CancellationToken));

        Assert.Equal(1, removed);
        Assert.Equal(["48213", "KEPT"], await TicketsAsync(who.TenantId));
    }

    [Fact]
    public async Task ARecordForATenantThatWasDeletedMeanwhileIsRefusedAndNothingThrows()
    {
        api.RequirePostgres();
        var who = await api.SeedTechnicianAsync();
        _ = await api.UseAsync(db => ScreenTrail.Api.Tenancy.Offboarding.DeleteTenantAsync(db, who.TenantId, TestContext.Current.CancellationToken));

        await WriteAsync(who, DateTimeOffset.UtcNow);

        Assert.Empty(await TicketsAsync(who.TenantId));
    }

    private Task WriteAsync((Guid TenantId, Guid UserId, Guid DeviceId) who, DateTimeOffset at) => PublishRecords.WriteAsync(
        api.Services.GetRequiredService<IServiceScopeFactory>(),
        new Caller(who.TenantId, who.UserId, who.DeviceId, null!, null!, null!),
        new PublishBundle { SessionId = "s-1", TicketId = "48213", Minutes = 30, Destinations = ["ticket_note", "time_entry"], Note = null! },
        at,
        new PublishResponse([new PublishResultJson("ticket_note", true), new PublishResultJson("time_entry", true)]),
        TimeSpan.FromSeconds(5),
        NullLogger.Instance);

    private Task<List<string>> TicketsAsync(Guid tenantId) => api.UseAsync(db => db.PublishEvents.AsNoTracking()
        .Where(p => p.TenantId == tenantId)
        .OrderByDescending(p => p.At)
        .Select(p => p.TicketId)
        .ToListAsync(TestContext.Current.CancellationToken));

    private Task<int> SeedAsync((Guid TenantId, Guid UserId, Guid DeviceId) who, IEnumerable<(DateTimeOffset At, string TicketId)> rows) => api.UseAsync(db =>
    {
        db.PublishEvents.AddRange(rows.Select(row => new PublishEvent { Id = Guid.NewGuid(), TenantId = who.TenantId, UserId = who.UserId, DeviceId = who.DeviceId, At = row.At, SessionId = "s-1", TicketId = row.TicketId, NoteType = "internal", Destinations = "ticket_note", Landed = 1 }));
        return db.SaveChangesAsync(TestContext.Current.CancellationToken);
    });
}
