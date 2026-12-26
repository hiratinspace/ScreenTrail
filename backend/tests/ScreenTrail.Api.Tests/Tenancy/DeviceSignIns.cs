using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Logging;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>What one exchange was answered.</summary>
internal sealed record SignInAnswer(HttpStatusCode Status, string? RefreshToken, string? AccessToken, string Body, string? RetryAfter)
{
    public bool Ok => Status == HttpStatusCode.OK;

    public string? Error => Body.Length > 0 && Body[0] == '{' ? JsonDocument.Parse(Body).RootElement.GetProperty("error").GetString() : null;
}

/// <summary>Where a device's token stands, read from its row.</summary>
internal enum TokenState
{
    Current,
    Waiting,
    Replaced,
}

internal sealed record TokenRow(string Hash, DateTimeOffset IssuedAt, DateTimeOffset? FirstUsedAt, DateTimeOffset? RetiredAt)
{
    public TokenState State => RetiredAt is not null ? TokenState.Replaced : FirstUsedAt is null ? TokenState.Waiting : TokenState.Current;
}

internal sealed record SeededDevice(Guid TenantId, Guid UserId, Guid DeviceId, string Token);

/// <summary>
/// The service started with one setting of <c>Devices:TokenRotation</c> and <c>Devices:IdleSignOutDays</c>
/// over the fixture's database (ST-181), on a clock the test moves. A second one over the same fixture is
/// the same deployment restarted with another setting.
/// </summary>
internal sealed class SignInHost : IDisposable
{
    public static readonly Uri Exchange = new("/v1/devices/token", UriKind.Relative);

    public const string Version = "0.1.1800";

    private readonly ApiFixture _api;
    private readonly WebApplicationFactory<Program> _host;
    private readonly StringWriter _log = new();

    /// <param name="unlimited">Lifts the count of exchanges per device, for a test that sends many at one moment.</param>
    /// <param name="realTime">Leaves the machine's clock in place, for a test whose requests run at once and must be told apart by when they committed.</param>
    public SignInHost(ApiFixture api, string mode = "report", int idleDays = 60, HeldClock? clock = null, bool unlimited = false, bool realTime = false, string? minimumVersion = null, params IInterceptor[] interceptors)
    {
        _api = api;
        Clock = clock ?? new HeldClock();
        _host = api.WithWebHostBuilder(builder =>
        {
            _ = builder.UseSetting("Devices:TokenRotation", mode);
            _ = builder.UseSetting("Devices:IdleSignOutDays", idleDays.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _ = builder.UseSetting("Clients:MinimumVersion", minimumVersion ?? string.Empty);
            _ = builder.ConfigureServices(services =>
            {
                if (!realTime)
                {
                    Clock.Install(services);
                }

                _ = services.RemoveAll<ILoggerProvider>();
                _ = services.AddSingleton<ILoggerProvider>(new ScrubbingLoggerProvider(_log, LogLevel.Information));
                if (unlimited)
                {
                    _ = services.RemoveAll<CallerLimits>();
                    _ = services.AddSingleton(new CallerLimits(new NeverTheSameWindow()));
                }

                if (interceptors.Length > 0)
                {
                    _ = services.ConfigureDbContext<ScreenTrailContext>(options => options.AddInterceptors(interceptors));
                }
            });
        });
        Http = _host.CreateClient();
    }

    public HeldClock Clock { get; }

    public HttpClient Http { get; }

    /// <summary>Everything the service logged so far, as a deployment would write it.</summary>
    public string Log
    {
        get
        {
            // The provider writes under this lock, and a request's last lines can come after its answer.
            lock (_log)
            {
                return _log.ToString();
            }
        }
    }

    public IServiceProvider Services => _host.Services;

    /// <summary>The fifty minutes a client waits between exchanges.</summary>
    public void Later() => Clock.Advance(TimeSpan.FromMinutes(50));

    public void Later(TimeSpan by) => Clock.Advance(by);

    /// <param name="version">What the client states in its version header; null sends none.</param>
    public async Task<SignInAnswer> ExchangeAsync(string token, string? version = Version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Exchange) { Content = JsonContent.Create(new RefreshRequest(token)) };
        if (version is not null)
        {
            _ = request.Headers.TryAddWithoutValidation(ClientVersionFloor.Header, version);
        }

        using var response = await Http.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var answer = response.IsSuccessStatusCode ? JsonSerializer.Deserialize<AccessTokenResponse>(body, JsonSerializerOptions.Web) : null;
        return new SignInAnswer(response.StatusCode, answer?.RefreshToken, answer?.AccessToken, body, response.Headers.RetryAfter?.ToString());
    }

    /// <summary>
    /// A tenant with one technician and one activated device that holds <see cref="SeededDevice.Token"/>.
    /// With <paramref name="row"/> false the device has only its column, as one activated by a build from
    /// before the token table.
    /// </summary>
    public async Task<SeededDevice> SeedAsync(bool row = true, int seats = 5)
    {
        var seeded = new SeededDevice(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DeviceTokens.Create());
        var now = Clock.GetUtcNow();
        _ = await _api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = seeded.TenantId, Name = "Rotating IT", Seats = seats, CreatedAt = now });
            db.Users.Add(new User { Id = seeded.UserId, TenantId = seeded.TenantId, Email = $"{seeded.UserId:N}@rotating.example", DisplayName = "A Technician", CreatedAt = now });
            db.Devices.Add(new Device { Id = seeded.DeviceId, TenantId = seeded.TenantId, UserId = seeded.UserId, Name = "TECH-LAPTOP", TokenHash = DeviceTokens.Hash(seeded.Token), ActivatedAt = now, LastSeenAt = now });
            if (row)
            {
                db.DeviceTokens.Add(new DeviceToken { Id = Guid.NewGuid(), TenantId = seeded.TenantId, DeviceId = seeded.DeviceId, TokenHash = DeviceTokens.Hash(seeded.Token), IssuedAt = now, FirstUsedAt = now });
            }

            return await db.SaveChangesAsync();
        });
        return seeded;
    }

    public Task<List<TokenRow>> TokensAsync(Guid deviceId) => _api.UseAsync(async db =>
        (await db.DeviceTokens.AsNoTracking().Where(t => t.DeviceId == deviceId).ToListAsync())
            .OrderBy(t => t.IssuedAt)
            .Select(t => new TokenRow(t.TokenHash, t.IssuedAt, t.FirstUsedAt, t.RetiredAt))
            .ToList());

    public async Task<TokenState?> StateAsync(Guid deviceId, string token)
    {
        var hash = DeviceTokens.Hash(token);
        return (await TokensAsync(deviceId)).SingleOrDefault(t => t.Hash == hash)?.State;
    }

    public Task<Device> DeviceAsync(Guid deviceId) => _api.UseAsync(db => db.Devices.AsNoTracking().SingleAsync(d => d.Id == deviceId));

    /// <summary>
    /// What a build from before the token table answers this token: it signs in the device whose column
    /// holds the token's hash, unless it is revoked.
    /// </summary>
    public Task<bool> ThePreviousBuildWouldSignInAsync(string token)
    {
        var hash = DeviceTokens.Hash(token);
        return _api.UseAsync(db => db.Devices.AnyAsync(d => d.TokenHash == hash && d.RevokedAt == null));
    }

    public void Dispose()
    {
        Http.Dispose();
        _host.Dispose();
        _log.Dispose();
    }

    /// <summary>A clock for the count of exchanges alone: each reading is a quarter of an hour after the last, so no two fall in one window.</summary>
    private sealed class NeverTheSameWindow : TimeProvider
    {
        private long _readings;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMinutes(15 * Interlocked.Increment(ref _readings));
    }
}

/// <summary>
/// A PC, as the Windows client keeps its refresh token: it presents the one it has stored, and stores the
/// one in the answer only if the stored one is still the one it presented.
/// </summary>
internal sealed class Pc(string token)
{
    public string Stored { get; private set; } = token;

    /// <param name="lost">The answer never arrives.</param>
    /// <param name="cannotSave">The token file cannot be written, so the PC goes on with the one it has.</param>
    public async Task<SignInAnswer> SignInAsync(SignInHost host, bool lost = false, bool cannotSave = false)
    {
        var presented = Stored;
        var answer = await host.ExchangeAsync(presented);
        if (!lost)
        {
            Receive(presented, answer, cannotSave);
        }

        return answer;
    }

    /// <summary>An answer arriving, for a test that sends the request and delivers the answer at different moments.</summary>
    public void Receive(string presented, SignInAnswer answer, bool cannotSave = false)
    {
        if (answer.Ok && answer.RefreshToken is { Length: > 0 } next && !cannotSave && Stored == presented)
        {
            Stored = next;
        }
    }
}

/// <summary>
/// Runs a rival right after the first statement that matches has executed, inside whatever transaction it
/// ran in, and waits for the rival up to <paramref name="waitFor"/>: the interleaving a race needs, made to
/// happen every time. <see cref="RivalFinished"/> says whether the rival was done within that wait, which
/// is false when it was held by a lock this side had taken.
/// </summary>
internal sealed class AfterStatement(Func<string, bool> matches, Func<Task> rival, TimeSpan waitFor) : DbCommandInterceptor
{
    private int _fired;

    public bool Fired => Volatile.Read(ref _fired) == 1;

    public bool? RivalFinished { get; private set; }

    public Task? Rival { get; private set; }

    public override async ValueTask<int> NonQueryExecutedAsync(System.Data.Common.DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await RunRivalAsync(command.CommandText).ConfigureAwait(false);
        return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(System.Data.Common.DbCommand command, CommandExecutedEventData eventData, System.Data.Common.DbDataReader result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await RunRivalAsync(command.CommandText).ConfigureAwait(false);
        return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken).ConfigureAwait(false);
    }

    private async Task RunRivalAsync(string sql)
    {
        if (!matches(sql) || Interlocked.Exchange(ref _fired, 1) == 1)
        {
            return;
        }

        Rival = rival();
        var first = await Task.WhenAny(Rival, Task.Delay(waitFor)).ConfigureAwait(false);
        RivalFinished = first == Rival;
    }
}

/// <summary>Every command a context sends, with the transaction it ran in, in order.</summary>
internal sealed class StatementRecorder : DbCommandInterceptor
{
    public System.Collections.Concurrent.ConcurrentQueue<(string Sql, System.Data.Common.DbTransaction? Transaction)> Commands { get; } = new();

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Commands.Enqueue((command.CommandText.TrimStart(), command.Transaction));
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Commands.Enqueue((command.CommandText.TrimStart(), command.Transaction));
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Commands.Enqueue((command.CommandText.TrimStart(), command.Transaction));
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }
}
