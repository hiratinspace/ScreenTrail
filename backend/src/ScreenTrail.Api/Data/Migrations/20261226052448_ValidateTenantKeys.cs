using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ScreenTrail.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ValidateTenantKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ST-194. The eight keys TenantKeysAndSettings made for new rows come to cover the rows stored
            // before it. Each VALIDATE reads its table under SHARE UPDATE EXCLUSIVE, and tenants or users under
            // ROW SHARE, so reads and writes of all of them go on; a schema change or a VACUUM waits. That is why
            // all eight can stay in the one transaction EF gives a migration: they are validated together or
            // not at all. What it would wait for is another schema change, and it gives up on that.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // VALIDATE would stop at the first bad row with an error that quotes its ids. This counts them all
            // first, on the lines deploy/checks/pre-migration.sql prints. No more can appear in between: the
            // keys already hold every new row. A technician and a device are compared on user and tenant
            // together, so one whose technician is not there at all is counted too.
            migrationBuilder.Sql("""
                DO $$
                DECLARE counted text;
                BEGIN
                    SELECT string_agg(format('%s: %s', rows_of, n), ', ' ORDER BY rows_of COLLATE "C") INTO counted
                    FROM (
                        SELECT 'company_mappings' AS rows_of, count(*) AS n FROM company_mappings x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
                        UNION ALL SELECT 'devices', count(*) FROM devices x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
                        UNION ALL SELECT 'devices without a technician of their tenant', count(*) FROM devices x WHERE NOT EXISTS (SELECT 1 FROM users u WHERE u."Id" = x."UserId" AND u."TenantId" = x."TenantId")
                        UNION ALL SELECT 'draft_costs', count(*) FROM draft_costs x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
                        UNION ALL SELECT 'integration_changes', count(*) FROM integration_changes x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
                        UNION ALL SELECT 'integrations', count(*) FROM integrations x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
                        UNION ALL SELECT 'invites', count(*) FROM invites x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
                        UNION ALL SELECT 'session_metrics', count(*) FROM session_metrics x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
                    ) AS checks
                    WHERE n > 0;
                    IF counted IS NOT NULL THEN
                        RAISE EXCEPTION 'ValidateTenantKeys stopped and changed nothing: rows without their tenant are stored (%). deploy/checks/pre-migration.sql lists them, and docs/dev/deploy.md section 7 says what to do.', counted;
                    END IF;
                END $$;
                """);

            // A command each: the driver's time limit is per command, and each of these reads a whole table.
            migrationBuilder.Sql("""ALTER TABLE company_mappings VALIDATE CONSTRAINT "FK_company_mappings_tenants_TenantId";""");
            migrationBuilder.Sql("""ALTER TABLE devices VALIDATE CONSTRAINT "FK_devices_tenants_TenantId";""");
            migrationBuilder.Sql("""ALTER TABLE devices VALIDATE CONSTRAINT "FK_devices_users_TenantId_UserId";""");
            migrationBuilder.Sql("""ALTER TABLE draft_costs VALIDATE CONSTRAINT "FK_draft_costs_tenants_TenantId";""");
            migrationBuilder.Sql("""ALTER TABLE integration_changes VALIDATE CONSTRAINT "FK_integration_changes_tenants_TenantId";""");
            migrationBuilder.Sql("""ALTER TABLE integrations VALIDATE CONSTRAINT "FK_integrations_tenants_TenantId";""");
            migrationBuilder.Sql("""ALTER TABLE invites VALIDATE CONSTRAINT "FK_invites_tenants_TenantId";""");
            migrationBuilder.Sql("""ALTER TABLE session_metrics VALIDATE CONSTRAINT "FK_session_metrics_tenants_TenantId";""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: a key that has been validated stays so, the build before this one works with it,
            // and running Up again finds the work done. The keys themselves go with TenantKeysAndSettings.
        }
    }
}
