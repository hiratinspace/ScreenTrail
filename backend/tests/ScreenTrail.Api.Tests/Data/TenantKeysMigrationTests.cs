using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Hosting;

namespace ScreenTrail.Api.Tests.Data;

/// <summary>
/// The ST-180 migration on a real Postgres, over a database that already holds rows. The rest of the suite
/// builds its schema from the model and never runs a migration, so what this one does to stored rows, what
/// it does when it fails, and that the previous build still works on the schema it leaves are checked here.
/// </summary>
public sealed class TenantKeysMigrationTests
{
    private const string Before = "20261116154122_IntegrationChangesAndVaultBinding";

    private const string After = "20261226011105_TenantKeysAndSettings";

    /// <summary>The one after it, which a full run applies too (<see cref="ValidateTenantKeysMigrationTests"/>).</summary>
    private const string Next = "20261226052448_ValidateTenantKeys";

    internal const string Acme = "aaaaaaaa-0000-0000-0000-000000000001";

    internal const string Birch = "bbbbbbbb-0000-0000-0000-000000000001";

    /// <summary>A tenant id no row in tenants has.</summary>
    private const string Nobody = "eeeeeeee-0000-0000-0000-000000000001";

    /// <summary>The tables a tenant's rows were in before this migration, in the order that build's offboarding deleted them.</summary>
    private static readonly string[] OldTenantTables =
        ["draft_costs", "session_metrics", "policies", "company_mappings", "integration_changes", "integrations", "invites", "devices", "users", "owners"];

    /// <summary>The keys on tables that already held rows.</summary>
    internal static readonly string[] KeysForNewRowsOnly =
    [
        "company_mappings|FK_company_mappings_tenants_TenantId",
        "devices|FK_devices_tenants_TenantId",
        "devices|FK_devices_users_TenantId_UserId",
        "draft_costs|FK_draft_costs_tenants_TenantId",
        "integration_changes|FK_integration_changes_tenants_TenantId",
        "integrations|FK_integrations_tenants_TenantId",
        "invites|FK_invites_tenants_TenantId",
        "session_metrics|FK_session_metrics_tenants_TenantId",
    ];

    /// <summary>Two tenants with a row of every kind, in the columns the schema had before this migration.</summary>
    internal const string Rows = $"""
        INSERT INTO tenants ("Id", "Name", "CreatedAt", "Seats", "DisabledAt") VALUES
            ('{Acme}', 'Acme IT', '2026-10-01Z', 5, NULL),
            ('{Birch}', 'Birch IT', '2026-10-02Z', 3, '2026-12-01Z');
        INSERT INTO users ("Id", "TenantId", "Email", "DisplayName", "CreatedAt", "DisabledAt") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000011', '{Acme}', 'ann@acme.example', 'Ann', '2026-10-01Z', NULL),
            ('aaaaaaaa-0000-0000-0000-000000000012', '{Acme}', 'abe@acme.example', 'Abe', '2026-10-01Z', '2026-11-01Z'),
            ('bbbbbbbb-0000-0000-0000-000000000011', '{Birch}', 'bea@birch.example', 'Bea', '2026-10-02Z', NULL);
        INSERT INTO owners ("Id", "TenantId", "GoogleSubject", "Email", "DisplayName", "CreatedAt", "LastSignInAt", "SessionVersion", "DisabledAt") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000021', '{Acme}', 'g-1', 'owner@acme.example', 'Owner', '2026-10-01Z', '2026-12-01Z', 4, NULL);
        INSERT INTO devices ("Id", "TenantId", "UserId", "Name", "TokenHash", "ActivatedAt", "LastSeenAt", "RevokedAt") VALUES
            ('aaaaaaaa-0000-0000-0000-0000000000d1', '{Acme}', 'aaaaaaaa-0000-0000-0000-000000000011', 'ACTIVE', repeat('a1', 32), '2026-10-03 08:00Z', '2026-12-20 09:30Z', NULL),
            ('aaaaaaaa-0000-0000-0000-0000000000d2', '{Acme}', 'aaaaaaaa-0000-0000-0000-000000000011', 'NEVER-SEEN', repeat('a2', 32), '2026-10-04 08:00Z', NULL, NULL),
            ('aaaaaaaa-0000-0000-0000-0000000000d3', '{Acme}', 'aaaaaaaa-0000-0000-0000-000000000012', 'REVOKED', repeat('a3', 32), '2026-10-05 08:00Z', '2026-10-30Z', '2026-11-01Z'),
            ('bbbbbbbb-0000-0000-0000-0000000000d1', '{Birch}', 'bbbbbbbb-0000-0000-0000-000000000011', 'BIRCH', repeat('b1', 32), '2026-10-06 08:00Z', '2026-11-30Z', NULL);
        INSERT INTO invites ("Id", "TenantId", "Email", "DisplayName", "CodeHash", "CreatedAt", "ExpiresAt", "AcceptedAt", "DeviceId") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000031', '{Acme}', 'ann@acme.example', 'Ann', repeat('c1', 32), '2026-10-03Z', '2026-10-06Z', '2026-10-03 08:00Z', 'aaaaaaaa-0000-0000-0000-0000000000d1'),
            ('bbbbbbbb-0000-0000-0000-000000000031', '{Birch}', 'new@birch.example', 'New', repeat('c2', 32), '2026-12-20Z', '2026-12-23Z', NULL, NULL);
        INSERT INTO integrations ("Id", "TenantId", "Provider", "SiteUrl", "SecretHint", "SecretCiphertext", "SecretNonce", "DataKeyWrapped", "DataKeyNonce", "KeyId", "BindingVersion", "RotatedAt", "ConnectedAt", "LastCheckedAt", "LastError") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000041', '{Acme}', 'connectwise', 'https://na.example', 'ab12', '\x0102ff', '\x0304', '\x0506', '\x0708', 'k1', 0, NULL, '2026-10-07Z', '2026-12-01Z', NULL),
            ('aaaaaaaa-0000-0000-0000-000000000042', '{Acme}', 'hudu', 'https://hudu.example', NULL, '\x1112', '\x1314', '\x1516', '\x1718', 'k2', 1, '2026-11-20Z', '2026-10-08Z', NULL, 'refused'),
            ('bbbbbbbb-0000-0000-0000-000000000041', '{Birch}', 'hudu', 'https://birch.example', 'cd34', '\x2122', '\x2324', '\x2526', '\x2728', 'k1', 0, NULL, '2026-10-09Z', NULL, NULL);
        INSERT INTO integration_changes ("Id", "TenantId", "At", "Provider", "Action", "OwnerId", "UserId", "DeviceId", "PsaCompany", "DocCompanyId", "DocCompanyName", "Removed") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000051', '{Acme}', '2026-11-20Z', 'hudu', 'connected', 'aaaaaaaa-0000-0000-0000-000000000021', NULL, NULL, NULL, NULL, NULL, NULL),
            ('bbbbbbbb-0000-0000-0000-000000000051', '{Birch}', '2026-11-21Z', 'hudu', 'mapped', NULL, 'bbbbbbbb-0000-0000-0000-000000000011', 'bbbbbbbb-0000-0000-0000-0000000000d1', 'Dental', '7', 'Dental Group', NULL);
        INSERT INTO company_mappings ("Id", "TenantId", "PsaCompany", "DocCompanyId", "DocCompanyName", "Confidence", "CreatedAt") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000061', '{Acme}', 'Legal', '9', 'Legal LLP', 'exact', '2026-11-20Z'),
            ('bbbbbbbb-0000-0000-0000-000000000061', '{Birch}', 'Dental', '7', 'Dental Group', 'manual', '2026-11-21Z');
        INSERT INTO policies ("Id", "TenantId", "Version", "RetentionDays", "LocalOnly", "LocalOnlyLocked", "CaptureAllWindows", "UpdateChannel", "UpdateChannelLocked", "UpdateCheckHours", "UpdateChecksUnderLocalOnly", "CreatedAt") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000071', '{Acme}', 'p1', 7, false, false, false, 'stable', false, 24, false, '2026-10-01Z'),
            ('aaaaaaaa-0000-0000-0000-000000000072', '{Acme}', 'p2', 3, true, true, false, 'pilot', true, 6, true, '2026-11-01Z'),
            ('bbbbbbbb-0000-0000-0000-000000000071', '{Birch}', 'p1', 14, false, false, true, 'stable', false, 0, false, '2026-10-02Z');
        INSERT INTO session_metrics ("Id", "TenantId", "DeviceId", "SessionId", "StartedAt", "DurationMs", "Frames", "TranscriptSegments", "FramesPurgedUnredacted", "EditRatio", "Published") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000081', '{Acme}', 'aaaaaaaa-0000-0000-0000-0000000000d1', 's-1', '2026-12-01Z', 60000, 4, 2, 0, 0.125, true),
            ('bbbbbbbb-0000-0000-0000-000000000081', '{Birch}', 'bbbbbbbb-0000-0000-0000-0000000000d1', 's-1', '2026-11-30Z', 90000, 6, 3, 0, NULL, false);
        INSERT INTO draft_costs ("Id", "TenantId", "SessionId", "Provider", "CostUsd", "At") VALUES
            ('aaaaaaaa-0000-0000-0000-000000000091', '{Acme}', 's-1', 'gemini', 0.012345, '2026-12-01Z'),
            ('bbbbbbbb-0000-0000-0000-000000000091', '{Birch}', 's-1', 'claude', 0.100000, '2026-11-30Z');
        INSERT INTO vault_state ("Id", "LegacyRowsClearedAt") VALUES (1, '2026-11-20Z');
        INSERT INTO admin_sign_in_nonces ("Id", "ExpiresAt", "UsedAt") VALUES (repeat('d1', 32), '2026-12-02Z', '2026-12-01Z');
        """;

    /// <summary>One row in each table for a tenant that is not there, and a device paired with another tenant's technician.</summary>
    internal const string RowsWithoutTheirTenant = $"""
        INSERT INTO devices ("Id", "TenantId", "UserId", "Name", "TokenHash", "ActivatedAt", "LastSeenAt", "RevokedAt") VALUES
            ('eeeeeeee-0000-0000-0000-0000000000d1', '{Nobody}', 'aaaaaaaa-0000-0000-0000-000000000011', 'NO-TENANT', repeat('e1', 32), '2026-10-03Z', NULL, NULL),
            ('eeeeeeee-0000-0000-0000-0000000000d2', '{Acme}', 'bbbbbbbb-0000-0000-0000-000000000011', 'MISPAIRED', repeat('e2', 32), '2026-10-03Z', NULL, NULL);
        INSERT INTO integrations ("Id", "TenantId", "Provider", "SecretHint", "BindingVersion") VALUES ('eeeeeeee-0000-0000-0000-000000000041', '{Nobody}', 'hudu', 'ef56', 1);
        INSERT INTO integration_changes ("Id", "TenantId", "At", "Provider", "Action") VALUES ('eeeeeeee-0000-0000-0000-000000000051', '{Nobody}', '2026-11-20Z', 'hudu', 'connected');
        INSERT INTO invites ("Id", "TenantId", "Email", "DisplayName", "CodeHash", "CreatedAt", "ExpiresAt") VALUES ('eeeeeeee-0000-0000-0000-000000000031', '{Nobody}', 'x@nobody.example', 'X', repeat('e3', 32), '2026-10-03Z', '2026-10-06Z');
        INSERT INTO company_mappings ("Id", "TenantId", "PsaCompany", "DocCompanyId", "DocCompanyName", "Confidence", "CreatedAt") VALUES ('eeeeeeee-0000-0000-0000-000000000061', '{Nobody}', 'Legal', '9', 'Legal LLP', 'exact', '2026-11-20Z');
        INSERT INTO session_metrics ("Id", "TenantId", "DeviceId", "SessionId", "StartedAt", "DurationMs", "Frames", "TranscriptSegments", "FramesPurgedUnredacted", "Published") VALUES ('eeeeeeee-0000-0000-0000-000000000081', '{Nobody}', 'eeeeeeee-0000-0000-0000-0000000000d1', 's-1', '2026-12-01Z', 1, 1, 1, 0, false);
        INSERT INTO draft_costs ("Id", "TenantId", "SessionId", "Provider", "CostUsd", "At") VALUES ('eeeeeeee-0000-0000-0000-000000000091', '{Nobody}', 's-1', 'gemini', 0.01, '2026-12-01Z');
        """;

    [Fact]
    public async Task EveryStoredValueIsKeptAndTheOneUnusedColumnIsEmptied()
    {
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);
        var columns = await OldColumnsAsync(database);
        var stored = await ContentsAsync(database, columns);
        Assert.All(stored, table => Assert.True(table.Value.Count > 0 || table.Key == "__EFMigrationsHistory", $"No row was seeded in {table.Key}."));

        await database.MigrateAsync(After);

        var kept = await ContentsAsync(database, columns);
        foreach (var (table, rows) in stored)
        {
            Assert.Equal(table == "__EFMigrationsHistory" ? rows.Count + 1 : rows.Count, kept[table].Count);
            Assert.Empty(rows.Except(kept[table]));
        }

        Assert.Equal(["0"], await database.RowsAsync("""SELECT count(*) FROM integrations WHERE "SecretHint" IS NOT NULL"""));
        Assert.Equal([$"{Acme}|1", $"{Birch}|0"], await database.RowsAsync("SELECT tenant_id, published_sessions FROM weekly_tenant_metrics ORDER BY 1"));
    }

    [Fact]
    public async Task EachActiveDeviceGetsItsTokenAsItsCurrentOne()
    {
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);

        await database.MigrateAsync(After);

        // Not the revoked one. A device never seen since it was activated counts as seen then.
        Assert.Equal(
            [
                $"aaaaaaaa-0000-0000-0000-0000000000d1|{Acme}|{Repeated("a1")}|2026-10-03 08:00|2026-12-20 09:30|null",
                $"aaaaaaaa-0000-0000-0000-0000000000d2|{Acme}|{Repeated("a2")}|2026-10-04 08:00|2026-10-04 08:00|null",
                $"bbbbbbbb-0000-0000-0000-0000000000d1|{Birch}|{Repeated("b1")}|2026-10-06 08:00|2026-11-30 00:00|null",
            ],
            await database.RowsAsync($"""
                SELECT "DeviceId", "TenantId", "TokenHash", {Minute("IssuedAt")}, {Minute("FirstUsedAt")}, {Minute("RetiredAt")}
                FROM device_tokens ORDER BY 1
                """));
        Assert.Equal(["3"], await database.RowsAsync("""SELECT count(DISTINCT "Id") FROM device_tokens"""));
    }

    [Fact]
    public async Task TheKeysCoverNewRowsAndThePolicyColumnsHoldTheDefaults()
    {
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);

        await database.MigrateAsync(After);

        Assert.Equal(KeysForNewRowsOnly, await database.RowsAsync("""
            SELECT conrelid::regclass::text, conname::text FROM pg_constraint WHERE contype = 'f' AND NOT convalidated ORDER BY 1, 2
            """));
        Assert.Equal(
            [NewPolicyDefaults, NewPolicyDefaults, NewPolicyDefaults],
            await database.RowsAsync($"SELECT {NewPolicyColumns} FROM policies"));

        // The database's defaults and the model's are one set, so it does not matter who writes the row.
        var policy = new Policy { Version = "p" };
        Assert.Equal(
            NewPolicyDefaults,
            string.Join('|', policy.RedactSsnRequired, policy.RedactCardsRequired, policy.RedactApiKeysRequired, policy.RedactPasswordsRequired, policy.RedactEmailsRequired, policy.ReviewBeforeDrafting, policy.SendHoldSeconds, policy.TimeIncrementMinutes, policy.TimeMinimumMinutes));
    }

    [Fact]
    public async Task ThePreviousBuildsStatementsRunOnTheNewSchema()
    {
        // `migrate` runs before the API restarts (docs/dev/deploy.md, section 7), so the build before this
        // one works on this schema for a while. Its statements name only the columns it knew.
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);
        await database.MigrateAsync(After);

        _ = await database.RunAsync($"""
            INSERT INTO policies ("Id", "TenantId", "Version", "RetentionDays", "LocalOnly", "LocalOnlyLocked", "CaptureAllWindows", "UpdateChannel", "UpdateChannelLocked", "UpdateCheckHours", "UpdateChecksUnderLocalOnly", "CreatedAt")
                VALUES (gen_random_uuid(), '{Acme}', 'p3', 5, false, false, false, 'stable', false, 24, false, now());
            INSERT INTO draft_costs ("Id", "TenantId", "SessionId", "Provider", "CostUsd", "At") VALUES (gen_random_uuid(), '{Acme}', 's-2', 'gemini', 0.02, now());
            INSERT INTO devices ("Id", "TenantId", "UserId", "Name", "TokenHash", "ActivatedAt", "LastSeenAt", "RevokedAt")
                VALUES ('aaaaaaaa-0000-0000-0000-0000000000d9', '{Acme}', 'aaaaaaaa-0000-0000-0000-000000000011', 'ACTIVATED-SINCE', repeat('a9', 32), now(), now(), NULL);
            """);
        Assert.Equal([NewPolicyDefaults], await database.RowsAsync($"""SELECT {NewPolicyColumns} FROM policies WHERE "Version" = 'p3'"""));
        Assert.Equal(["null"], await database.RowsAsync("""SELECT "DeviceId" FROM draft_costs WHERE "SessionId" = 's-2'"""));

        // A device it signs in is found by the hash on its own row, which the migration left alone. One it
        // activates has that and no row in device_tokens.
        Assert.Equal(["ACTIVE"], await database.RowsAsync("""SELECT "Name" FROM devices WHERE "TokenHash" = repeat('a1', 32) AND "RevokedAt" IS NULL"""));
        Assert.Equal(1, await database.RunAsync("""UPDATE devices SET "LastSeenAt" = now() WHERE "TokenHash" = repeat('a1', 32)"""));
        Assert.Equal(["ACTIVATED-SINCE"], await database.RowsAsync("""
            SELECT "Name" FROM devices d WHERE "RevokedAt" IS NULL AND NOT EXISTS (SELECT 1 FROM device_tokens k WHERE k."DeviceId" = d."Id")
            """));

        // Its offboarding, table by table: it does not know the new tables, and leaves nothing in them.
        var deletes = string.Join('\n', OldTenantTables.Select(table => $"""DELETE FROM {table} WHERE "TenantId" = '{Acme}';"""));
        _ = await database.RunAsync($"""BEGIN; {deletes} DELETE FROM tenants WHERE "Id" = '{Acme}'; COMMIT;""");
        Assert.All(await CountsAsync(database, Acme), table => Assert.Equal(0, table.Value));
        Assert.All((await CountsAsync(database, Birch)).Where(t => t.Key is not ("publish_events" or "owners")), table => Assert.True(table.Value > 0, $"{table.Key} lost the other tenant's rows."));
    }

    [Fact]
    public async Task RowsWithoutTheirTenantDoNotStopItAndNoMoreCanBeWritten()
    {
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows + RowsWithoutTheirTenant);
        var columns = await OldColumnsAsync(database);
        var stored = await ContentsAsync(database, columns);

        await database.MigrateAsync(After);

        // Kept as they were, and still writable where the key is not what changes.
        var kept = await ContentsAsync(database, columns);
        Assert.All(stored, table => Assert.Empty(table.Value.Except(kept[table.Key])));
        Assert.Equal(["0"], await database.RowsAsync($"""SELECT count(*) FROM device_tokens WHERE "TenantId" = '{Nobody}'"""));
        Assert.Equal(2, await database.RunAsync("""UPDATE devices SET "LastSeenAt" = now() WHERE "Name" IN ('NO-TENANT', 'MISPAIRED')"""));

        // The same rows again under new ids: every table refuses, by the key it was given.
        var refused = new List<string>();
        foreach (var insert in Inserts(RowsWithoutTheirTenant.Replace("eeeeeeee-0000-0000-0000-0000000000", "eeeeeeee-0000-0000-0000-9900000000", StringComparison.Ordinal)
            .Replace("repeat('e", "repeat('f", StringComparison.Ordinal)
            .Replace("'s-1'", "'s-9'", StringComparison.Ordinal)
            .Replace("'hudu'", "'other'", StringComparison.Ordinal)
            .Replace("'Legal'", "'Other'", StringComparison.Ordinal)))
        {
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => database.RunAsync(insert));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, refusal.SqlState);
            refused.Add($"{refusal.TableName}|{refusal.ConstraintName}");
        }

        Assert.Equal(KeysForNewRowsOnly, refused.Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WhenItFailsTheDatabaseIsAsItWas()
    {
        // Its last statement empties a column, so a trigger that refuses that makes everything before it
        // succeed first, and none of it may be left. Each migration of a run is a transaction of its own:
        // the one before this, pending in the same run, stays applied, and the next run goes on from there.
        await using var database = await PostgresDatabase.CreateAsync("20261101042823_AdminSignInNonces");
        _ = await database.RunAsync($"""
            INSERT INTO tenants ("Id", "Name", "CreatedAt", "Seats") VALUES ('{Acme}', 'Acme IT', now(), 5);
            INSERT INTO integrations ("Id", "TenantId", "Provider", "SecretHint") VALUES (gen_random_uuid(), '{Acme}', 'hudu', 'ab12');
            CREATE FUNCTION refuse() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'refused by the test'; END $$;
            CREATE TRIGGER refuse BEFORE UPDATE ON integrations FOR EACH ROW EXECUTE FUNCTION refuse();
            """);

        var failure = await Assert.ThrowsAsync<PostgresException>(() => DatabaseMigrator.ApplyAsync(database.ConnectionString, TestContext.Current.CancellationToken));

        Assert.Equal("refused by the test", failure.MessageText);
        await using (var untouched = await PostgresDatabase.CreateAsync(Before))
        {
            Assert.Equal(await SchemaAsync(untouched), await SchemaAsync(database));
        }

        Assert.Equal([Before], await database.RowsAsync("""SELECT max("MigrationId") FROM "__EFMigrationsHistory" """));
        Assert.Equal(["ab12"], await database.RowsAsync("""SELECT "SecretHint" FROM integrations"""));

        _ = await database.RunAsync("DROP TRIGGER refuse ON integrations");
        var applied = await DatabaseMigrator.ApplyAsync(database.ConnectionString, TestContext.Current.CancellationToken);
        Assert.Equal([After, Next], applied);
    }

    [Fact]
    public async Task ASecondRunChangesNothingAndDownThenUpGivesTheSameSchema()
    {
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);
        var columns = await OldColumnsAsync(database);
        var schemaBefore = await SchemaAsync(database);
        await database.MigrateAsync(After);
        var schemaAfter = await SchemaAsync(database);
        var stored = await ContentsAsync(database, columns);
        var tokens = await database.RowsAsync("""SELECT "Id", "TokenHash" FROM device_tokens ORDER BY 1""");

        await database.MigrateAsync(After);
        Assert.Equal(schemaAfter, await SchemaAsync(database));
        Assert.Equal(tokens, await database.RowsAsync("""SELECT "Id", "TokenHash" FROM device_tokens ORDER BY 1"""));

        await database.MigrateAsync(Before);
        Assert.Equal(schemaBefore, await SchemaAsync(database));

        await database.MigrateAsync(After);
        Assert.Equal(schemaAfter, await SchemaAsync(database));
        Assert.Equal(stored, await ContentsAsync(database, columns));
        Assert.Equal(["3"], await database.RowsAsync("SELECT count(*) FROM device_tokens"));
    }

    [Fact]
    public async Task DeletingTheTenantsRowAloneRemovesEveryRowOfTheTenant()
    {
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);
        await database.MigrateAsync(After);
        _ = await database.RunAsync(string.Join('\n', new[] { (Acme, "aaaaaaaa"), (Birch, "bbbbbbbb") }.Select(t => $"""
            INSERT INTO publish_events ("Id", "TenantId", "UserId", "DeviceId", "At", "SessionId", "TicketId", "NoteType", "Destinations", "Minutes", "Landed", "Failed")
                VALUES (gen_random_uuid(), '{t.Item1}', '{t.Item2}-0000-0000-0000-000000000011', '{t.Item2}-0000-0000-0000-0000000000d1', now(), 's-1', '10042', 'internal', 'ticket_note', 0, 1, 0);
            """)));
        var kept = await CountsAsync(database, Birch);
        Assert.All(await CountsAsync(database, Acme), table => Assert.True(table.Value > 0, $"No row was seeded in {table.Key}."));

        Assert.Equal(1, await database.RunAsync($"""DELETE FROM tenants WHERE "Id" = '{Acme}'"""));

        Assert.All(await CountsAsync(database, Acme), table => Assert.True(table.Value == 0, $"{table.Key} kept rows of the deleted tenant."));
        Assert.Equal(kept, await CountsAsync(database, Birch));
    }

    [Fact]
    public async Task AnActivationUnderWayFinishesBeforeItStarts()
    {
        // Activation locks the tenant's row and then writes a device. The migration takes the tenants table
        // first too, so it waits there holding nothing the activation needs.
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);
        await using var activation = await database.ConnectAsync();
        await using var transaction = await activation.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var claim = new NpgsqlCommand($"""UPDATE tenants SET "Seats" = "Seats" WHERE "Id" = '{Acme}'""", activation, transaction))
        {
            _ = await claim.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var migration = database.MigrateAsync(After);
        await WaitForABlockedLockAsync(database);
        await using (var insert = new NpgsqlCommand($"""
            INSERT INTO devices ("Id", "TenantId", "UserId", "Name", "TokenHash", "ActivatedAt")
                VALUES ('aaaaaaaa-0000-0000-0000-0000000000d9', '{Acme}', 'aaaaaaaa-0000-0000-0000-000000000011', 'IN-FLIGHT', repeat('a9', 32), now())
            """, activation, transaction))
        {
            _ = await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await transaction.CommitAsync(TestContext.Current.CancellationToken);
        await migration;

        Assert.Equal([Repeated("a9")], await database.RowsAsync("""SELECT "TokenHash" FROM device_tokens WHERE "DeviceId" = 'aaaaaaaa-0000-0000-0000-0000000000d9'"""));
    }

    [Fact]
    public async Task ItGivesUpBehindATransactionThatDoesNotEnd()
    {
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);
        var schema = await SchemaAsync(database);
        await using var stuck = await database.ConnectAsync();
        await using var transaction = await stuck.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var read = new NpgsqlCommand("SELECT count(*) FROM devices", stuck, transaction))
        {
            _ = await read.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        var gaveUp = await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateAsync(After).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        // Npgsql wraps an error that may pass on another try.
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(gaveUp.GetBaseException()).SqlState);
        Assert.Equal(schema, await SchemaAsync(database));
    }

    [Fact]
    public async Task TheMigrationsMakeTheKeysAndIndexesTheModelNames()
    {
        // Eight keys are written by hand, so the names and columns are compared with the model's own.
        await using var database = await PostgresDatabase.CreateAsync(After);
        await using var db = database.Open();
        var relational = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var keys = relational.Tables.SelectMany(t => t.ForeignKeyConstraints.Select(k =>
            $"{t.Name}|{k.Name}|{Names(k.Columns)}|{k.PrincipalTable.Name}|{Names(k.PrincipalColumns)}|{(k.OnDeleteAction == ReferentialAction.Cascade ? "c" : "?")}"));
        var indexes = relational.Tables.SelectMany(t => t.Indexes.Select(i => $"{t.Name}|{i.Name}"));

        Assert.Equal(keys.Order(StringComparer.Ordinal), (await database.RowsAsync("""
            SELECT c.conrelid::regclass::text, c.conname::text,
                   (SELECT string_agg(a.attname, ',' ORDER BY k.n) FROM unnest(c.conkey) WITH ORDINALITY k(col, n) JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.col),
                   c.confrelid::regclass::text,
                   (SELECT string_agg(a.attname, ',' ORDER BY k.n) FROM unnest(c.confkey) WITH ORDINALITY k(col, n) JOIN pg_attribute a ON a.attrelid = c.confrelid AND a.attnum = k.col),
                   c.confdeltype::text
            FROM pg_constraint c WHERE c.contype = 'f'
            """)).Order(StringComparer.Ordinal));
        Assert.Equal(indexes.Order(StringComparer.Ordinal), (await database.RowsAsync("""
            SELECT i.indrelid::regclass::text, i.indexrelid::regclass::text FROM pg_index i JOIN pg_class t ON t.oid = i.indrelid
            WHERE t.relnamespace = 'public'::regnamespace AND NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conindid = i.indexrelid AND c.contype IN ('p', 'u'))
            """)).Select(row => row.Replace("\"", string.Empty, StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        static string Names(IEnumerable<IColumn> columns) => string.Join(',', columns.Select(c => c.Name));
    }

    [Fact]
    public void NoMigrationIsMissingForTheModel()
    {
        using var db = new DesignTimeContextFactory().CreateDbContext([]);

        Assert.False(db.Database.HasPendingModelChanges(), "The model changed without a migration: run dotnet ef migrations add.");
    }

    [Fact]
    public async Task TheCheckBeforeAMigrationCountsWhatIsThereAndOnlyReads()
    {
        // deploy/checks/pre-migration.sql, as docs/dev/deploy.md has the operator run it, on both schemas.
        await using var database = await PostgresDatabase.CreateAsync(Before);
        _ = await database.RunAsync(Rows);
        var check = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "deploy", "checks", "pre-migration.sql"), TestContext.Current.CancellationToken);
        var contents = await ContentsAsync(database, await OldColumnsAsync(database));

        var clean = await database.ResultsAsync(check);
        Assert.Equal(8, clean[0].Count);
        Assert.All(clean[0], line => Assert.EndsWith("|0", line, StringComparison.Ordinal));
        Assert.Empty(clean[1]);
        Assert.Equal(["2"], clean[2]);
        Assert.StartsWith("3|", Assert.Single(clean[3]), StringComparison.Ordinal);
        Assert.Equal(Before, clean[4][^1]);
        Assert.Empty(clean[^1]);
        Assert.Equal(contents, await ContentsAsync(database, await OldColumnsAsync(database)));

        _ = await database.RunAsync(RowsWithoutTheirTenant);
        var found = await database.ResultsAsync(check);
        Assert.Equal(["1", "1", "1", "1", "1", "1", "1", "2"], found[0].Select(line => line.Split('|')[1]));
        Assert.Equal(9, found[1].Count);

        await database.MigrateAsync(After);
        var migrated = await database.ResultsAsync(check);
        Assert.Equal(["0"], migrated[2]);
        Assert.Equal(KeysForNewRowsOnly.Length, migrated[^1].Count);
    }

    private const string NewPolicyColumns = """
        "RedactSsnRequired", "RedactCardsRequired", "RedactApiKeysRequired", "RedactPasswordsRequired", "RedactEmailsRequired", "ReviewBeforeDrafting", "SendHoldSeconds", "TimeIncrementMinutes", "TimeMinimumMinutes"
        """;

    private const string NewPolicyDefaults = "True|True|True|True|False|False|30|15|15";

    private static string Repeated(string pair) => string.Concat(Enumerable.Repeat(pair, 32));

    private static string Minute(string column) => $"""to_char("{column}" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI')""";

    /// <summary>One statement for each row of the seed's inserts, so that each can be refused on its own.</summary>
    internal static IEnumerable<string> Inserts(string sql)
    {
        foreach (var statement in sql.Split(";", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var values = statement.IndexOf("VALUES", StringComparison.Ordinal) + "VALUES".Length;
            foreach (var row in statement[values..].Split("),\n", StringSplitOptions.TrimEntries))
            {
                yield return $"{statement[..values]} {row.TrimEnd(')')})";
            }
        }
    }

    /// <summary>Every table and the columns it has now, but for the one the migration empties.</summary>
    internal static async Task<IReadOnlyDictionary<string, string>> OldColumnsAsync(PostgresDatabase database) =>
        (await database.RowsAsync("""
            SELECT c.table_name, string_agg(quote_ident(c.column_name), ', ' ORDER BY c.ordinal_position)
            FROM information_schema.columns c JOIN information_schema.tables t USING (table_schema, table_name)
            WHERE c.table_schema = 'public' AND t.table_type = 'BASE TABLE' AND c.column_name <> 'SecretHint'
            GROUP BY c.table_name
            """)).ToDictionary(row => row.Split('|')[0], row => row.Split('|')[1], StringComparer.Ordinal);

    /// <summary>Every row of each table as text, sorted: byte for byte what the columns hold.</summary>
    internal static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ContentsAsync(PostgresDatabase database, IReadOnlyDictionary<string, string> columns)
    {
        var contents = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (table, names) in columns)
        {
            contents[table] = await database.RowsAsync($"""SELECT ROW({names})::text FROM "{table}" ORDER BY 1""");
        }

        return contents;
    }

    /// <summary>How many rows the tenant has in each table with a TenantId.</summary>
    internal static async Task<IReadOnlyDictionary<string, int>> CountsAsync(PostgresDatabase database, string tenant)
    {
        var tables = await database.RowsAsync("""
            SELECT c.table_name FROM information_schema.columns c JOIN information_schema.tables t USING (table_schema, table_name)
            WHERE c.table_schema = 'public' AND t.table_type = 'BASE TABLE' AND c.column_name = 'TenantId' ORDER BY 1
            """);
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            counts[table] = int.Parse((await database.RowsAsync($"""SELECT count(*) FROM {table} WHERE "TenantId" = '{tenant}'"""))[0], System.Globalization.CultureInfo.InvariantCulture);
        }

        return counts;
    }

    /// <summary>Columns, constraints and indexes, as the server describes them.</summary>
    internal static async Task<IReadOnlyList<string>> SchemaAsync(PostgresDatabase database) =>
    [
        .. await database.RowsAsync("SELECT table_name, column_name, data_type, character_maximum_length, is_nullable, column_default FROM information_schema.columns WHERE table_schema = 'public' ORDER BY 1, 2"),
        .. await database.RowsAsync("SELECT conrelid::regclass::text, conname::text, pg_get_constraintdef(oid) FROM pg_constraint WHERE connamespace = 'public'::regnamespace ORDER BY 1, 2"),
        .. await database.RowsAsync("SELECT indexdef FROM pg_indexes WHERE schemaname = 'public' ORDER BY 1"),
    ];

    internal static async Task WaitForABlockedLockAsync(PostgresDatabase database)
    {
        for (var i = 0; i < 100; i++)
        {
            if ((await database.RowsAsync("SELECT count(*) FROM pg_locks WHERE NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())"))[0] != "0")
            {
                return;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Fail("The migration never waited for a lock.");
    }

    internal static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "deploy")) && Directory.Exists(Path.Combine(directory.FullName, "backend")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found above the test assembly.");
    }
}
