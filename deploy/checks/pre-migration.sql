-- What a database holds before `docker compose run --rm migrate` changes it (ST-180). It only reads: the
-- transaction is READ ONLY and is rolled back. It prints counts, ids, times and migration names, never an
-- address, a company's name or a credential.
--
-- From deploy/, as the schema's owner (docs/dev/deploy.md section 7):
--
--   docker compose exec -T postgres psql -U screentail -d screentail -v ON_ERROR_STOP=1 < checks/pre-migration.sql
--
-- It runs before and after the ST-180 and ST-194 migrations, on any database that has the ten migrations up to
-- 20261116154122_IntegrationChangesAndVaultBinding.

BEGIN TRANSACTION READ ONLY;

-- 1. Rows whose tenant is not there, and devices whose technician is not one of the device's tenant.
--    Expect 0 on every line. The ST-180 migration applies whatever they say, and holds only rows written
--    from then on to its keys. The ST-194 migration, which makes those keys cover every row, stops unless
--    all are 0, and names the same lines.
SELECT 'devices' AS rows_without_their_tenant, count(*) FROM devices x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'integrations', count(*) FROM integrations x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'integration_changes', count(*) FROM integration_changes x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'invites', count(*) FROM invites x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'company_mappings', count(*) FROM company_mappings x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'draft_costs', count(*) FROM draft_costs x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'session_metrics', count(*) FROM session_metrics x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'devices without a technician of their tenant', count(*) FROM devices x WHERE NOT EXISTS (SELECT 1 FROM users u WHERE u."Id" = x."UserId" AND u."TenantId" = x."TenantId");

-- 2. Which rows those are. Expect none.
SELECT 'devices' AS row_of, x."Id" AS id, x."TenantId" AS tenant_id, x."ActivatedAt" AS at FROM devices x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'integrations', x."Id", x."TenantId", x."ConnectedAt" FROM integrations x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'integration_changes', x."Id", x."TenantId", x."At" FROM integration_changes x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'invites', x."Id", x."TenantId", x."CreatedAt" FROM invites x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'company_mappings', x."Id", x."TenantId", x."CreatedAt" FROM company_mappings x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'draft_costs', x."Id", x."TenantId", x."At" FROM draft_costs x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'session_metrics', x."Id", x."TenantId", x."StartedAt" FROM session_metrics x WHERE NOT EXISTS (SELECT 1 FROM tenants t WHERE t."Id" = x."TenantId")
UNION ALL SELECT 'devices without a technician of their tenant', x."Id", x."TenantId", x."ActivatedAt" FROM devices x WHERE NOT EXISTS (SELECT 1 FROM users u WHERE u."Id" = x."UserId" AND u."TenantId" = x."TenantId")
ORDER BY 1, 4;

-- 3. What the ST-180 migration empties: a column nothing reads. 0 once it has run.
SELECT count(*) AS secret_hints_to_clear FROM integrations WHERE "SecretHint" IS NOT NULL;

-- 4. Devices: how many are active, how many were last seen over 60 days ago, how many never signed in.
SELECT count(*) FILTER (WHERE "RevokedAt" IS NULL) AS active_devices,
       count(*) FILTER (WHERE "RevokedAt" IS NULL AND COALESCE("LastSeenAt", "ActivatedAt") < now() - interval '60 days') AS not_seen_for_60_days,
       count(*) FILTER (WHERE "RevokedAt" IS NULL AND "LastSeenAt" IS NULL) AS never_signed_in
FROM devices;

-- 5. Which migrations have run.
SELECT "MigrationId" AS migration FROM "__EFMigrationsHistory" ORDER BY 1;

-- 6. How large the tables are (the server's own estimate), and transactions the migration would wait for.
--    It gives up after 5 seconds of waiting and changes nothing.
SELECT relname AS table_name, n_live_tup AS rows_about FROM pg_stat_user_tables WHERE schemaname = 'public' ORDER BY 1;
SELECT count(*) AS transactions_open_over_a_minute FROM pg_stat_activity
WHERE datname = current_database() AND xact_start < now() - interval '1 minute' AND pid <> pg_backend_pid();

-- 7. For information: history rows that name a device or a technician the tenant no longer has. Any number
--    is fine; these are records of what happened, and no key covers them.
SELECT 'session_metrics, device' AS history_row, count(*) FROM session_metrics m WHERE NOT EXISTS (SELECT 1 FROM devices d WHERE d."Id" = m."DeviceId" AND d."TenantId" = m."TenantId")
UNION ALL SELECT 'invites, device', count(*) FROM invites i WHERE i."DeviceId" IS NOT NULL AND NOT EXISTS (SELECT 1 FROM devices d WHERE d."Id" = i."DeviceId" AND d."TenantId" = i."TenantId")
UNION ALL SELECT 'integration_changes, device', count(*) FROM integration_changes c WHERE c."DeviceId" IS NOT NULL AND NOT EXISTS (SELECT 1 FROM devices d WHERE d."Id" = c."DeviceId" AND d."TenantId" = c."TenantId")
UNION ALL SELECT 'integration_changes, technician', count(*) FROM integration_changes c WHERE c."UserId" IS NOT NULL AND NOT EXISTS (SELECT 1 FROM users u WHERE u."Id" = c."UserId" AND u."TenantId" = c."TenantId");

-- 8. Credentials in the form that docs/security/key-rotation.md calls legacy.
SELECT count(*) AS legacy_credentials FROM integrations WHERE "BindingVersion" = 0 AND "SecretCiphertext" IS NOT NULL;

-- 9. Keys that do not cover the rows written before them. None before the ST-180 migration, eight after it,
--    none again after the ST-194 migration.
SELECT conrelid::regclass::text AS table_name, conname AS key_name FROM pg_constraint WHERE contype = 'f' AND NOT convalidated ORDER BY 1, 2;

ROLLBACK;
