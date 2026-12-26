using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Tests.Tenancy;

namespace ScreenTrail.Api.Tests.Data;

/// <summary>
/// An empty Postgres database for one test, dropped at its end, on the server that
/// <see cref="PostgresApiFixture.Variable"/> names. Without one the test skips, and on CI it fails.
/// </summary>
internal sealed class PostgresDatabase : IAsyncDisposable
{
    private PostgresDatabase(string connection) => ConnectionString = connection;

    public string ConnectionString { get; }

    /// <summary>A database at the migration named, or with no table in it at all for null.</summary>
    public static async Task<PostgresDatabase> CreateAsync(string? migration)
    {
        var server = Environment.GetEnvironmentVariable(PostgresApiFixture.Variable);
        if (string.IsNullOrEmpty(server))
        {
            const string Missing = $"{PostgresApiFixture.Variable} is not set: no Postgres to run the migrations against.";
            if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Fail(Missing);
            }

            Assert.Skip(Missing);
        }

        // No pool: nothing is left open when the database is dropped.
        var name = $"screentrail_migration_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(server))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
            _ = await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var database = new PostgresDatabase(new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString);
        if (migration is not null)
        {
            await database.MigrateAsync(migration);
        }

        return database;
    }

    public ScreenTrailContext Open() => new(new DbContextOptionsBuilder<ScreenTrailContext>().UseNpgsql(ConnectionString).Options);

    /// <summary>Migrates up or down to the migration named.</summary>
    public async Task MigrateAsync(string migration)
    {
        await using var db = Open();
        await db.GetService<IMigrator>().MigrateAsync(migration, TestContext.Current.CancellationToken);
    }

    public async Task<NpgsqlConnection> ConnectAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    /// <summary>Runs the statements and says how many rows they changed.</summary>
    public async Task<int> RunAsync(string sql)
    {
        await using var connection = await ConnectAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The first query's rows, each as its columns' text with a bar between; null is written "null".</summary>
    public async Task<IReadOnlyList<string>> RowsAsync(string sql) => (await ResultsAsync(sql))[0];

    /// <summary>The same for every query in the text, in order.</summary>
    public async Task<IReadOnlyList<IReadOnlyList<string>>> ResultsAsync(string sql)
    {
        await using var connection = await ConnectAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var results = new List<IReadOnlyList<string>>();
        do
        {
            var rows = new List<string>();
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            }

            results.Add(rows);
        }
        while (await reader.NextResultAsync(TestContext.Current.CancellationToken));

        return results;
    }

    public async ValueTask DisposeAsync()
    {
        await using var db = Open();
        _ = await db.Database.EnsureDeletedAsync(CancellationToken.None);
    }
}
