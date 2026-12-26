using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ScreenTrail.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class TenantKeysAndSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ST-180. Give up and change nothing, rather than hold every sign-in up behind a transaction that
            // does not end; run it again. The tenants table is locked first because activation, offboarding
            // and a change of seats start there (TenantLock): one under way finishes before this goes on.
            migrationBuilder.Sql("""
                SET LOCAL lock_timeout = '5s';
                SET LOCAL statement_timeout = '60s';
                LOCK TABLE tenants IN SHARE ROW EXCLUSIVE MODE;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_devices_users_UserId",
                table: "devices");

            migrationBuilder.DropIndex(
                name: "IX_devices_UserId",
                table: "devices");

            // The defaults are Model.cs's own, not the column type's zero: they are what a policy written
            // before these columns holds, and one written since by a build that does not name them.
            migrationBuilder.AddColumn<bool>(
                name: "RedactApiKeysRequired",
                table: "policies",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "RedactCardsRequired",
                table: "policies",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "RedactEmailsRequired",
                table: "policies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RedactPasswordsRequired",
                table: "policies",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "RedactSsnRequired",
                table: "policies",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReviewBeforeDrafting",
                table: "policies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "SendHoldSeconds",
                table: "policies",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "TimeIncrementMinutes",
                table: "policies",
                type: "integer",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<int>(
                name: "TimeMinimumMinutes",
                table: "policies",
                type: "integer",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<Guid>(
                name: "DeviceId",
                table: "draft_costs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientVersion",
                table: "devices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RevokedReason",
                table: "devices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TokenReuseSeenAt",
                table: "devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_users_TenantId_Id",
                table: "users",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_devices_TenantId_Id",
                table: "devices",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateTable(
                name: "device_tokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FirstUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_tokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_device_tokens_devices_TenantId_DeviceId",
                        columns: x => new { x.TenantId, x.DeviceId },
                        principalTable: "devices",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_device_tokens_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "publish_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SessionId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TicketId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    NoteType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Destinations = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    Landed = table.Column<int>(type: "integer", nullable: false),
                    Failed = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_publish_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_publish_events_devices_TenantId_DeviceId",
                        columns: x => new { x.TenantId, x.DeviceId },
                        principalTable: "devices",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_publish_events_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_publish_events_users_TenantId_UserId",
                        columns: x => new { x.TenantId, x.UserId },
                        principalTable: "users",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_draft_costs_TenantId_DeviceId",
                table: "draft_costs",
                columns: new[] { "TenantId", "DeviceId" });

            migrationBuilder.CreateIndex(
                name: "IX_devices_TenantId_UserId",
                table: "devices",
                columns: new[] { "TenantId", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_device_tokens_DeviceId_RetiredAt",
                table: "device_tokens",
                columns: new[] { "DeviceId", "RetiredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_device_tokens_TenantId_DeviceId",
                table: "device_tokens",
                columns: new[] { "TenantId", "DeviceId" });

            migrationBuilder.CreateIndex(
                name: "IX_device_tokens_TokenHash",
                table: "device_tokens",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_device_tokens_one_current",
                table: "device_tokens",
                column: "DeviceId",
                unique: true,
                filter: "\"RetiredAt\" IS NULL AND \"FirstUsedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_publish_events_TenantId_At",
                table: "publish_events",
                columns: new[] { "TenantId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_publish_events_TenantId_DeviceId",
                table: "publish_events",
                columns: new[] { "TenantId", "DeviceId" });

            migrationBuilder.CreateIndex(
                name: "IX_publish_events_TenantId_UserId",
                table: "publish_events",
                columns: new[] { "TenantId", "UserId" });

            migrationBuilder.AddForeignKey(
                name: "FK_draft_costs_devices_TenantId_DeviceId",
                table: "draft_costs",
                columns: new[] { "TenantId", "DeviceId" },
                principalTable: "devices",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Cascade);

            // A device's one token so far, as its current one. A device with no tenant is left out: this
            // table's key to tenants is checked at once.
            migrationBuilder.Sql("""
                INSERT INTO device_tokens ("Id", "TenantId", "DeviceId", "TokenHash", "IssuedAt", "FirstUsedAt", "RetiredAt")
                SELECT gen_random_uuid(), d."TenantId", d."Id", d."TokenHash", d."ActivatedAt", COALESCE(d."LastSeenAt", d."ActivatedAt"), NULL
                FROM devices d
                WHERE d."RevokedAt" IS NULL
                  AND EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = d."TenantId");
                """);

            // The keys on tables that already hold rows, by hand because EF has no way to say NOT VALID.
            // Every row written from here on is held to them, and deleting a tenant cascades; rows written
            // before are not read, so nothing already stored can stop this migration. The names are EF's,
            // which Down and the model snapshot go by.
            migrationBuilder.Sql("""
                ALTER TABLE company_mappings ADD CONSTRAINT "FK_company_mappings_tenants_TenantId"
                    FOREIGN KEY ("TenantId") REFERENCES tenants ("Id") ON DELETE CASCADE NOT VALID;
                ALTER TABLE devices ADD CONSTRAINT "FK_devices_tenants_TenantId"
                    FOREIGN KEY ("TenantId") REFERENCES tenants ("Id") ON DELETE CASCADE NOT VALID;
                ALTER TABLE devices ADD CONSTRAINT "FK_devices_users_TenantId_UserId"
                    FOREIGN KEY ("TenantId", "UserId") REFERENCES users ("TenantId", "Id") ON DELETE CASCADE NOT VALID;
                ALTER TABLE draft_costs ADD CONSTRAINT "FK_draft_costs_tenants_TenantId"
                    FOREIGN KEY ("TenantId") REFERENCES tenants ("Id") ON DELETE CASCADE NOT VALID;
                ALTER TABLE integration_changes ADD CONSTRAINT "FK_integration_changes_tenants_TenantId"
                    FOREIGN KEY ("TenantId") REFERENCES tenants ("Id") ON DELETE CASCADE NOT VALID;
                ALTER TABLE integrations ADD CONSTRAINT "FK_integrations_tenants_TenantId"
                    FOREIGN KEY ("TenantId") REFERENCES tenants ("Id") ON DELETE CASCADE NOT VALID;
                ALTER TABLE invites ADD CONSTRAINT "FK_invites_tenants_TenantId"
                    FOREIGN KEY ("TenantId") REFERENCES tenants ("Id") ON DELETE CASCADE NOT VALID;
                ALTER TABLE session_metrics ADD CONSTRAINT "FK_session_metrics_tenants_TenantId"
                    FOREIGN KEY ("TenantId") REFERENCES tenants ("Id") ON DELETE CASCADE NOT VALID;
                """);

            // The column is not used and stays for an earlier build's sake; what it held goes, and Down
            // does not bring it back.
            migrationBuilder.Sql("""UPDATE integrations SET "SecretHint" = NULL WHERE "SecretHint" IS NOT NULL;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_company_mappings_tenants_TenantId",
                table: "company_mappings");

            migrationBuilder.DropForeignKey(
                name: "FK_devices_tenants_TenantId",
                table: "devices");

            migrationBuilder.DropForeignKey(
                name: "FK_devices_users_TenantId_UserId",
                table: "devices");

            migrationBuilder.DropForeignKey(
                name: "FK_draft_costs_devices_TenantId_DeviceId",
                table: "draft_costs");

            migrationBuilder.DropForeignKey(
                name: "FK_draft_costs_tenants_TenantId",
                table: "draft_costs");

            migrationBuilder.DropForeignKey(
                name: "FK_integration_changes_tenants_TenantId",
                table: "integration_changes");

            migrationBuilder.DropForeignKey(
                name: "FK_integrations_tenants_TenantId",
                table: "integrations");

            migrationBuilder.DropForeignKey(
                name: "FK_invites_tenants_TenantId",
                table: "invites");

            migrationBuilder.DropForeignKey(
                name: "FK_session_metrics_tenants_TenantId",
                table: "session_metrics");

            migrationBuilder.DropTable(
                name: "device_tokens");

            migrationBuilder.DropTable(
                name: "publish_events");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_users_TenantId_Id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "IX_draft_costs_TenantId_DeviceId",
                table: "draft_costs");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_devices_TenantId_Id",
                table: "devices");

            migrationBuilder.DropIndex(
                name: "IX_devices_TenantId_UserId",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "RedactApiKeysRequired",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "RedactCardsRequired",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "RedactEmailsRequired",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "RedactPasswordsRequired",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "RedactSsnRequired",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "ReviewBeforeDrafting",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "SendHoldSeconds",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "TimeIncrementMinutes",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "TimeMinimumMinutes",
                table: "policies");

            migrationBuilder.DropColumn(
                name: "DeviceId",
                table: "draft_costs");

            migrationBuilder.DropColumn(
                name: "ClientVersion",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "RevokedReason",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "TokenReuseSeenAt",
                table: "devices");

            migrationBuilder.CreateIndex(
                name: "IX_devices_UserId",
                table: "devices",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_devices_users_UserId",
                table: "devices",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
