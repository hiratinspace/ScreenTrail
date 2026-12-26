using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Vault;

namespace ScreenTrail.Api.Tests.Vault;

/// <summary>
/// What <c>--rotate-vault-keys</c> and <c>--upgrade-vault-rows</c> print and the exit code they end with.
/// docs/security/key-rotation.md tells the operator to read these lines (a second run prints 0, the count
/// of rows left must be 0), so the words and the exit code are pinned line for line.
/// </summary>
public sealed class VaultCommandsTests : IAsyncDisposable
{
    private const string Refused = ": Vault:AllowLegacyRows is off, so it was left as it is";
    private const string DoesNotOpen = " does not open under the key it names, so it was left as it is: ask the owner to connect that integration again";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly byte[] _old = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _new = RandomNumberGenerator.GetBytes(32);

    [Fact]
    public async Task ARotationThatMovesEveryRowSaysSoAndExitsZero()
    {
        var tenant = Guid.NewGuid();
        await using (var db = await OpenAsync())
        {
            await db.AddTenantsAsync(tenant);
            var before = new IntegrationVault(db, Options(current: _old), TimeProvider.System);
            await before.StoreAsync(tenant, "connectwise", "https://na", "cw-secret-0001", TestContext.Current.CancellationToken);
            await before.StoreAsync(tenant, "hudu", "https://h", "hudu-key-0002", TestContext.Current.CancellationToken);
        }

        var (exit, lines) = await RotateAsync(Options(current: _new, previous: _old));

        Assert.Equal(0, exit);
        Assert.Equal(
            [
                $"rotated 2 credential(s) to master key {Envelope.KeyIdOf(_new)}",
                "rows not under the current key: 0",
            ],
            lines);
    }

    [Fact]
    public async Task ARotationThatRefusesALegacyRowNamesItAndExitsOne()
    {
        var tenant = Guid.NewGuid();
        Guid legacyId;
        await using (var db = await OpenAsync())
        {
            await db.AddTenantsAsync(tenant);
            await VaultBindingTests.SeedLegacyAsync(db, tenant, "connectwise", "https://na.myconnectwise.net", "cw-secret-0001", _old);
            await new IntegrationVault(db, Options(current: _old), TimeProvider.System).StoreAsync(tenant, "hudu", "https://acme.huducloud.com", "hudu-key-0002", TestContext.Current.CancellationToken);
            legacyId = (await db.Integrations.AsNoTracking().SingleAsync(i => i.Provider == "connectwise", TestContext.Current.CancellationToken)).Id;
        }

        var (exit, lines) = await RotateAsync(Options(current: _new, previous: _old, allowLegacy: false));

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                $"rotated 1 credential(s) to master key {Envelope.KeyIdOf(_new)}",
                $"refused legacy row {legacyId}{Refused}",
                "rows not under the current key: 1",
            ],
            lines);
    }

    [Fact]
    public async Task ARotationThatCannotOpenARowNamesItAndExitsOne()
    {
        var tenant = Guid.NewGuid();
        Guid damagedId;
        await using (var db = await OpenAsync())
        {
            await db.AddTenantsAsync(tenant);
            var before = new IntegrationVault(db, Options(current: _old), TimeProvider.System);
            await before.StoreAsync(tenant, "connectwise", "https://na", "cw-secret-0001", TestContext.Current.CancellationToken);
            await before.StoreAsync(tenant, "hudu", "https://h", "hudu-key-0002", TestContext.Current.CancellationToken);
            damagedId = await DamageAsync(db, "connectwise");
        }

        var (exit, lines) = await RotateAsync(Options(current: _new, previous: _old));

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                $"rotated 1 credential(s) to master key {Envelope.KeyIdOf(_new)}",
                $"row {damagedId}{DoesNotOpen}",
                "rows not under the current key: 1",
            ],
            lines);
    }

    [Fact]
    public async Task AnUpgradeOfEveryLegacyRowSaysSoAndExitsZero()
    {
        var tenant = Guid.NewGuid();
        await using (var db = await OpenAsync())
        {
            await db.AddTenantsAsync(tenant);
            await VaultBindingTests.SeedLegacyAsync(db, tenant, "connectwise", "https://na.myconnectwise.net", "cw-secret-0001", _new);
            await VaultBindingTests.SeedLegacyAsync(db, tenant, "hudu", "https://acme.huducloud.com", "hudu-key-0002", _new);
        }

        var (exit, lines) = await UpgradeAsync(Options(current: _new));
        var (again, secondLines) = await UpgradeAsync(Options(current: _new));

        Assert.Equal(0, exit);
        Assert.Equal(
            [
                $"upgraded 2 credential(s) to the bound form under master key {Envelope.KeyIdOf(_new)}",
                "legacy rows left: 0",
            ],
            lines);
        Assert.Equal(0, again);
        Assert.Equal(
            [
                $"upgraded 0 credential(s) to the bound form under master key {Envelope.KeyIdOf(_new)}",
                "legacy rows left: 0",
            ],
            secondLines);
    }

    [Fact]
    public async Task AnUpgradeThatRefusesALegacyRowNamesItAndExitsOne()
    {
        var tenant = Guid.NewGuid();
        Guid legacyId;
        await using (var db = await OpenAsync())
        {
            await db.AddTenantsAsync(tenant);
            await VaultBindingTests.SeedLegacyAsync(db, tenant, "connectwise", "https://na.myconnectwise.net", "cw-secret-0001", _new);
            legacyId = (await db.Integrations.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).Id;
        }

        var (exit, lines) = await UpgradeAsync(Options(current: _new, allowLegacy: false));

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                $"upgraded 0 credential(s) to the bound form under master key {Envelope.KeyIdOf(_new)}",
                $"refused legacy row {legacyId}{Refused}",
                "legacy rows left: 1",
            ],
            lines);
    }

    [Fact]
    public async Task AnUpgradeThatCannotOpenALegacyRowNamesItAndExitsOne()
    {
        var tenant = Guid.NewGuid();
        Guid damagedId;
        await using (var db = await OpenAsync())
        {
            await db.AddTenantsAsync(tenant);
            await VaultBindingTests.SeedLegacyAsync(db, tenant, "connectwise", "https://na.myconnectwise.net", "cw-secret-0001", _new);
            damagedId = await DamageAsync(db, "connectwise");
        }

        var (exit, lines) = await UpgradeAsync(Options(current: _new));

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                $"upgraded 0 credential(s) to the bound form under master key {Envelope.KeyIdOf(_new)}",
                $"legacy row {damagedId}{DoesNotOpen}",
                "legacy rows left: 1",
            ],
            lines);
    }

    private async Task<(int Exit, string[] Lines)> RotateAsync(VaultOptions options)
    {
        await using var db = await OpenAsync();
        using var output = new StringWriter();
        var exit = await VaultCommands.RotateKeysAsync(db, options, TimeProvider.System, output);
        return (exit, Lines(output));
    }

    private async Task<(int Exit, string[] Lines)> UpgradeAsync(VaultOptions options)
    {
        await using var db = await OpenAsync();
        using var output = new StringWriter();
        var exit = await VaultCommands.UpgradeRowsAsync(db, options, TimeProvider.System, output);
        return (exit, Lines(output));
    }

    private static string[] Lines(StringWriter output) =>
        output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Changes one byte of a row's wrapped data key, so the row no longer opens under the key it names.</summary>
    private static async Task<Guid> DamageAsync(ScreenTrailContext db, string provider)
    {
        var row = await db.Integrations.SingleAsync(i => i.Provider == provider, TestContext.Current.CancellationToken);
        byte[] flipped = [.. row.DataKeyWrapped!];
        flipped[0] ^= 0x01;
        row.DataKeyWrapped = flipped;
        _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return row.Id;
    }

    private static VaultOptions Options(byte[] current, byte[]? previous = null, bool allowLegacy = true) => new()
    {
        MasterKey = Convert.ToBase64String(current),
        PreviousMasterKey = previous is null ? string.Empty : Convert.ToBase64String(previous),
        AllowLegacyRows = allowLegacy,
    };

    private async Task<ScreenTrailContext> OpenAsync()
    {
        if (_connection.State != System.Data.ConnectionState.Open)
        {
            await _connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        var db = new ScreenTrailContext(new DbContextOptionsBuilder<ScreenTrailContext>().UseSqlite(_connection).Options);
        _ = await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        return db;
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
}
