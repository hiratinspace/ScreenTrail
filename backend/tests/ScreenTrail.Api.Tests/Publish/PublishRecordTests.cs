using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Logging;
using ScreenTrail.Api.Providers.ConnectWise;
using ScreenTrail.Api.Publish;
using ScreenTrail.Api.Summarize;
using ScreenTrail.Api.Tenancy;
using ScreenTrail.Api.Tests.Providers.ConnectWise;

namespace ScreenTrail.Api.Tests.Publish;

/// <summary>
/// The record of publishes (ST-188): one row for each publish sent on, with ids, times and counts and no
/// text; a record that cannot be written changes nothing about the publish; and the owner's list shows
/// their own tenant's rows and nobody else any.
/// </summary>
public sealed class PublishRecordTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static readonly Uri Publish = new("/v1/sessions/publish", UriKind.Relative);

    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task APublishIsOneRowWithTheTokensIdsAndWhatBecameOfIt()
    {
        using var host = Host(new ScriptedConnectWise());
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;
        var from = DateTimeOffset.UtcNow;

        using var response = await client.PostAsJsonAsync(Publish, Bundle(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = Assert.Single(await RowsAsync(who.TenantId));
        Assert.Equal((who.UserId, who.DeviceId), (row.UserId, row.DeviceId));
        Assert.InRange(row.At, from, DateTimeOffset.UtcNow);
        Assert.Equal(("s-0001", "48213", "internal", "ticket_note,time_entry", 30, 2, 0), (row.SessionId, row.TicketId, row.NoteType, row.Destinations, row.Minutes, row.Landed, row.Failed));
    }

    [Fact]
    public async Task AMinuteIsRecordedOnlyForATimeEntryAndADestinationNamedTwiceOnlyOnce()
    {
        using var host = Host(new ScriptedConnectWise());
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;

        using var response = await client.PostAsJsonAsync(Publish, Bundle() with { Destinations = ["ticket_note", "ticket_note"], NoteType = "discussion" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = Assert.Single(await RowsAsync(who.TenantId));
        Assert.Equal(("discussion", "ticket_note", 0, 1, 0), (row.NoteType, row.Destinations, row.Minutes, row.Landed, row.Failed));
    }

    [Fact]
    public async Task APartialFailureCountsWhatLandedAndWhatDidNotAndItsRetryIsARowOfItsOwn()
    {
        var cw = new ScriptedConnectWise { FailingRoute = ("/time/entries", HttpStatusCode.Forbidden) };
        using var host = Host(cw);
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;

        using var first = await client.PostAsJsonAsync(Publish, Bundle(), TestContext.Current.CancellationToken);
        cw.FailingRoute = null;
        using var retry = await client.PostAsJsonAsync(Publish, Bundle() with { Destinations = ["time_entry"] }, TestContext.Current.CancellationToken);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, retry.StatusCode));
        var rows = await RowsAsync(who.TenantId);
        Assert.Equal([("ticket_note,time_entry", 1, 1), ("time_entry", 1, 0)], rows.Select(r => (r.Destinations, r.Landed, r.Failed)));
        Assert.All(rows, r => Assert.Equal("s-0001", r.SessionId));
    }

    [Fact]
    public async Task ANoteThatLandedWithoutAScreenshotLanded()
    {
        using var host = Host(new ScriptedConnectWise { FailingRoute = ("/system/documents", HttpStatusCode.BadRequest) });
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;

        using var response = await client.PostAsJsonAsync(Publish, Bundle() with { Destinations = ["ticket_note"], Frames = [new PublishFrame("f-1", "/9j/4AAQSkZJRg==")] }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = Assert.Single(await RowsAsync(who.TenantId));
        Assert.Equal((1, 0), (row.Landed, row.Failed));
    }

    [Fact]
    public async Task EveryPublishThatReachedThePsaIsARowSoTwoNotesOnATicketAreTwoRows()
    {
        // The endpoint sends whatever it is asked to send, so a repeat is a second note on the ticket. The
        // record says so: one row for each, tied by the session's id, and never more rows than sends.
        var cw = new ScriptedConnectWise();
        using var host = Host(cw);
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;
        var bundle = Bundle() with { Destinations = ["ticket_note"] };

        using var once = await client.PostAsJsonAsync(Publish, bundle, TestContext.Current.CancellationToken);
        using var again = await client.PostAsJsonAsync(Publish, bundle, TestContext.Current.CancellationToken);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (once.StatusCode, again.StatusCode));
        Assert.Equal(cw.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/notes", StringComparison.Ordinal)), (await RowsAsync(who.TenantId)).Count);
    }

    [Fact]
    public async Task ARequestThatSendsNothingIsNoRow()
    {
        using var host = Host(new ScriptedConnectWise());
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;
        var other = await api.SeedTechnicianAsync();
        using var unconnected = Bearer(host, api.Issuer.ForDevice(other.TenantId, other.UserId, other.DeviceId).Token);

        using var refused = await client.PostAsJsonAsync(Publish, Bundle() with { TicketId = string.Empty }, TestContext.Current.CancellationToken);
        using var noPsa = await unconnected.PostAsJsonAsync(Publish, Bundle(), TestContext.Current.CancellationToken);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.NotImplemented), (refused.StatusCode, noPsa.StatusCode));
        Assert.Empty(await RowsAsync(who.TenantId));
        Assert.Empty(await RowsAsync(other.TenantId));
    }

    [Theory]
    [InlineData("s-0001\0")]
    [InlineData("s-0001\n")]
    [InlineData("s 0001")]
    [InlineData("s-0001\u00e9")]
    public async Task ASessionIdThatIsNotOneIsRefusedBeforeAnythingIsSent(string sessionId)
    {
        // Every value the record holds is checked first, so a publish that is sent can be recorded.
        var cw = new ScriptedConnectWise();
        using var host = Host(cw);
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;

        using var response = await client.PostAsJsonAsync(Publish, Bundle() with { SessionId = sessionId }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("That session id is not an identifier.", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Empty(cw.Requests);
        Assert.Empty(await RowsAsync(who.TenantId));
    }

    [Fact]
    public async Task ASessionIdAsTheClientMakesThemIsPublishedAndRecorded()
    {
        // SessionMachine: a new Guid in its "D" form, which every stored session has.
        using var host = Host(new ScriptedConnectWise());
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;
        var id = Guid.NewGuid().ToString("D");

        using var response = await client.PostAsJsonAsync(Publish, Bundle() with { SessionId = id }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, Assert.Single(await RowsAsync(who.TenantId)).SessionId);
    }

    [Fact]
    public void TheLongestOfEachValueThatPassesTheChecksFitsItsColumn()
    {
        // Postgres refuses a longer value and SQLite does not, so the widths are compared here.
        var longest = Bundle() with
        {
            SessionId = new string('s', 64),
            TicketId = new string('9', PublishLimits.MaxTicketIdLength),
            NoteType = "discussion",
            Minutes = PublishLimits.MaxMinutes,
            Destinations = [.. Destinations.Known],
        };
        Assert.Null(PublishLimits.Check(longest));
        int Width(string property) => typeof(PublishEvent).GetProperty(property)!.GetCustomAttributes(typeof(System.ComponentModel.DataAnnotations.MaxLengthAttribute), false)
            .Cast<System.ComponentModel.DataAnnotations.MaxLengthAttribute>().Single().Length;

        Assert.True(longest.SessionId.Length <= Width(nameof(PublishEvent.SessionId)));
        Assert.True(longest.TicketId.Length <= Width(nameof(PublishEvent.TicketId)));
        Assert.True(longest.NoteType.Length <= Width(nameof(PublishEvent.NoteType)));
        Assert.True(string.Join(',', longest.Destinations).Length <= Width(nameof(PublishEvent.Destinations)));
        Assert.NotNull(PublishLimits.Check(longest with { SessionId = longest.SessionId + "s" }));
        Assert.NotNull(PublishLimits.Check(longest with { TicketId = longest.TicketId + "9" }));
        Assert.NotNull(PublishLimits.Check(longest with { NoteType = "discussion " }));
        Assert.NotNull(PublishLimits.Check(longest with { Minutes = PublishLimits.MaxMinutes + 1 }));
        Assert.NotNull(PublishLimits.Check(longest with { Minutes = -1 }));
        Assert.NotNull(PublishLimits.Check(longest with { Destinations = ["ticket_note", "ticket_note,x"] }));
        Assert.NotNull(PublishLimits.Check(longest with { Destinations = ["ticket_note", null!] }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecordThatCannotBeWrittenChangesNothingAboutThePublish(bool hangs)
    {
        // The database refuses the row, or never answers. The note is on the ticket once, the technician is
        // told it landed, and nothing invites them to send it again.
        var cw = new ScriptedConnectWise();
        var broken = new NoRecord(hangs);
        using var sink = new StringWriter();
        using var host = Host(cw, services =>
        {
            _ = services.AddLogging(logging => logging.AddProvider(new ScrubbingLoggerProvider(TextWriter.Synchronized(sink), LogLevel.Warning)));
            _ = services.ConfigureDbContext<ScreenTrailContext>(options => options.AddInterceptors(broken));
            _ = services.Configure<PublishOptions>(options => options.RecordLimit = hangs ? TimeSpan.FromMilliseconds(200) : options.RecordLimit);
        });
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;

        using var response = await client.PostAsJsonAsync(Publish, Bundle(), TestContext.Current.CancellationToken).WaitAsync(Settled, TestContext.Current.CancellationToken);
        var published = await response.Content.ReadFromJsonAsync<PublishResponse>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, broken.Tries);
        Assert.All(published!.Results, r => Assert.True(r.Ok));
        Assert.Single(cw.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/notes", StringComparison.Ordinal));
        Assert.Single(cw.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/time/entries", StringComparison.Ordinal));
        Assert.Empty(await RowsAsync(who.TenantId));

        // Said once, with whose publish it was, as ids and nothing else.
        var line = Assert.Single(sink.ToString().Split('\n'), l => l.Contains("was not recorded", StringComparison.Ordinal));
        Assert.All(new[] { who.TenantId, who.UserId, who.DeviceId }, id => Assert.Contains(id.ToString(), line, StringComparison.Ordinal));
        Assert.DoesNotContain("48213", line, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePublishAndItsRecordEndBeforeTheRequestDoes()
    {
        using var host = Host(new ScriptedConnectWise());
        var options = host.Services.GetRequiredService<IOptions<PublishOptions>>().Value;
        var request = host.Services.GetRequiredService<IOptions<RequestTimeoutOptions>>().Value.DefaultPolicy!.Timeout!.Value;

        Assert.True(options.Deadline + options.RecordLimit <= request - TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ADestinationThatNeverAnsweredIsNeitherLandedNorFailed()
    {
        // The time entry may be on the ticket, so the record does not say it failed.
        var clock = new HeldClock();
        var psa = new WatchedPsa();
        var cw = new ScriptedConnectWise { HangingRoute = "/time/entries" };
        using var host = Host(cw, services =>
        {
            clock.Install(services);
            psa.Install(services);
            _ = services.Configure<PublishOptions>(options => options.Deadline = TimeSpan.FromMilliseconds(500));
        });
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;

        var responding = client.PostAsJsonAsync(Publish, Bundle(), TestContext.Current.CancellationToken);
        await psa.NoteAnswered.WaitAsync(Settled, TestContext.Current.CancellationToken);
        await cw.Hung.WaitAsync(Settled, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        using var response = await responding.WaitAsync(Settled, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = Assert.Single(await RowsAsync(who.TenantId));
        Assert.Equal((1, 0), (row.Landed, row.Failed));
        Assert.Equal(1, Assert.Single((await ListAsync(host, who.TenantId)).Publishes).Unconfirmed);
    }

    [Fact]
    public async Task APublishWhoseCallerWentAwayIsStillRecorded()
    {
        var cw = new ScriptedConnectWise { HangingRoute = "/time/entries" };
        using var host = Host(cw);
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;
        using var gone = new CancellationTokenSource();

        var responding = client.PostAsJsonAsync(Publish, Bundle(), gone.Token);
        await cw.Hung.WaitAsync(Settled, TestContext.Current.CancellationToken);
        await gone.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => responding);

        var until = DateTime.UtcNow + Settled;
        List<PublishEvent> rows;
        while ((rows = await RowsAsync(who.TenantId)).Count == 0 && DateTime.UtcNow < until)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var row = Assert.Single(rows);
        Assert.Equal((0, 0), (row.Landed, row.Failed));
    }

    [Fact]
    public async Task NoTextOfThePublishIsInAnyTable()
    {
        const string Marker = "Zanzibar";
        using var host = Host(new ScriptedConnectWise { TicketCompany = $"{Marker} Dental" });
        var (who, client) = await ConnectedAsync(host);
        using var disposed = client;
        var bundle = Bundle() with
        {
            Company = $"{Marker} Dental",
            Reviewer = $"{Marker} Reviewer",
            Destinations = ["ticket_note", "time_entry", "kb_article"],
            Note = new DraftJson
            {
                Problem = $"{Marker} problem",
                Steps = [new DraftStepJson { Text = $"{Marker} step", Confidence = "high", FrameRefs = ["f-1"] }],
                Result = $"{Marker} result",
                FollowUps = [$"{Marker} follow-up"],
                SuggestedTitle = $"{Marker} title",
                SuggestedTimeMinutes = 30,
                KbCandidate = true,
                KbReason = $"{Marker} reason",
                Source = "cloud",
                PromptVersion = "note_v2",
            },
        };

        using var response = await client.PostAsJsonAsync(Publish, bundle, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(await RowsAsync(who.TenantId));
        Assert.Empty(await api.UseAsync(async db =>
        {
            var hits = new List<string>();
            await db.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            foreach (var table in db.Model.GetEntityTypes().Select(e => e.GetTableName()!).Distinct(StringComparer.Ordinal))
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
#pragma warning disable CA2100 // The table names come from the EF model, not from input.
                command.CommandText = $"SELECT * FROM \"{table}\"";
#pragma warning restore CA2100
                await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                {
                    hits.AddRange(Enumerable.Range(0, reader.FieldCount)
                        .Where(i => reader.GetValue(i) is string text && text.Contains(Marker, StringComparison.OrdinalIgnoreCase))
                        .Select(i => $"{table}.{reader.GetName(i)}"));
                }
            }

            return hits;
        }));
    }

    [Fact]
    public async Task TheListIsNewestFirstAPageAtATimeAndLosesNoneSentAtTheSameMoment()
    {
        var who = await api.SeedTechnicianAsync();
        var now = DateTimeOffset.UtcNow;
        // Sixty publishes at twenty moments: three share each, across both page boundaries.
        await SeedRowsAsync(who, Enumerable.Range(0, 60).Select(i => (now.AddMinutes(-(i / 3)), $"T-{i}")));

        var seen = new List<PublishRecord>();
        var pages = 0;
        string? next = null;
        do
        {
            var page = await ListAsync(api, who.TenantId, next);
            seen.AddRange(page.Publishes);
            next = page.Next;
            pages++;
        }
        while (next is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(60, seen.Select(p => p.TicketId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(60, seen.Count);
        Assert.Equal(seen.Select(p => p.At).OrderDescending(), seen.Select(p => p.At));
        Assert.All(seen, p => Assert.Equal(("A Technician", "TECH-LAPTOP"), (p.Technician, p.Device)));
    }

    [Fact]
    public async Task ALastPageThatIsExactlyFullHasNoNext()
    {
        var who = await api.SeedTechnicianAsync();
        await SeedRowsAsync(who, Enumerable.Range(0, PublishRecords.PageSize).Select(i => (DateTimeOffset.UtcNow.AddMinutes(-i), $"T-{i}")));

        var page = await ListAsync(api, who.TenantId);

        Assert.Equal(PublishRecords.PageSize, page.Publishes.Count);
        Assert.Null(page.Next);
    }

    [Fact]
    public async Task AnOwnerReadsTheirOwnTenantsPublishesAndNoOthers()
    {
        var mine = await api.SeedTechnicianAsync();
        var theirs = await api.SeedTechnicianAsync();
        var now = DateTimeOffset.UtcNow;
        await SeedRowsAsync(mine, [(now, "MINE")]);
        await SeedRowsAsync(theirs, Enumerable.Range(0, PublishRecords.PageSize + 1).Select(i => (now.AddMinutes(-i), $"THEIRS-{i}")));

        // Nor by following the other tenant's own link to its next page.
        var link = (await ListAsync(api, theirs.TenantId)).Next;

        Assert.NotNull(link);
        Assert.Equal(["MINE"], (await ListAsync(api, mine.TenantId)).Publishes.Select(p => p.TicketId));
        Assert.Empty((await ListAsync(api, mine.TenantId, link)).Publishes);
    }

    [Fact]
    public async Task ATechnicianCannotReadTheList()
    {
        var who = await api.SeedTechnicianAsync();
        await SeedRowsAsync(who, [(DateTimeOffset.UtcNow, "48213")]);
        using var device = Bearer(api, api.Issuer.ForDevice(who.TenantId, who.UserId, who.DeviceId).Token);

        using var response = await device.GetAsync(new Uri("/v1/admin/publishes", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("1-2")]
    [InlineData("-5-00000000000000000000000000000000")]
    [InlineData("9223372036854775807-00000000000000000000000000000000")]
    public async Task APageThatIsNotOneIsRefusedInWords(string before)
    {
        var who = await api.SeedTechnicianAsync();
        using var owner = await api.OwnerClientAsync(api, who.TenantId);

        using var response = await owner.GetAsync(new Uri($"/v1/admin/publishes?before={before}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("bad_page", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARowIsKeptFourHundredDaysAndDeletedAfter()
    {
        var who = await api.SeedTechnicianAsync();
        var other = await api.SeedTechnicianAsync();
        var now = DateTimeOffset.UtcNow;
        var edge = now.AddDays(-400);
        await SeedRowsAsync(who, [(edge, "ON-THE-DAY"), (edge.AddMilliseconds(-1), "A-MOMENT-OLDER")]);
        await SeedRowsAsync(other, [(edge.AddDays(-1), "ANOTHER-TENANTS-OLD")]);

        // Not shown once it is too old, whether or not the sweep has been by.
        var shown = await api.UseAsync(db => PublishRecords.PageAsync(db, who.TenantId, null, now, TestContext.Current.CancellationToken));
        var removed = await api.UseAsync(db => PublishRecords.PruneAsync(db, now, TestContext.Current.CancellationToken));

        Assert.Equal(["ON-THE-DAY"], shown!.Publishes.Select(p => p.TicketId));
        Assert.Equal(2, removed);
        Assert.Equal(["ON-THE-DAY"], (await RowsAsync(who.TenantId)).Select(r => r.TicketId));
        Assert.Empty(await RowsAsync(other.TenantId));
    }

    [Fact]
    public async Task TheSweepDeletesSoonAfterTheServiceStartsAndThenEveryDay()
    {
        // A tenant that publishes nothing more has its old rows deleted all the same.
        var clock = new HeldClock();
        var who = await api.SeedTechnicianAsync();
        await SeedRowsAsync(who, [(clock.GetUtcNow().AddDays(-401), "OLD"), (clock.GetUtcNow().AddDays(-399.5), "TOMORROW")]);
        using var sweep = new PublishRecordSweep(api.Services.GetRequiredService<IServiceScopeFactory>(), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<PublishRecordSweep>.Instance);

        await sweep.StartAsync(TestContext.Current.CancellationToken);
        await AdvanceUntilAsync(clock, PublishRecordSweep.AfterStart, async () => (await RowsAsync(who.TenantId)).Count == 1);
        Assert.Equal(["TOMORROW"], (await RowsAsync(who.TenantId)).Select(r => r.TicketId));
        await AdvanceUntilAsync(clock, PublishRecordSweep.Every, async () => (await RowsAsync(who.TenantId)).Count == 0);
        await sweep.StopAsync(TestContext.Current.CancellationToken);

        Assert.Empty(await RowsAsync(who.TenantId));
    }

    [Fact]
    public void TheServiceRunsTheSweep() =>
        Assert.Contains(api.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), s => s is PublishRecordSweep);

    [Fact]
    public async Task OffboardingTakesTheRecordsWithIt()
    {
        var who = await api.SeedTechnicianAsync();
        await SeedRowsAsync(who, [(DateTimeOffset.UtcNow, "48213")]);

        var counted = await api.UseAsync(db => Offboarding.CountRowsAsync(db, who.TenantId, TestContext.Current.CancellationToken));
        _ = await api.UseAsync(db => Offboarding.DeleteTenantAsync(db, who.TenantId, TestContext.Current.CancellationToken));

        Assert.Contains(("publish_events", 1), counted);
        Assert.Empty(await RowsAsync(who.TenantId));
    }

    /// <summary>Moves the clock once, then waits on the real one for what that sets off.</summary>
    private static async Task AdvanceUntilAsync(HeldClock clock, TimeSpan by, Func<Task<bool>> done)
    {
        var until = DateTime.UtcNow + Settled;
        // The service may not have asked for its timer yet, so a small step is given until it has.
        clock.Advance(by);
        while (!await done() && DateTime.UtcNow < until)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static PublishBundle Bundle() => new()
    {
        SessionId = "s-0001",
        TicketId = "48213",
        NoteType = "internal",
        Minutes = 30,
        StartedAt = PublishDates.StartedAt,
        Destinations = ["ticket_note", "time_entry"],
        Note = new DraftJson
        {
            Problem = "Printer offline in reception.",
            Steps = [new DraftStepJson { Text = "Checked the spooler service; it was stopped.", Confidence = "high", FrameRefs = ["f-1"] }],
            Result = "Printing works again.",
            FollowUps = [],
            SuggestedTitle = "Printer offline",
            SuggestedTimeMinutes = 23,
            KbCandidate = false,
            KbReason = "One-off fix",
            Source = "cloud",
            PromptVersion = "note_v2",
        },
        Frames = [],
    };

    private Task<List<PublishEvent>> RowsAsync(Guid tenantId) => api.UseAsync(db => db.PublishEvents.AsNoTracking()
        .Where(p => p.TenantId == tenantId)
        .OrderBy(p => p.At)
        .ToListAsync(TestContext.Current.CancellationToken));

    private Task<int> SeedRowsAsync((Guid TenantId, Guid UserId, Guid DeviceId) who, IEnumerable<(DateTimeOffset At, string TicketId)> rows) => api.UseAsync(db =>
    {
        db.PublishEvents.AddRange(rows.Select(row => new PublishEvent
        {
            Id = Guid.NewGuid(),
            TenantId = who.TenantId,
            UserId = who.UserId,
            DeviceId = who.DeviceId,
            At = row.At,
            SessionId = "s-1",
            TicketId = row.TicketId,
            NoteType = "internal",
            Destinations = "ticket_note",
            Landed = 1,
        }));
        return db.SaveChangesAsync(TestContext.Current.CancellationToken);
    });

    private async Task<PublishRecordPage> ListAsync(WebApplicationFactory<Program> host, Guid tenantId, string? before = null)
    {
        using var owner = await host.OwnerClientAsync(api, tenantId);
        using var response = await owner.GetAsync(new Uri($"/v1/admin/publishes{(before is null ? string.Empty : $"?before={before}")}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PublishRecordPage>(JsonSerializerOptions.Web, TestContext.Current.CancellationToken))!;
    }

    private WebApplicationFactory<Program> Host(ScriptedConnectWise cw, Action<IServiceCollection>? services = null) => api.WithWebHostBuilder(builder =>
    {
        _ = builder.UseSetting("ConnectWise:ClientId", "11111111-2222-3333-4444-555555555555");
        _ = builder.ConfigureTestServices(collection =>
        {
            _ = collection.Configure<HttpClientFactoryOptions>(
                nameof(ConnectWiseProvider),
                options => options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = cw));
            services?.Invoke(collection);
        });
    });

    private async Task<((Guid TenantId, Guid UserId, Guid DeviceId) Who, HttpClient Client)> ConnectedAsync(WebApplicationFactory<Program> host)
    {
        var who = await api.SeedTechnicianAsync();
        var client = Bearer(host, api.Issuer.ForDevice(who.TenantId, who.UserId, who.DeviceId).Token);
        using var put = await client.StoreIntegrationAsOwnerAsync(api, "connectwise", new StoreIntegrationRequest("https://na.myconnectwise.net", "acme+PUB:PRIV-1234"));
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        return (who, client);
    }

    private static HttpClient Bearer(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>A database that takes every write but the record of a publish: it fails that one, or never answers it.</summary>
    private sealed class NoRecord(bool hangs) : SaveChangesInterceptor
    {
        private int _tries;

        public int Tries => _tries;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<PublishEvent>().Any())
            {
                _ = Interlocked.Increment(ref _tries);
                if (hangs)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                throw new DbUpdateException("The database refused the row.");
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
