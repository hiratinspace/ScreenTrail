using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using ScreenTrail.Core.Store;

namespace ScreenTrail.Tests.Store;

/// <summary>
/// K-Q19: the store's database engine (SQLCipher on SQLite, through SQLitePCLRaw.bundle_e_sqlcipher) may
/// only move forward, and the store keeps to the part of SQLite it uses today. The floors are the versions
/// that ship now; raise them in the change that replaces or updates the engine, never lower them.
/// </summary>
public sealed partial class StoreEngineTests : IAsyncDisposable
{
    /// <summary>The engine shipped on 2026-11-28 (SQLitePCLRaw.bundle_e_sqlcipher 2.1.11).</summary>
    private static readonly Version SqliteFloor = new(3, 39, 2);

    private static readonly Version SqlCipherFloor = new(4, 5, 2);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"screentrail-engine-{Guid.NewGuid():N}.db");
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    [Fact]
    public async Task TheStoreRunsOnAnEngineAtOrAboveTheFloor()
    {
        var store = await SqliteSessionStore.OpenAsync(_path, new FixedKey(_key), ct: TestContext.Current.CancellationToken);
        await store.DisposeAsync();

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        StoreKey.Apply(connection, _key);

        var sqlite = await ScalarAsync(connection, "SELECT sqlite_version()");
        // No row at all means the engine is plain SQLite: the store would not be encrypted.
        var cipher = await ScalarAsync(connection, "PRAGMA cipher_version");

        Assert.True(sqlite is not null, "sqlite_version() returned nothing.");
        Assert.True(cipher is not null, "PRAGMA cipher_version returned no row: the engine is not SQLCipher.");
        Assert.True(VersionOf(sqlite) >= SqliteFloor, $"SQLite {sqlite} is below the floor {SqliteFloor}.");
        Assert.True(VersionOf(cipher) >= SqlCipherFloor, $"SQLCipher {cipher} is below the floor {SqlCipherFloor}.");
    }

    [Fact]
    public void NoMigrationCreatesAVirtualTable()
    {
        var folder = MigrationsFolder();
        var files = Directory.GetFiles(folder, "*.sql");
        var shipped = typeof(SqliteSessionStore).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("ScreenTrail.Core.Store.Migrations.", StringComparison.Ordinal))
            .ToList();

        // The folder read here is the set the store runs, so an empty or stale folder cannot pass.
        Assert.NotEmpty(files);
        Assert.Equal(shipped.Count, files.Length);

        var offenders = files
            .Where(file => VirtualTable().IsMatch(File.ReadAllText(file)))
            .Select(Path.GetFileName)
            .ToList();
        Assert.True(offenders.Count == 0, $"A migration creates a virtual table: {string.Join(", ", offenders)}");
    }

    /// <summary>The store's migrations, found from the test's own folder up to the repository root.</summary>
    private static string MigrationsFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "client", "ScreenTrail.Core", "Store", "Migrations");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        // Failed rather than skipped: a guard that cannot find what it guards guards nothing.
        throw new DirectoryNotFoundException("client/ScreenTrail.Core/Store/Migrations was not found above the test's folder.");
    }

    private static async Task<string?> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))?.ToString();
    }

    /// <summary>The leading dotted number of a version text such as "4.5.2 community".</summary>
    private static Version VersionOf(string? text)
    {
        var match = LeadingVersion().Match(text ?? "");
        Assert.True(match.Success, $"No version number in '{text}'.");
        return Version.Parse(match.Value);
    }

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?")]
    private static partial Regex LeadingVersion();

    [GeneratedRegex(@"VIRTUAL\s+TABLE", RegexOptions.IgnoreCase)]
    private static partial Regex VirtualTable();

    private sealed class FixedKey(byte[] key) : IStoreKeyProvider
    {
        public byte[] GetKey() => (byte[])key.Clone();
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            File.Delete(_path + suffix);
        }

        return ValueTask.CompletedTask;
    }
}
