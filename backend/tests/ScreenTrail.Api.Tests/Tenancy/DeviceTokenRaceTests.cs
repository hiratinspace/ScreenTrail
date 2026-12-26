using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// The locks the token exchange depends on (ST-181), pinned as statements. SQLite runs one writer at a
/// time, so the races themselves would pass here without any lock; on Postgres they would not
/// (<see cref="PostgresDeviceTokenRaceTests"/> runs them there). What this pins on every machine is that
/// the lock is taken at all, first, and inside the transaction that does the rest.
/// </summary>
public sealed class DeviceTokenRaceTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    internal static bool IsDeviceLock(string sql) =>
        sql.StartsWith("UPDATE", StringComparison.Ordinal) && sql.Contains("devices", StringComparison.Ordinal)
        && sql.Contains("\"Name\" = ", StringComparison.Ordinal) && !sql.Contains("RevokedAt", StringComparison.Ordinal) && !sql.Contains("LastSeenAt", StringComparison.Ordinal);

    [Theory]
    [InlineData("off")]
    [InlineData("report")]
    [InlineData("revoke")]
    public async Task TheDevicesRowIsLockedFirstInTheTransactionThatDoesEverythingElse(string mode)
    {
        var recorder = new StatementRecorder();
        using var host = new SignInHost(api, mode, interceptors: recorder);
        var device = await host.SeedAsync();
        var pc = new Pc(device.Token);
        Assert.True((await pc.SignInAsync(host)).Ok);
        host.Later();
        recorder.Commands.Clear();

        Assert.True((await pc.SignInAsync(host)).Ok);

        var commands = recorder.Commands.ToList();
        var inTransaction = commands.Where(c => c.Transaction is not null).ToList();
        Assert.NotEmpty(inTransaction);
        Assert.True(IsDeviceLock(inTransaction[0].Sql), $"the transaction's first statement was: {inTransaction[0].Sql}");
        Assert.All(inTransaction, c => Assert.Same(inTransaction[0].Transaction, c.Transaction));

        // Nothing is written, and nothing is read for a decision, outside it: what runs before it only
        // finds whose token this is.
        var locking = commands.FindIndex(c => IsDeviceLock(c.Sql));
        Assert.All(commands.Take(locking), c => Assert.StartsWith("SELECT", c.Sql, StringComparison.Ordinal));
        Assert.All(commands.Skip(locking), c => Assert.NotNull(c.Transaction));
    }

    [Fact]
    public async Task OffboardingLocksTheTenantThenItsDevicesAndOnlyThenDeletesTheirTokens()
    {
        // The order an exchange takes them in is device, then tokens. Offboarding holding the tokens and
        // then waiting for a device would be the other way round.
        using var seeding = new SignInHost(api);
        var device = await seeding.SeedAsync();
        var recorder = new StatementRecorder();
        using var host = new SignInHost(api, interceptors: recorder);
        using var scope = host.Services.CreateScope();

        var receipt = await Offboarding.DeleteTenantAsync(scope.ServiceProvider.GetRequiredService<ScreenTrailContext>(), device.TenantId, TestContext.Current.CancellationToken);

        Assert.True(receipt.Found);
        var commands = recorder.Commands.Select(c => c.Sql).ToList();
        var tenant = commands.FindIndex(sql => sql.StartsWith("UPDATE \"tenants\"", StringComparison.Ordinal));
        var devices = commands.FindIndex(IsDeviceLock);
        var firstDelete = commands.FindIndex(sql => sql.StartsWith("DELETE", StringComparison.Ordinal));
        var tokens = commands.FindIndex(sql => sql.StartsWith("DELETE", StringComparison.Ordinal) && sql.Contains("device_tokens", StringComparison.Ordinal));
        Assert.True(tenant >= 0 && devices > tenant && firstDelete > devices && tokens > devices, $"tenant {tenant}, devices {devices}, first delete {firstDelete}, tokens {tokens}");
        Assert.Equal(0, (await api.UseAsync(db => Offboarding.CountRowsAsync(db, device.TenantId))).Sum(c => c.Rows));
    }
}
