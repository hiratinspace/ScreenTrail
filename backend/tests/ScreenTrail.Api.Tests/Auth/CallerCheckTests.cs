using System.Data.Common;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Tests.Auth;

/// <summary>
/// ST-156. <see cref="CallerCheck"/> on its own, against a real database: who it lets in, everyone it
/// refuses, what it hands the handler, and how many times it asks the database to decide.
/// </summary>
public sealed class CallerCheckTests : IAsyncDisposable
{
    // Foreign keys off so a device whose tenant row is gone can be planted: the check must refuse it
    // without leaning on the database to have made that impossible.
    private readonly SqliteConnection _connection = new("DataSource=:memory:;Foreign Keys=False");
    private readonly Counter _commands = new();

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _device = Guid.NewGuid();

    [Fact]
    public async Task AnActiveDeviceIsLetInWithItsTechnicianAndItsTenant()
    {
        await using var db = await SeededAsync();

        var caller = await CallerCheck.ReadAsync(Token(_tenant, _user, _device), db, TestContext.Current.CancellationToken);

        Assert.NotNull(caller);
        Assert.Equal(_tenant, caller.TenantId);
        Assert.Equal(_user, caller.UserId);
        Assert.Equal(_device, caller.DeviceId);
        Assert.Equal(_device, caller.Device.Id);
        Assert.Equal("Bench laptop", caller.Device.Name);
        Assert.Equal(_user, caller.User.Id);
        Assert.Equal("tech@acme.example", caller.User.Email);
        Assert.Same(caller.User, caller.Device.User);
        Assert.Equal(_tenant, caller.Tenant.Id);
        Assert.Equal("Acme IT", caller.Tenant.Name);
        Assert.Equal(7, caller.Tenant.Seats);
    }

    [Fact]
    public async Task ProvingTheCallerAsksTheDatabaseTwice()
    {
        await using var db = await SeededAsync();
        _commands.Reset();

        var caller = await CallerCheck.ReadAsync(Token(_tenant, _user, _device), db, TestContext.Current.CancellationToken);

        Assert.NotNull(caller);
        Assert.Equal(2, _commands.Count);
    }

    [Fact]
    public async Task ADeviceNobodyActivatedIsRefused()
    {
        await using var db = await SeededAsync();

        Assert.Null(await CallerCheck.ReadAsync(Token(_tenant, _user, Guid.NewGuid()), db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ARevokedDeviceIsRefused()
    {
        await using var db = await SeededAsync(device: d => d.RevokedAt = DateTimeOffset.UtcNow);

        Assert.Null(await CallerCheck.ReadAsync(Token(_tenant, _user, _device), db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ADisabledTechnicianIsRefused()
    {
        await using var db = await SeededAsync(user: u => u.DisabledAt = DateTimeOffset.UtcNow);

        Assert.Null(await CallerCheck.ReadAsync(Token(_tenant, _user, _device), db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ADisabledTenantIsRefused()
    {
        await using var db = await SeededAsync(tenant: t => t.DisabledAt = DateTimeOffset.UtcNow);

        Assert.Null(await CallerCheck.ReadAsync(Token(_tenant, _user, _device), db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ADeviceWhoseTenantRowIsGoneIsRefused()
    {
        await using var db = await SeededAsync();
        _ = await db.Tenants.Where(t => t.Id == _tenant).ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        Assert.Null(await CallerCheck.ReadAsync(Token(_tenant, _user, _device), db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ADevicePairedWithAnotherTenantsTechnicianIsACallerOfNeither()
    {
        // The device row says this tenant; its technician belongs to another one.
        var other = Guid.NewGuid();
        await using var db = await SeededAsync(user: u => u.TenantId = other, also: db =>
            db.Tenants.Add(new Tenant { Id = other, Name = "Other MSP", Seats = 3, CreatedAt = DateTimeOffset.UtcNow }));

        Assert.Null(await CallerCheck.ReadAsync(Token(_tenant, _user, _device), db, TestContext.Current.CancellationToken));
        Assert.Null(await CallerCheck.ReadAsync(Token(other, _user, _device), db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ATokenNamingAnotherTenantIsRefused()
    {
        var other = Guid.NewGuid();
        await using var db = await SeededAsync(also: db =>
            db.Tenants.Add(new Tenant { Id = other, Name = "Other MSP", Seats = 3, CreatedAt = DateTimeOffset.UtcNow }));

        Assert.Null(await CallerCheck.ReadAsync(Token(other, _user, _device), db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ATokenNamingAnotherTechnicianIsRefused()
    {
        var colleague = Guid.NewGuid();
        await using var db = await SeededAsync(also: db =>
            db.Users.Add(new User { Id = colleague, TenantId = _tenant, Email = "colleague@acme.example", DisplayName = "Colleague", CreatedAt = DateTimeOffset.UtcNow }));

        Assert.Null(await CallerCheck.ReadAsync(Token(_tenant, colleague, _device), db, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(ScreenTrailClaims.TenantId)]
    [InlineData(ScreenTrailClaims.UserId)]
    [InlineData(ScreenTrailClaims.DeviceId)]
    public async Task ATokenWithoutOneOfItsThreeIdsIsRefusedWithoutAskingTheDatabase(string missing)
    {
        await using var db = await SeededAsync();
        _commands.Reset();
        var claims = Token(_tenant, _user, _device).Claims.Where(c => c.Type != missing);

        Assert.Null(await CallerCheck.ReadAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), db, TestContext.Current.CancellationToken));
        Assert.Equal(0, _commands.Count);
    }

    [Fact]
    public async Task ATokenWhoseIdIsNotAnIdIsRefused()
    {
        await using var db = await SeededAsync();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ScreenTrailClaims.TenantId, _tenant.ToString()),
                new Claim(ScreenTrailClaims.UserId, _user.ToString()),
                new Claim(ScreenTrailClaims.DeviceId, "not-a-guid"),
            ],
            "test"));

        Assert.Null(await CallerCheck.ReadAsync(principal, db, TestContext.Current.CancellationToken));
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    private static ClaimsPrincipal Token(Guid tenant, Guid user, Guid device) =>
        new(new ClaimsIdentity(
            [
                new Claim(ScreenTrailClaims.TenantId, tenant.ToString()),
                new Claim(ScreenTrailClaims.UserId, user.ToString()),
                new Claim(ScreenTrailClaims.DeviceId, device.ToString()),
            ],
            "test"));

    /// <summary>One tenant, one technician, one activated device, each adjusted by the test before it is saved.</summary>
    private async Task<ScreenTrailContext> SeededAsync(
        Action<Tenant>? tenant = null,
        Action<User>? user = null,
        Action<Device>? device = null,
        Action<ScreenTrailContext>? also = null)
    {
        if (_connection.State != System.Data.ConnectionState.Open)
        {
            await _connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        var db = new ScreenTrailContext(new DbContextOptionsBuilder<ScreenTrailContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_commands)
            .Options);
        _ = await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var now = DateTimeOffset.UtcNow;
        var t = new Tenant { Id = _tenant, Name = "Acme IT", Seats = 7, CreatedAt = now };
        var u = new User { Id = _user, TenantId = _tenant, Email = "tech@acme.example", DisplayName = "Tech", CreatedAt = now };
        var d = new Device { Id = _device, TenantId = _tenant, UserId = _user, Name = "Bench laptop", TokenHash = "hash", ActivatedAt = now };
        tenant?.Invoke(t);
        user?.Invoke(u);
        device?.Invoke(d);
        db.Tenants.Add(t);
        db.Users.Add(u);
        db.Devices.Add(d);
        also?.Invoke(db);
        _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        // What the request's own context would be: nothing tracked from the seeding.
        db.ChangeTracker.Clear();
        return db;
    }

    /// <summary>How many commands the context has sent since the last reset.</summary>
    private sealed class Counter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Volatile.Write(ref _count, 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref _count);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref _count);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
