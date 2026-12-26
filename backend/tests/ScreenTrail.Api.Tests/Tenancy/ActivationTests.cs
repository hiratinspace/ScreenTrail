using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// ST-010's device side: an invite's code activates a device and binds it to the tenant (AC1), a seat
/// is counted per active device and the one past the limit is refused in the words the spec gives
/// (AC2), a refresh token buys access tokens until the device is revoked, and offboarding leaves no row
/// of the tenant behind (AC4's deletion; the receipt email waits for a mail provider).
/// </summary>
public sealed class ActivationTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task AnInviteCodeActivatesADeviceAndBindsItToTheTenant()
    {
        var (tenantId, invite) = await InviteAsync(seats: 5, "t.ortiz@acme.example");
        using var client = api.CreateClient();

        using var response = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "TECH-LAPTOP"), TestContext.Current.CancellationToken);
        var activated = await response.Content.ReadFromJsonAsync<ActivatedDevice>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Acme IT", activated!.TenantName);
        Assert.NotEmpty(activated.RefreshToken);
        Assert.NotEmpty(activated.AccessToken);
        Assert.True(activated.ExpiresAt > DateTimeOffset.UtcNow);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", activated.AccessToken);
        var me = await client.GetFromJsonAsync<MeResponse>(new Uri("/v1/me", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(tenantId, me!.Tenant.Id);
        Assert.Equal("TECH-LAPTOP", me.Device.Name);
        Assert.Equal("t.ortiz@acme.example", me.User.Email);
    }

    [Fact]
    public async Task ACodeIsOneUseAndGoesStaleAfterSeventyTwoHours()
    {
        var (tenantId, invite) = await InviteAsync(seats: 5, "a@acme.example");
        using var client = api.CreateClient();
        using var first = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "ONE"), TestContext.Current.CancellationToken);
        using var again = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "TWO"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("already been used", await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var stale = await api.UseAsync(db => Invites.CreateAsync(db, tenantId, "b@acme.example", "B", new FrozenTime(DateTimeOffset.UtcNow - Invites.Lifetime - TimeSpan.FromMinutes(1))));
        using var expired = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(stale.Code, "THREE"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Contains("expired", await expired.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        using var wrong = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest("NOPE-NOPE-NO", "FOUR"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task TheSixthDeviceOnAFiveSeatTenantIsRefusedInTheSpecsWords()
    {
        var (tenantId, _) = await InviteAsync(seats: 5, "first@acme.example");
        using var client = api.CreateClient();
        for (var i = 0; i < 5; i++)
        {
            var invite = await api.UseAsync(db => Invites.CreateAsync(db, tenantId, $"tech{i}@acme.example", $"Tech {i}", TimeProvider.System));
            using var ok = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, $"LAPTOP-{i}"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        var sixth = await api.UseAsync(db => Invites.CreateAsync(db, tenantId, "tech6@acme.example", "Tech 6", TimeProvider.System));
        using var refused = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(sixth.Code, "LAPTOP-6"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Seat limit reached. Ask your ScreenTrail owner for another seat.", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(5, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == tenantId)));
    }

    [Fact]
    public async Task ARevokedDeviceGivesItsSeatBack()
    {
        // 2026-10-12 review, T-176. A seat is an active device: a lost laptop that is revoked must free
        // its seat for the replacement, or the tenant pays for a machine that no longer exists.
        var (tenantId, invite) = await InviteAsync(seats: 1, "lost@acme.example");
        using var client = api.CreateClient();
        using var first = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "LOST-LAPTOP"), TestContext.Current.CancellationToken);
        var lost = (await first.Content.ReadFromJsonAsync<ActivatedDevice>(TestContext.Current.CancellationToken))!;

        var early = await api.UseAsync(db => Invites.CreateAsync(db, tenantId, "lost@acme.example", "A Technician", TimeProvider.System));
        using var full = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(early.Code, "NEW-LAPTOP"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal("seat_limit", (await full.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("error").GetString());

        _ = await api.UseAsync(db => db.Devices
            .Where(d => d.Id == lost.DeviceId)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, DateTimeOffset.UtcNow)));
        var replacement = await api.UseAsync(db => Invites.CreateAsync(db, tenantId, "lost@acme.example", "A Technician", TimeProvider.System));
        using var seated = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(replacement.Code, "NEW-LAPTOP"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, seated.StatusCode);
        Assert.Equal(1, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == tenantId && d.RevokedAt == null)));
    }

    [Fact]
    public async Task ARefreshTokenBuysAccessTokensUntilTheDeviceIsRevoked()
    {
        var (_, invite) = await InviteAsync(seats: 1, "r@acme.example");
        using var client = api.CreateClient();
        using var activation = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "R"), TestContext.Current.CancellationToken);
        var activated = (await activation.Content.ReadFromJsonAsync<ActivatedDevice>(TestContext.Current.CancellationToken))!;

        using var refreshed = await client.PostAsJsonAsync(new Uri("/v1/devices/token", UriKind.Relative), new RefreshRequest(activated.RefreshToken), TestContext.Current.CancellationToken);
        var access = await refreshed.Content.ReadFromJsonAsync<AccessTokenResponse>(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.NotEmpty(access!.AccessToken);

        _ = await api.UseAsync(async db =>
        {
            var device = await db.Devices.SingleAsync(d => d.Id == activated.DeviceId);
            device.RevokedAt = DateTimeOffset.UtcNow;
            return await db.SaveChangesAsync();
        });
        using var revoked = await client.PostAsJsonAsync(new Uri("/v1/devices/token", UriKind.Relative), new RefreshRequest(activated.RefreshToken), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

        using var garbage = await client.PostAsJsonAsync(new Uri("/v1/devices/token", UriKind.Relative), new RefreshRequest("not-a-token"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, garbage.StatusCode);
    }

    [Fact]
    public void ATokenIsWellFormedOnlyInTheShapeItWasIssuedIn()
    {
        // 2026-11-15 review: the exchange refuses anything that could not be a refresh token before it
        // is hashed. Every token issued is 43 characters of base64url; nothing else is.
        var issued = Enumerable.Range(0, 200).Select(_ => DeviceTokens.Create()).ToList();

        Assert.Equal(43, DeviceTokens.Length);
        Assert.All(issued, token => Assert.True(DeviceTokens.IsWellFormed(token), token));
        var one = issued[0];
        Assert.False(DeviceTokens.IsWellFormed(null));
        Assert.False(DeviceTokens.IsWellFormed(string.Empty));
        Assert.False(DeviceTokens.IsWellFormed(one[..42]));
        Assert.False(DeviceTokens.IsWellFormed(one + "A"));
        Assert.False(DeviceTokens.IsWellFormed(one[..42] + "\n"));
        Assert.False(DeviceTokens.IsWellFormed(one[..42] + "+"));
        Assert.False(DeviceTokens.IsWellFormed(one[..42] + "="));
        Assert.False(DeviceTokens.IsWellFormed(new string('a', 4096)));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAA AAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task ATokenThatIsNotOneWeIssuedIsRefusedLikeARevokedOne(string token)
    {
        using var client = api.CreateClient();

        using var refused = await client.PostAsJsonAsync(new Uri("/v1/devices/token", UriKind.Relative), new RefreshRequest(token), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Empty(await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("/v1/devices/activate")]
    [InlineData("/v1/devices/token")]
    public async Task BothAnonymousDeviceRoutesReadAtMostSixteenKilobytes(string route)
    {
        // 2026-11-15 review: the token exchange had no limit of its own, so it read Kestrel's 30 MB.
        var endpoint = api.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == route);
        Assert.Equal(AdminSession.AnonymousBodyLimit, endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>()?.MaxRequestBodySize);

        using var client = api.CreateClient();
        var padded = "{\"refreshToken\":\"" + new string('a', (int)AdminSession.AnonymousBodyLimit) + "\"}";
        using var tooLarge = await client.PostAsync(new Uri(route, UriKind.Relative), new StringContent(padded, System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
    }

    [Fact]
    public async Task OffboardingDeletesEveryRowOfTheTenantAndNoOther()
    {
        var (gone, invite) = await InviteAsync(seats: 2, "gone@acme.example");
        var (kept, keptInvite) = await InviteAsync(seats: 2, "kept@birch.example");
        using var client = api.CreateClient();
        using var one = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(invite.Code, "GONE-1"), TestContext.Current.CancellationToken);
        using var two = await client.PostAsJsonAsync(new Uri("/v1/devices/activate", UriKind.Relative), new ActivateDeviceRequest(keptInvite.Code, "KEPT-1"), TestContext.Current.CancellationToken);
        _ = await api.UseAsync(async db =>
        {
            db.Integrations.Add(new Integration { Id = Guid.NewGuid(), TenantId = gone, Provider = "hudu", SiteUrl = "https://x.example", ConnectedAt = DateTimeOffset.UtcNow });
            db.CompanyMappings.Add(new CompanyMapping { Id = Guid.NewGuid(), TenantId = gone, PsaCompany = "Acme", DocCompanyId = "7", DocCompanyName = "Acme", Confidence = "manual", CreatedAt = DateTimeOffset.UtcNow });
            db.Owners.Add(new Owner { Id = Guid.NewGuid(), TenantId = gone, GoogleSubject = $"gone-{Guid.NewGuid():N}", Email = "owner@acme.example", DisplayName = "Owner", CreatedAt = DateTimeOffset.UtcNow });
            db.Owners.Add(new Owner { Id = Guid.NewGuid(), TenantId = kept, GoogleSubject = $"kept-{Guid.NewGuid():N}", Email = "owner@birch.example", DisplayName = "Owner", CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

        var deleted = await api.UseAsync(db => Offboarding.DeleteTenantAsync(db, gone));

        Assert.True(deleted.Rows > 0);
        Assert.Equal(0, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Id == gone)));
        Assert.Equal(0, await api.UseAsync(db => db.Users.CountAsync(u => u.TenantId == gone)));
        Assert.Equal(0, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == gone)));
        Assert.Equal(0, await api.UseAsync(db => db.Invites.CountAsync(i => i.TenantId == gone)));
        Assert.Equal(0, await api.UseAsync(db => db.Integrations.CountAsync(i => i.TenantId == gone)));
        Assert.Equal(0, await api.UseAsync(db => db.CompanyMappings.CountAsync(m => m.TenantId == gone)));
        Assert.Equal(0, await api.UseAsync(db => db.Owners.CountAsync(o => o.TenantId == gone)));
        Assert.Equal(1, await api.UseAsync(db => db.Owners.CountAsync(o => o.TenantId == kept)));
        Assert.Equal(1, await api.UseAsync(db => db.Devices.CountAsync(d => d.TenantId == kept)));
        Assert.Equal(1, await api.UseAsync(db => db.Tenants.CountAsync(t => t.Id == kept)));
    }

    [Fact]
    public async Task OffboardingLeavesNoRowInAnyTableThatBelongsToATenant()
    {
        // D-10. Every entity type the model gives a TenantId (and the tenant itself) gets a row for two
        // tenants; offboarding one must leave none of its rows in any of them, and every row of the other.
        // A table added later with a TenantId fails here until it has a row below and a line in
        // Offboarding.DeleteTenantAsync, so it cannot be forgotten by the one and not the other.
        var owned = await api.UseAsync(db => Task.FromResult(TenantOwned(db)));
        var unseeded = owned.Select(t => t.Type).Except([typeof(Tenant), .. TenantRows.Keys]).Select(t => t.Name).Order(StringComparer.Ordinal).ToList();
        Assert.True(unseeded.Count == 0, $"Add a row for {string.Join(", ", unseeded)} to TenantRows, and a line for it in Offboarding.DeleteTenantAsync.");

        var gone = await SeedEveryTenantTableAsync();
        var kept = await SeedEveryTenantTableAsync();
        foreach (var (type, key) in owned)
        {
            Assert.True(await CountAsync(type, key, gone) > 0, $"No {type.Name} row was seeded for the tenant being offboarded.");
        }

        // The keys to the tenant would take a forgotten table's rows along unsaid, so what the operator is
        // shown before confirming, and the receipt after, are held to every table too.
        var tables = await api.UseAsync(db => Task.FromResult(owned.Select(t => db.Model.FindEntityType(t.Type)!.GetTableName()!).ToList()));
        var counted = await api.UseAsync(db => Offboarding.CountRowsAsync(db, gone));
        Assert.Equal(tables.Order(StringComparer.Ordinal), counted.Select(c => c.Table).Order(StringComparer.Ordinal));

        var receipt = await api.UseAsync(db => Offboarding.DeleteTenantAsync(db, gone));

        Assert.Equal(counted.Sum(c => c.Rows), receipt.Rows);
        foreach (var (type, key) in owned)
        {
            Assert.True(await CountAsync(type, key, gone) == 0, $"Offboarding left {type.Name} rows of the offboarded tenant.");
            Assert.True(await CountAsync(type, key, kept) > 0, $"Offboarding deleted {type.Name} rows of another tenant.");
        }
    }

    [Fact]
    public async Task ADeviceWhoseTechnicianBelongsToAnotherTenantIsRefused()
    {
        // A device row that pairs one tenant with another tenant's technician is not a caller of
        // either: /v1/me would otherwise show the other tenant's technician, and so would a publish footer.
        // The database refuses such a row now (the test below), so one written before the key is planted
        // with the keys off.
        var (home, stranger) = await HomeAndStrangerAsync();
        var device = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            await db.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            _ = await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;", TestContext.Current.CancellationToken);
            try
            {
                db.Devices.Add(Mispaired(device, home, stranger));
                return await db.SaveChangesAsync();
            }
            finally
            {
                // The connection goes back to the pool as it came.
                _ = await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;", CancellationToken.None);
            }
        });
        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", api.Issuer.ForDevice(home, stranger, device).Token);

        using var me = await client.GetAsync(new Uri("/v1/me", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task TheDatabaseRefusesADeviceWhoseTechnicianBelongsToAnotherTenant()
    {
        var (home, stranger) = await HomeAndStrangerAsync();
        var device = Guid.NewGuid();

        _ = await Assert.ThrowsAsync<DbUpdateException>(() => api.UseAsync(db =>
        {
            db.Devices.Add(Mispaired(device, home, stranger));
            return db.SaveChangesAsync();
        }));

        Assert.False(await api.UseAsync(db => db.Devices.AnyAsync(d => d.Id == device)));
    }

    private static Device Mispaired(Guid device, Guid tenant, Guid stranger) =>
        new() { Id = device, TenantId = tenant, UserId = stranger, Name = "MISPAIRED", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow };

    /// <summary>A tenant, and a technician of another one.</summary>
    private async Task<(Guid Home, Guid Stranger)> HomeAndStrangerAsync()
    {
        var (home, _) = await InviteAsync(seats: 2, "home@acme.example");
        var (other, _) = await InviteAsync(seats: 2, "other@birch.example");
        var stranger = Guid.NewGuid();
        _ = await api.UseAsync(db =>
        {
            db.Users.Add(new User { Id = stranger, TenantId = other, Email = "stranger@birch.example", DisplayName = "Another Tenant's Technician", CreatedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });
        return (home, stranger);
    }

    /// <summary>A row of every tenant-owned type, for one tenant. Keyed by type so the test above can tell which are missing.</summary>
    private static readonly Dictionary<Type, Action<ScreenTrailContext, Guid, Guid, Guid>> TenantRows = new()
    {
        [typeof(User)] = (db, tenant, user, _) => db.Users.Add(new User { Id = user, TenantId = tenant, Email = $"{user:N}@acme.example", DisplayName = "A Technician", CreatedAt = DateTimeOffset.UtcNow }),
        [typeof(Device)] = (db, tenant, user, device) => db.Devices.Add(new Device { Id = device, TenantId = tenant, UserId = user, Name = "PC", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow }),
        [typeof(DeviceToken)] = (db, tenant, _, device) => db.DeviceTokens.Add(new DeviceToken { Id = Guid.NewGuid(), TenantId = tenant, DeviceId = device, TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), IssuedAt = DateTimeOffset.UtcNow }),
        [typeof(Owner)] = (db, tenant, _, _) => db.Owners.Add(new Owner { Id = Guid.NewGuid(), TenantId = tenant, GoogleSubject = $"g-{Guid.NewGuid():N}", Email = "owner@acme.example", DisplayName = "Owner", CreatedAt = DateTimeOffset.UtcNow }),
        [typeof(Invite)] = (db, tenant, _, device) => db.Invites.Add(new Invite { Id = Guid.NewGuid(), TenantId = tenant, Email = "t@acme.example", DisplayName = "T", CodeHash = Invites.Hash(Invites.NewCode()), CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow + Invites.Lifetime, AcceptedAt = DateTimeOffset.UtcNow, DeviceId = device }),
        [typeof(Integration)] = (db, tenant, _, _) => db.Integrations.Add(new Integration { Id = Guid.NewGuid(), TenantId = tenant, Provider = "hudu", SiteUrl = "https://x.example", ConnectedAt = DateTimeOffset.UtcNow }),
        [typeof(IntegrationChange)] = (db, tenant, user, device) => db.IntegrationChanges.Add(new IntegrationChange { Id = Guid.NewGuid(), TenantId = tenant, At = DateTimeOffset.UtcNow, Provider = "hudu", Action = "mapping_saved", UserId = user, DeviceId = device }),
        [typeof(CompanyMapping)] = (db, tenant, _, _) => db.CompanyMappings.Add(new CompanyMapping { Id = Guid.NewGuid(), TenantId = tenant, PsaCompany = "Acme", DocCompanyId = "7", DocCompanyName = "Acme", Confidence = "manual", CreatedAt = DateTimeOffset.UtcNow }),
        [typeof(Policy)] = (db, tenant, _, _) => db.Policies.Add(new Policy { Id = Guid.NewGuid(), TenantId = tenant, Version = "p1", CreatedAt = DateTimeOffset.UtcNow }),
        [typeof(SessionMetric)] = (db, tenant, _, device) => db.SessionMetrics.Add(new SessionMetric { Id = Guid.NewGuid(), TenantId = tenant, DeviceId = device, SessionId = "s-1", StartedAt = DateTimeOffset.UtcNow }),
        [typeof(PublishEvent)] = (db, tenant, user, device) => db.PublishEvents.Add(new PublishEvent { Id = Guid.NewGuid(), TenantId = tenant, UserId = user, DeviceId = device, At = DateTimeOffset.UtcNow, SessionId = "s-1", TicketId = "10042", NoteType = "internal", Destinations = "ticket_note,time_entry", Minutes = 15, Landed = 2 }),
        [typeof(DraftCost)] = (db, tenant, _, device) => db.DraftCosts.Add(new DraftCost { Id = Guid.NewGuid(), TenantId = tenant, DeviceId = device, SessionId = "s-1", Provider = "gemini", CostUsd = 0.01m, At = DateTimeOffset.UtcNow }),
    };

    /// <summary>The tenant itself (by its id) and every entity type with a TenantId property (by that), as the model has them.</summary>
    private static List<(Type Type, string Key)> TenantOwned(ScreenTrailContext db) =>
    [
        (typeof(Tenant), nameof(Tenant.Id)),
        .. db.Model.GetEntityTypes()
            .Where(t => t.FindProperty("TenantId") is not null)
            .Select(t => (t.ClrType, "TenantId")),
    ];

    private async Task<Guid> SeedEveryTenantTableAsync()
    {
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        var device = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenant, Name = "Every Table IT", Seats = 2, CreatedAt = DateTimeOffset.UtcNow });
            foreach (var add in TenantRows.Values)
            {
                add(db, tenant, user, device);
            }

            return await db.SaveChangesAsync();
        });
        return tenant;
    }

    private Task<int> CountAsync(Type type, string key, Guid tenant) => api.UseAsync(db =>
        (Task<int>)typeof(ActivationTests).GetMethod(nameof(CountOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(type)
            .Invoke(null, [db, key, tenant])!);

    private static Task<int> CountOf<T>(ScreenTrailContext db, string key, Guid tenant)
        where T : class =>
        db.Set<T>().CountAsync(row => EF.Property<Guid>(row, key) == tenant);

    private async Task<(Guid TenantId, IssuedInvite Invite)> InviteAsync(int seats, string email)
    {
        var tenantId = Guid.NewGuid();
        var invite = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenantId, Name = email.EndsWith("birch.example", StringComparison.Ordinal) ? "Birch Legal" : "Acme IT", Seats = seats, CreatedAt = DateTimeOffset.UtcNow });
            _ = await db.SaveChangesAsync();
            return await Invites.CreateAsync(db, tenantId, email, "A Technician", TimeProvider.System);
        });
        return (tenantId, invite);
    }

    private sealed class FrozenTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
