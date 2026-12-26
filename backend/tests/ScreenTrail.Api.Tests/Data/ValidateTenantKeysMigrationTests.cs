using Npgsql;
using ScreenTrail.Api.Hosting;
using static ScreenTrail.Api.Tests.Data.TenantKeysMigrationTests;

namespace ScreenTrail.Api.Tests.Data;

/// <summary>
/// The ST-194 migration on a real Postgres: the eight keys the ST-180 migration made for new rows come to
/// cover the rows stored before them too, or it stops, says where the rows without a tenant are, and
/// changes nothing. Reads and writes go on while it runs.
/// </summary>
public sealed class ValidateTenantKeysMigrationTests
{
    private const string Oldest = "20261116154122_IntegrationChangesAndVaultBinding";

    private const string Before = "20261226011105_TenantKeysAndSettings";

    private const string After = "20261226052448_ValidateTenantKeys";

    private const string NotValidated = """
        SELECT conrelid::regclass::text, conname::text FROM pg_constraint WHERE contype = 'f' AND NOT convalidated ORDER BY 1, 2
        """;

    private const string NewestMigration = """SELECT max("MigrationId") FROM "__EFMigrationsHistory" """;

    /// <summary>One stored row that a key would refuse, for each key, and what the migration counts for it.</summary>
    public static TheoryData<string, string, string> BadRows()
    {
        var inserts = Inserts(RowsWithoutTheirTenant).ToArray();
        const string Unpaired = "devices without a technician of their tenant: 1";
        return new()
        {
            { "devices", inserts[0], $"devices: 1, {Unpaired}" },
            { "devices", inserts[1], Unpaired },
            { "integrations", inserts[2], "integrations: 1" },
            { "integration_changes", inserts[3], "integration_changes: 1" },
            { "invites", inserts[4], "invites: 1" },
            { "company_mappings", inserts[5], "company_mappings: 1" },
            { "session_metrics", inserts[6], "session_metrics: 1" },
            { "draft_costs", inserts[7], "draft_costs: 1" },

            // A technician who is not there at all, which a join to users would pass over.
            {
                "devices",
                "SET session_replication_role = replica; "
                    + inserts[1].Replace("bbbbbbbb-0000-0000-0000-000000000011", "eeeeeeee-0000-0000-0000-000000000011", StringComparison.Ordinal),
                Unpaired
            },
        };
    }

    [Fact]
    public async Task AnEmptyDatabaseEndsWithEveryKeyValidated()
    {
        await using var database = await PostgresDatabase.CreateAsync(null);

        var applied = await DatabaseMigrator.ApplyAsync(database.ConnectionString, TestContext.Current.CancellationToken);

        Assert.Equal(After, applied[^1]);
        Assert.Empty(await database.RowsAsync(NotValidated));
        Assert.Empty(await DatabaseMigrator.ApplyAsync(database.ConnectionString, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task StoredRowsAreCoveredAndNotOneIsChanged()
    {
        await using var database = await StoredAsync(string.Empty);
        Assert.Equal(KeysForNewRowsOnly, await database.RowsAsync(NotValidated));
        var stored = await StateAsync(database);
        var schema = await SchemaAsync(database);

        Assert.Equal([After], await DatabaseMigrator.ApplyAsync(database.ConnectionString, TestContext.Current.CancellationToken));

        Assert.Empty(await database.RowsAsync(NotValidated));
        Assert.Equal(KeysForNewRowsOnly, await database.RowsAsync($"""
            SELECT conrelid::regclass::text, conname::text FROM pg_constraint
            WHERE convalidated AND conname IN ({string.Join(", ", KeysForNewRowsOnly.Select(key => $"'{key.Split('|')[1]}'"))}) ORDER BY 1, 2
            """));
        Assert.Equal(stored, await StateAsync(database));

        // The words NOT VALID on eight keys are all that is different.
        Assert.Equal(schema.Select(line => line.Replace(" NOT VALID", string.Empty, StringComparison.Ordinal)), await SchemaAsync(database));
        Assert.Equal(KeysForNewRowsOnly.Length, schema.Count(line => line.EndsWith(" NOT VALID", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(BadRows))]
    public async Task ARowWithoutItsTenantStopsItAndTheNextRunGoesOnOnceTheRowIsGone(string table, string row, string counted)
    {
        await using var database = await StoredAsync(row);
        var stored = await StateAsync(database);
        var schema = await SchemaAsync(database);

        // Twice: a stop leaves nothing behind that would let the second run through.
        for (var run = 0; run < 2; run++)
        {
            var stopped = await Assert.ThrowsAsync<PostgresException>(() => DatabaseMigrator.ApplyAsync(database.ConnectionString, TestContext.Current.CancellationToken));

            Assert.Equal(Stopped(counted), stopped.MessageText);
            Assert.Equal(schema, await SchemaAsync(database));
            Assert.Equal(KeysForNewRowsOnly, await database.RowsAsync(NotValidated));
            Assert.Equal(stored, await StateAsync(database));
            Assert.Equal([Before], await database.RowsAsync(NewestMigration));
        }

        Assert.Equal(1, await database.RunAsync($"""DELETE FROM {table} WHERE "Id"::text LIKE 'eeeeeeee-%'"""));

        Assert.Equal([After], await DatabaseMigrator.ApplyAsync(database.ConnectionString, TestContext.Current.CancellationToken));
        Assert.Empty(await database.RowsAsync(NotValidated));
    }

    [Fact]
    public async Task ItCountsEveryTableAtOnceAndQuotesNoRow()
    {
        var another = Inserts(RowsWithoutTheirTenant).ElementAt(4)
            .Replace("eeeeeeee-0000-0000-0000-000000000031", "eeeeeeee-0000-0000-0000-000000000032", StringComparison.Ordinal)
            .Replace("repeat('e3'", "repeat('e4'", StringComparison.Ordinal);
        await using var database = await StoredAsync(RowsWithoutTheirTenant + another);

        var stopped = await Assert.ThrowsAsync<PostgresException>(() => database.MigrateAsync(After));

        Assert.Equal(
            Stopped("company_mappings: 1, devices: 1, devices without a technician of their tenant: 2, draft_costs: 1, integration_changes: 1, integrations: 1, invites: 2, session_metrics: 1"),
            stopped.MessageText);
        Assert.Null(stopped.Detail);

        // The counts are the ones the operator's check prints, on the same lines.
        var check = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "deploy", "checks", "pre-migration.sql"), TestContext.Current.CancellationToken);
        var lines = (await database.ResultsAsync(check))[0].Select(line => line.Split('|')).OrderBy(line => line[0], StringComparer.Ordinal);
        Assert.Equal(Stopped(string.Join(", ", lines.Select(line => $"{line[0]}: {line[1]}"))), stopped.MessageText);
    }

    [Fact]
    public async Task ReadsAndWritesGoOnWhileItRuns()
    {
        // Held at the last of its tables, it has every lock it takes on the others.
        await using var database = await StoredAsync(string.Empty);
        await using var other = await database.ConnectAsync();
        await using var transaction = await other.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var hold = new NpgsqlCommand("LOCK TABLE session_metrics IN SHARE UPDATE EXCLUSIVE MODE", other, transaction))
        {
            _ = await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var migration = database.MigrateAsync(After);
        await WaitForABlockedLockAsync(database);

        var locks = await database.RowsAsync("""
            SELECT DISTINCT l.relation::regclass::text, l.mode FROM pg_locks l JOIN pg_class c ON c.oid = l.relation
            WHERE l.database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
              AND l.pid IN (SELECT pid FROM pg_locks WHERE NOT granted)
              AND l.mode NOT IN ('AccessShareLock', 'RowShareLock') ORDER BY 1, 2
            """);
        Assert.Equal(
            [
                "\"__EFMigrationsHistory\"|AccessExclusiveLock",
                .. KeysForNewRowsOnly.Select(key => key.Split('|')[0]).Distinct().Select(t => $"{t}|ShareUpdateExclusiveLock"),
            ],
            locks);

        // An activation, a write to each of the other tables, a read, and an offboarding.
        _ = await database.RunAsync($"""
            SET lock_timeout = '1s';
            UPDATE tenants SET "Seats" = "Seats" WHERE "Id" = '{Acme}';
            INSERT INTO devices ("Id", "TenantId", "UserId", "Name", "TokenHash", "ActivatedAt")
                VALUES ('aaaaaaaa-0000-0000-0000-0000000000d9', '{Acme}', 'aaaaaaaa-0000-0000-0000-000000000011', 'MEANWHILE', repeat('a9', 32), now());
            INSERT INTO invites ("Id", "TenantId", "Email", "DisplayName", "CodeHash", "CreatedAt", "ExpiresAt")
                VALUES (gen_random_uuid(), '{Acme}', 'm@acme.example', 'M', repeat('c9', 32), now(), now());
            INSERT INTO session_metrics ("Id", "TenantId", "DeviceId", "SessionId", "StartedAt", "DurationMs", "Frames", "TranscriptSegments", "FramesPurgedUnredacted", "Published")
                VALUES (gen_random_uuid(), '{Acme}', 'aaaaaaaa-0000-0000-0000-0000000000d9', 's-9', now(), 1, 1, 1, 0, false);
            INSERT INTO draft_costs ("Id", "TenantId", "SessionId", "Provider", "CostUsd", "At") VALUES (gen_random_uuid(), '{Acme}', 's-9', 'gemini', 0.02, now());
            UPDATE integrations SET "LastCheckedAt" = now();
            DELETE FROM integration_changes WHERE "TenantId" = '{Acme}';
            DELETE FROM company_mappings WHERE "TenantId" = '{Acme}';
            DELETE FROM tenants WHERE "Id" = '{Birch}';
            """);
        Assert.Equal(["4"], await database.RowsAsync("SELECT count(*) FROM devices"));
        Assert.False(migration.IsCompleted);

        await transaction.CommitAsync(TestContext.Current.CancellationToken);
        await migration;

        Assert.Empty(await database.RowsAsync(NotValidated));
        Assert.All(await CountsAsync(database, Birch), table => Assert.Equal(0, table.Value));
    }

    [Fact]
    public async Task AnActivationUnderWayDoesNotHoldItUp()
    {
        await using var database = await StoredAsync(string.Empty);
        await using var activation = await database.ConnectAsync();
        await using var transaction = await activation.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var write = new NpgsqlCommand($"""
            UPDATE tenants SET "Seats" = "Seats" WHERE "Id" = '{Acme}';
            INSERT INTO devices ("Id", "TenantId", "UserId", "Name", "TokenHash", "ActivatedAt")
                VALUES ('aaaaaaaa-0000-0000-0000-0000000000d9', '{Acme}', 'aaaaaaaa-0000-0000-0000-000000000011', 'IN-FLIGHT', repeat('a9', 32), now())
            """, activation, transaction))
        {
            _ = await write.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await database.MigrateAsync(After);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(await database.RowsAsync(NotValidated));
        Assert.Equal(["1"], await database.RowsAsync("""SELECT count(*) FROM devices WHERE "Name" = 'IN-FLIGHT'"""));
    }

    [Fact]
    public async Task ItGivesUpBehindALockThatIsNotReleased()
    {
        // On the last table: the seven keys before it were validated in the same transaction, and go back.
        await using var database = await StoredAsync(string.Empty);
        await using var stuck = await database.ConnectAsync();
        await using (var transaction = await stuck.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            await using var hold = new NpgsqlCommand("LOCK TABLE session_metrics IN SHARE UPDATE EXCLUSIVE MODE", stuck, transaction);
            _ = await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

            var gaveUp = await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateAsync(After).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

            Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(gaveUp.GetBaseException()).SqlState);
            Assert.Equal(KeysForNewRowsOnly, await database.RowsAsync(NotValidated));
        }

        await database.MigrateAsync(After);
        Assert.Empty(await database.RowsAsync(NotValidated));
    }

    [Fact]
    public async Task DownKeepsTheKeysValidatedAndUpRunsAgain()
    {
        await using var database = await StoredAsync(string.Empty);
        var stored = await StateAsync(database);
        await database.MigrateAsync(After);
        var schema = await SchemaAsync(database);

        await database.MigrateAsync(Before);
        Assert.Equal([Before], await database.RowsAsync(NewestMigration));
        Assert.Equal(schema, await SchemaAsync(database));

        await database.MigrateAsync(After);
        Assert.Equal(schema, await SchemaAsync(database));
        Assert.Equal(stored, await StateAsync(database));

        // All the way back past the ST-180 migration, which drops the keys, and up again.
        await database.MigrateAsync(Oldest);
        await database.MigrateAsync(After);
        Assert.Equal(schema, await SchemaAsync(database));
    }

    private static string Stopped(string counted) =>
        $"ValidateTenantKeys stopped and changed nothing: rows without their tenant are stored ({counted}). "
        + "deploy/checks/pre-migration.sql lists them, and docs/dev/deploy.md section 7 says what to do.";

    /// <summary>The seed and the rows given, stored before the ST-180 migration, and that migration applied.</summary>
    private static async Task<PostgresDatabase> StoredAsync(string more)
    {
        var database = await PostgresDatabase.CreateAsync(Oldest);
        _ = await database.RunAsync(Rows + more);
        await database.MigrateAsync(Before);
        return database;
    }

    /// <summary>Every row of every table but the record of migrations.</summary>
    private static async Task<IReadOnlyList<string>> StateAsync(PostgresDatabase database) =>
        [.. (await ContentsAsync(database, await OldColumnsAsync(database))).Where(t => t.Key != "__EFMigrationsHistory").SelectMany(t => t.Value.Select(row => $"{t.Key}|{row}"))];
}
