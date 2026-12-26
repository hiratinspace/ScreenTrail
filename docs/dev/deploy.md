# Deploying the backend and the web admin on one Linux host

ST-007, the host-agnostic part. `deploy/` runs the API, PostgreSQL and the web admin on any Linux
machine with Docker, served from **one HTTPS origin** (the admin session's cookie needs the page and
`/v1` on the same origin, ADR-0009). No host, domain or mail provider is chosen here: those are the
owner's, and every place that needs one has a placeholder.

```
Internet --443/80--> proxy (Caddy: TLS, the page, /v1 and /health forwarded) --edge--> api --data--> postgres
                                                                                        |
                                                              Google keys, drafting model, tenants' PSAs
```

| Container | Image | Runs as | Network | Ports on the host |
|---|---|---|---|---|
| `proxy` | built from `deploy/web/Dockerfile` (Caddy 2.11.7, the built `web/`) | uid 10001 | `edge` (fixed address) | 80, 443 (tcp and udp), IPv4 only |
| `api` | built from `backend/Dockerfile` (.NET 10 chiseled: no shell) | uid 1654 | `edge`, `data` | none |
| `postgres` | `postgres:17.11-alpine3.24` | uid 70 | `data` (internal: no way out) | none |
| `migrate` | the API image with `--migrate`, run by hand | uid 1654 | `data` | none |

Every container has a read-only root filesystem, no capabilities and `no-new-privileges`. Images are
pinned by version and digest. Secrets are files under `/run/secrets`, never environment variables or
image layers, and each container sees only its own. The API connects to the database as
`screentail_app`, which may read and write rows and nothing else (no table, temporary table or large
object, and no connection to the server's other databases); migrations and backups use the
schema's owner, `screentail`. These names, the database's and the compose project's (which names the
volumes) are from before the product was renamed ScreenTrail, and are kept so an existing deployment
keeps its data.

## 1. Pick a host and a name (owner decision)

Any Linux machine you can reach over SSH, with **rootful Docker Engine 24 or later and Compose 2.24 or
later** (`docker compose version`), about 2 GB of memory, and **TCP 80 and 443 and UDP 443 open from
the internet** (Let's Encrypt checks TCP 80 and 443; UDP 443 carries HTTP/3; nothing else needs to be
open). Rootless Docker and Podman forward ports through a user-space helper that hides each client's
address, so every client would share one rate-limit count. Pick the name the admin will live at, for
example `admin.yourcompany.example`. Put the host's IPv4 address in DNS as an `A` record for that name
(**no `AAAA` record**: see "What not to do"), and wait until `dig +short admin.yourcompany.example`
answers it.

## 2. Get the code and fill in the two settings files

```bash
git clone https://github.com/hiratinspace/ScreenTrail.git && cd ScreenTrail/deploy
cp env.example .env           # compose's settings: the name, the client id, ports
cp api.env.example api.env    # the API's settings: signup allowlist, seats, drafting provider
```

Git ignores `.env`, `api.env` and `secrets/`. Neither settings file holds a secret. In `.env` set
`SCREENTRAIL_DOMAIN`. In `api.env` set `Admin__SignupAllowlist__0` to the Google address that will
create the first tenant (add `__1`, `__2` for more), and review the ADR-0009 defaults listed there.
Delete a line rather than blanking it: an empty value is not the default.

## 3. Create the Google OAuth client id

As in `docs/dev/web-admin.md` section 1: a **Web application** client whose **Authorized JavaScript
origin** is `https://<SCREENTRAIL_DOMAIN>` exactly (no path, no trailing slash), with no redirect URI.
The client secret Google shows is not used anywhere; do not store it. Put the client id in `.env` as
`ADMIN_GOOGLE_CLIENT_ID`: compose gives it to the API and bakes it into the page when the proxy image
is built. Without it the page says sign-in is not configured.

## 4. Make the secrets

```bash
./make-secrets.sh             # writes ./secrets/*; never prints a secret, never replaces one
```

It writes the database passwords, both connection strings, the JWT signing key (48 random bytes, base64;
the API refuses anything but base64 or hex of at least 32) and the vault's master key (32 random bytes),
in a directory only you can enter. For drafting, put the provider's key in `secrets/summarization-api-key` without echoing it into
your shell history:

```bash
read -rs KEY && printf '%s' "$KEY" > secrets/summarization-api-key && unset KEY
```

Left empty, the API starts and answers drafts with `501 not_configured`. **Back up `secrets/`**
somewhere safe and separate from the database backups: without `vault-master-key` the stored
integration credentials cannot be opened, and nothing can recreate it.

## 5. First start

```bash
docker compose build
docker compose up -d postgres
docker compose run --rm migrate     # "migrations: applied N: ..."
docker compose up -d
docker compose ps                   # postgres, api and proxy "healthy"
curl https://<SCREENTRAIL_DOMAIN>/health   # {"status":"ok"}
```

The first start asks Let's Encrypt for the certificate, which takes a few seconds once DNS and port 80
are right; `docker compose logs proxy` says why if not. **Migrations never run on their own**: the
`migrate` service applies the ones compiled into the image you built and exits, and running it twice
is a no-op.

## 6. The first tenant and the first technician

Open `https://<SCREENTRAIL_DOMAIN>` and sign in with Google as the allowlisted address. The first sign-in
asks for the organisation's name and creates the tenant with that person as its owner
(`Admin__NewTenantSeats` seats). From then on, **Technicians and seats → Invite a technician** gives a
one-time code to hand on (there is no mail provider yet), which the technician enters in the Windows
client's **Settings → This device**. The client reaches the backend at `https://<SCREENTRAIL_DOMAIN>`:
an installed client reads that address from the machine-wide setting its installer writes
(`BACKENDURL`, `docs/dev/installer.md`); `SCREENTRAIL_BACKEND` is for development builds only. Give it
on either installer's command line, as an administrator:

```powershell
ScreenTrail-Setup.exe BACKENDURL=https://<SCREENTRAIL_DOMAIN> /quiet /norestart /log C:\Windows\Temp\screentrail-setup.log
msiexec /i ScreenTrail.msi BACKENDURL=https://<SCREENTRAIL_DOMAIN> /qn /norestart /l*v C:\Windows\Temp\screentrail-install.log
```

The operator's command line works through the same image:

```bash
docker compose run --rm api --invite new:Acme:5 tech@acme.example   # prints the code once
docker compose run --rm api --set-seats <tenant-id> 8               # prints the old number, the new one and the seats in use
docker compose run --rm api --set-policy <tenant-id> retention=7
docker compose run --rm api --set-policy <tenant-id> time-increment=6 time-minimum=12   # how time entries are rounded
docker compose run --rm api --set-policy <tenant-id> send-wait=60   # the shortest wait before a session is sent for drafting
docker compose run --rm api --set-policy <tenant-id> review-before-drafting=true   # a technician sends each session
docker compose run --rm api --set-policy <tenant-id> mask-emails=true   # every PC masks email addresses
docker compose run --rm api --suspend-tenant <tenant-id> --confirm "<tenant name>"  # pauses it, deletes nothing
docker compose run --rm api --resume-tenant <tenant-id>                              # ends the pause
docker compose run --rm api --offboard-tenant <tenant-id>                          # shows what it holds, deletes nothing
docker compose run --rm api --offboard-tenant <tenant-id> --confirm "<tenant name>"  # deletes every row of it
```

`--invite` stores the address lower-cased and refuses one the web admin would refuse, a tenant id that does
not exist, and seats outside 1 to 1000. `--offboard-tenant` without `--confirm`, or with a name that is not
the tenant's, prints the tenant's name and the rows each table holds and deletes nothing; an unknown tenant
id is said to be unknown. Each exits non-zero when it refused or found no tenant.

`--set-seats` takes 1 to 1000 and changes how many devices the tenant may have active; the web admin shows
the new total on its next load. Setting fewer seats than are in use switches nobody off: the command prints,
for example, `5 in use, over the new limit by 2`, and new activations get the usual seat-limit answer until
enough devices are revoked. It exits 1 for an unknown tenant id and 2, with its usage, for a refused value;
neither writes anything.

`--suspend-tenant` pauses a tenant, for non-payment or for cause. From its next request each PC is refused
with the code `tenant_suspended` and says "ScreenTrail is paused for your organization, so nothing is being
sent." Nothing is deleted or revoked: PCs keep their activation, drafts wait on them, sessions there are
still deleted after the tenant's retention period, and the tenant's owner cannot sign in to the web admin.
Without `--confirm` and the tenant's exact name it changes nothing. `--resume-tenant` ends the pause: PCs
carry on by themselves with no new invite, and waiting drafts go within about an hour. **A PC with a build
from before this command reads the pause as a revocation** and says a new invite is needed, until its next
sign-in after the pause ends. Both exit 0 when done or already so, 1 for an unknown tenant, 2 when refused.

`--set-policy` changes only the fields it names and keeps the rest of the tenant's latest policy; it
prints each field it changed, before and after, and writes nothing when nothing differs. An unknown key or
a malformed value is refused. Turning `locked` or `local-only` off where it is on also needs
`--confirm-unlock`, because the tenant's devices then leave local-only within the hour. `time-increment`
(1 to 60 minutes) is what a session's time is rounded up to a multiple of, and `time-minimum` (0 to 240) the
shortest time entry; the shortest entry is a multiple of the increment, so changing one often means giving
both. Without them a tenant's PCs use 15 and 15. `send-wait` (0 to 120 seconds, 0 for none) is the shortest
wait before a finished session is sent for drafting; a technician may choose a longer one. It holds from the
first policy saved for the tenant, at 30 unless another was named; before that a technician's own applies.
`review-before-drafting` (`true` or `false`, `false` unless set) holds every finished session on its PC until
the technician has opened it in Review and sent it for drafting; a PC needs the version that came with the
setting (ST-193) to follow it, which `Clients__MinimumVersion` can require.
`mask-ssn`, `mask-cards`, `mask-api-keys`, `mask-passwords` and `mask-emails` (`true` or `false`) say which
masking rules every PC keeps on. The first four are `true` and `mask-emails` is `false` unless set, with or
without a saved policy. `false` turns nothing off: it leaves the rule to the technician, and an installed
copy masks the first four whatever is set. A session being recorded only ever gets more masking; less waits
until it has ended.

## 7. Updating

```bash
./backup.sh          # one dump into ~/screentrail-backups before anything changes (section 8)
git pull
docker compose build
docker compose run --rm migrate
docker compose up -d
```

`migrate` prints the migrations it applied. Each one is a transaction of its own: if one fails, nothing of
it is left, the ones before it stay applied, and running `migrate` again goes on from there. The API that is
still running goes on working either way, so nothing has to be undone first.

### Look at the database before a migration

`deploy/checks/pre-migration.sql` says what a database holds before `migrate` changes it. It only reads
(its transaction is `READ ONLY`), and prints counts, ids and times, never an address, a company's name or a
credential. Run it from `deploy/` after the backup and before `migrate`:

```bash
docker compose exec -T postgres psql -U screentail -d screentail -v ON_ERROR_STOP=1 < checks/pre-migration.sql
```

What to look for before the ST-180 migration (`TenantKeysAndSettings`) and the ST-194 one after it
(`ValidateTenantKeys`), which one `migrate` applies in turn:

- **The first table**: rows whose tenant is not in the database. Expect 0 on every line. The first migration
  applies whatever it says and deletes none of them; from then on the database refuses new ones. The second
  makes the same keys cover the rows stored before, and stops if a line is not 0.
- **`transactions_open_over_a_minute`**: expect 0. Each migration waits 5 seconds for a lock and then gives
  up with `canceling statement due to lock timeout`, having changed nothing. Run `migrate` again. Only the
  first waits for an open transaction that reads or writes; the second waits only for a schema change or a
  `VACUUM`, and reads and writes go on while it runs.
- **The last table**: the keys that do not cover the rows stored before them. Empty before the first
  migration, eight keys after it, and empty again after the second.

**If `migrate` stops with `ValidateTenantKeys stopped and changed nothing`**, the message says how many rows
are without their tenant in which table, for example `(invites: 1)`, and nothing about the rows themselves.
None was changed or deleted, the ST-180 migration stays applied, and the API runs with or without this one,
so `docker compose up -d` can go ahead. Then:

1. Run the check above and keep its output: its second table lists each row's table, id, tenant id and time.
   One device can be on two lines, `devices` and `devices without a technician of their tenant`.
2. Ask before deleting anything. The rows belong to no tenant, or pair a device with another tenant's
   technician, and which of the two it is decides what is right.
3. When the first table is 0 on every line, run `migrate` again. It prints
   `migrations: applied 1: 20261226052448_ValidateTenantKeys`, and the check's last table is empty.

A changed `ADMIN_GOOGLE_CLIENT_ID` or `SCREENTRAIL_DOMAIN` needs `docker compose build proxy` and
`docker compose up -d`.

A database volume made before 2026-11-28 was set up by an older `deploy/postgres/initdb/10-app-role.sh`,
which runs only when the volume is first made. Once, run the two statements the script has since gained,
so the API's role can no longer connect to the server's other databases or make large objects:

```bash
docker compose exec -T postgres psql -U screentail -d screentail -v ON_ERROR_STOP=1 \
    -c 'REVOKE CONNECT, TEMPORARY ON DATABASE postgres, template1 FROM PUBLIC' \
    -c 'REVOKE EXECUTE ON FUNCTION lo_create(oid), lo_creat(integer), lo_from_bytea(oid, bytea) FROM PUBLIC'
```

Running them again changes nothing. `deploy/smoke.sh` checks both on a new volume. To move an image to a newer patch, change its tag and digest together in the
Dockerfile or `compose.yaml`.

### Retire an old client version

Each PC says its ScreenTrail version on every call. To stop serving versions below one (three numbers, as
Settings shows it), set this in `api.env` and run `docker compose up -d`:

```
Clients__MinimumVersion=0.1.1700
```

A PC below it, or one that sends no version, is answered 426 and tells the technician: "This version of
ScreenTrail is too old to connect. Ask your ScreenTrail admin to install the current version." It keeps
its enrolment. Sessions stay on the PC under the usual retention, drafts wait, and both go on after the
update with no new invite. The web admin and `/health` are not affected; under Technicians and devices the
owner sees "Needs an update" beside each PC last seen on a version below it (ST-191).

Builds made before ST-162 send no version and count as too old for any floor. Tell the customer and
give them the new installer first: until a PC is updated it cannot draft, search tickets or publish. To
undo it, delete the line and run `docker compose up -d` again; a PC picks up within the hour.

The API's log has one line for each refused call, with the device's id and the version.

### How PCs sign in: a new token each time, and sign-out after long silence

A PC signs in about once an hour with its refresh token (ST-181). Each answer carries its next refresh
token; the PC stores it and presents it the next time. The token it presented stays good until the next
one has been presented, with no time limit, so an answer that never arrived, a PC that was offline for
weeks and a ScreenTrail version that does not store the new token all keep working. What a PC that keeps
up never presents is a token it has already replaced. Two settings in `api.env` decide the rest; both are
read when the API starts, so a change is `docker compose up -d` and nothing else, in either direction, at
any time. A value the API cannot read stops it from starting and the log names the setting.

```
Devices__TokenRotation=report
Devices__IdleSignOutDays=60
```

`Devices__TokenRotation`:

| Value | A new token at each sign-in | A PC presents a token it had already replaced |
|---|---|---|
| `off` | no | It signs in. Nothing is recorded. |
| `report` (the default) | yes | It signs in, and its row records when (`TokenReuseSeenAt`), which the owner sees in the web admin. Nobody is signed out. |
| `revoke` | yes | The device is revoked with the reason `token_reused`, and needs a new invite. |

Run `report` first. Move to `revoke` once the PCs have been signing in for some weeks and this prints 0, or
only rows you can explain (a PC restored from a disk image or a virtual machine put back to a snapshot
presents an old token, and is such a row):

```bash
docker compose exec -T postgres psql -U screentail -d screentail -c \
    'SELECT "Id", "TokenReuseSeenAt" FROM devices WHERE "RevokedAt" IS NULL AND "TokenReuseSeenAt" IS NOT NULL'
```

Each owner sees the same for their own PCs under Technicians and devices, with what it can mean and what to
do, and why a PC was signed out ([web-admin.md, section 3](web-admin.md#3-run-it-locally)).

To go back, set `report` again. A device already revoked stays revoked. A replaced token is kept for 90
days, as a hash; after that it is a token nobody issued and is refused in every mode. A token replaced
less than two minutes ago is answered 409 `token_replaced` and changes nothing, so a request that was
still on its way while the PC signed in again is not taken for a copy. One device may sign in 12 times in
ten minutes; the call past that is answered 429 with `Retry-After`, and the PC tries again by itself.

`Devices__IdleSignOutDays`: a device that has not signed in for this many days is revoked at its next
sign-in, with the reason `idle`; its seat is free and the technician needs a new invite. 60 by default; 7
to 365; `0` never signs a device out for this, which is the setting for a test or demo server left alone
for months. Before the first start with this release, query 4 of `deploy/checks/pre-migration.sql`
(`not_seen_for_60_days`) says how many devices the default would sign out at their next sign-in. A PC in
local-only mode still signs in when ScreenTrail starts and for its hourly policy check, so a PC in use is
not idle. While a tenant is suspended its PCs are told so, get no new token, and
each call still counts as a sign-in, so the suspension is not later read as silence.

The API's log has one line when a replaced token is presented and one when a device is signed out for
silence, each with the device's and the tenant's id and never a token.

**Going back to the release before ST-181.** The database keeps what that release reads: each device's
row still names its newest token. So the earlier release signs in every PC that stored its last answer,
and devices it activates sign in after the update with nothing to do. To make it hold for every PC, the
ones whose last answer was lost included: set `Devices__TokenRotation=off`, `docker compose up -d`, wait
two hours (each running PC signs in once, and its row then names the token it holds), then start the
earlier release. Leave the database as it is. A PC that was switched off for those two hours and holds an
older token says its access was revoked while the earlier release runs, keeps its token, and signs in by
itself once the current release is back.

## 8. Backups, restore and the health check

The database is the volume `screentail_postgres-data`. Three scripts in `deploy/` look after it. None
of them chooses a host, a place to copy backups to, or a way to send an alert: those are the owner's
(section 10), and each has a setting.

### A backup, on a schedule

```bash
./backup.sh                              # one dump into ~/screentrail-backups
./backup.sh /mnt/backups/screentrail     # or another directory
```

`backup.sh` runs `pg_dump` inside the postgres container as the schema's owner and writes
`backup-<UTC time>.dump` (for example `backup-20261129T021500Z.dump`). A directory it makes is 0700,
and the file is 0600, so only the account that ran it can read the dump; a directory that already
exists keeps its mode, and is refused if its group or everyone can write to it. The dump is written under another name and read back from end to end by
`pg_restore` before it takes its place, so a dump that stopped half way is never left looking like a
backup. It refuses a directory inside the checkout. `SCREENTRAIL_BACKUP_KEEP=14` keeps the newest fourteen and removes older
ones after a good backup; without it nothing is ever removed, so set it once you have decided how long
to keep them, or the disk fills.

Run it as often as you can afford to lose. An example for the crontab of the account that runs Docker
(`crontab -e`), every night at 02:15, keeping fourteen; the path is wherever the checkout is. Cron
runs with a short `PATH`: if `docker` is not in `/usr/bin` or `/bin` on the host (`command -v docker`
says where), put a `PATH=` line naming its directory at the top of the crontab, or the scripts say
"docker was not found".

```
PATH=/usr/local/bin:/usr/bin:/bin
15 2 * * * SCREENTRAIL_BACKUP_KEEP=14 /srv/screentrail/deploy/backup.sh >> $HOME/screentrail-backup.log 2>&1
```

A dump holds every tenant's rows, the sealed credentials included. **Keep copies off the host** (a
backup that lives only beside the database is lost with it), readable by their owner only, and apart
from the copy of `secrets/`. Copying them elsewhere is not done by the script, because where they go is
not chosen yet.

### A restore that is checked

```bash
./restore-check.sh                       # the newest dump in ~/screentrail-backups
./restore-check.sh /mnt/backups/screentrail
```

A backup nobody has restored is a hope. `restore-check.sh` restores the newest dump into a scratch
database, `screentail_restore_check`, beside the live one, and checks that `pg_restore` finished without
an error, that every table the dump lists arrived, and that the record of applied migrations is there.
It prints each table's row count beside the live database's count now (names and counts only, never a
row), then removes the scratch database, whether the check passed or not (if the script is killed
outright, the next run removes what it left). When `pg_restore` fails it names the table it stopped
at and nothing more, because `pg_restore`'s own message can quote a row; run `pg_restore` by hand to
read it. A pass means the dump restores and holds its tables and its migration record: it does not
know how many rows there should be, so read the counts. The live database is only
read. The scratch copy is closed to every role but the schema's owner and is restored without the API
role's grants. It needs as much free space on the data volume as the database itself. Exit status 0
means the backup restored. With `--compare-live` it also fails when any count differs from the live
database, which is right only for a backup taken a moment ago with nothing writing (CI does this); on a
working host the counts differ by whatever was written since the backup.

Run it after the first backup on a new host, and then on a schedule too, for example weekly:

```
45 2 * * 0 /srv/screentrail/deploy/restore-check.sh >> $HOME/screentrail-backup.log 2>&1 || /usr/local/bin/screentrail-alert "ScreenTrail: the weekly restore check failed"
```

### The health check and its alert

```bash
SCREENTRAIL_HEALTH_URL=https://admin.example.com/health ./health-check.sh
```

`health-check.sh` checks that the address answers `{"status":"ok"}` over HTTPS within ten seconds, that
the postgres, api and proxy containers are running and healthy, and, when
`SCREENTRAIL_BACKUP_MAX_AGE_HOURS` is set, that a backup newer than that exists in
`SCREENTRAIL_BACKUP_DIR`. Without `SCREENTRAIL_HEALTH_URL` it asks `https://<SCREENTRAIL_DOMAIN>/health`
from `deploy/.env`. It prints a line per check and a verdict on every run, so a log of it grows: send
its output to a file you rotate, or to `/dev/null`. Exit status 0 is healthy, 1 is not, 2 means it
could not check. A container that has just been restarted, as an update does, counts as healthy while
Docker's first probe is still to come, provided the address already answers.

It alerts by running a program you name in `SCREENTRAIL_ALERT_COMMAND`, with one argument, a one-line
message such as `ScreenTrail on host1 is DOWN: the api container is not running`, and with
`SCREENTRAIL_ALERT_STATUS` set to `down` or `ok`. It runs it once when something fails, again when
what is failing changes, again every `SCREENTRAIL_ALERT_REPEAT_MINUTES` (60) while nothing changes, and
once when all is well again, so an outage is one message and not one every few minutes. A backup that
is too old, with everything else well, is sent as "needs attention", not as "DOWN". One failed run is
enough for a message: a ten-second blip that a run happens to meet is one "down" and one "ok". The
program must exit non-zero when it could not send, so that the next run tries again. The message names the check and the host and
nothing else (INV-10). No way of sending is chosen here. The program can be three lines; two examples,
with placeholders:

```sh
#!/bin/sh
# /usr/local/bin/screentrail-alert, by mail (needs a working `mail` on the host):
printf '%s\n' "$1" | mail -s "$1" you@example.com
```

```sh
#!/bin/sh
# or to a chat or paging service that takes a web request; keep its address out of the checkout:
curl --silent --fail --max-time 10 --data-urlencode "message=$1" "$(cat /etc/screentrail-alert-url)" >/dev/null
```

Every five minutes, with the backup's age checked against a nightly schedule:

```
*/5 * * * * SCREENTRAIL_ALERT_COMMAND=/usr/local/bin/screentrail-alert SCREENTRAIL_BACKUP_MAX_AGE_HOURS=26 /srv/screentrail/deploy/health-check.sh >> $HOME/screentrail-health.log 2>&1
```

**A check on the host cannot tell you the host is down.** Run it from a second machine as well, with
`--remote`: that needs only `health-check.sh`, `sh` and `curl`, and checks the address alone.

```
*/5 * * * * SCREENTRAIL_HEALTH_URL=https://admin.example.com/health SCREENTRAIL_ALERT_COMMAND=/usr/local/bin/screentrail-alert /opt/health-check.sh --remote >/dev/null 2>&1
```

### Restoring for real

To put a dump back as the live database:

```bash
docker compose stop api proxy
docker compose exec -T postgres pg_restore -U screentail -d screentail --clean --if-exists \
    < ~/screentrail-backups/backup-YYYYMMDDTHHMMSSZ.dump
docker compose run --rm migrate     # brings an older dump up to this build's schema, and takes the
                                    # API's role's writes on the migration record back
docker compose up -d
```

A restore onto a new host needs the same `secrets/` directory copied there first, before the first
`up` (the API's role and its password are made when the volume is first initialised): then
`docker compose up -d postgres`, the restore and `migrate` as above, then `docker compose up -d`. Keep
backups of `secrets/` readable by their owner only (`umask 077`, files 0600, for example
`(umask 077 && tar -czf ~/screentrail-secrets-$(date +%F).tgz -C . secrets)`), and apart from the
database dumps. Caddy's volume `screentail_caddy-data` holds the certificate and ACME account; losing it
only means asking for a new certificate. No frame or capture is ever in the database (INV-7), only
tenants, devices, policy, sealed credentials and counts.

**Rotating the vault's master key** is `docs/security/key-rotation.md`, steps 1 to 5, exactly. Put the
second key in a `compose.override.yaml` beside `compose.yaml` (compose reads it on its own; git does
not track it) rather than editing the tracked file:

```yaml
services:
  api:
    secrets:
      - source: vault-previous-master-key
        target: Vault__PreviousMasterKey
secrets:
  vault-previous-master-key:
    file: ${SCREENTRAIL_SECRETS_DIR:-./secrets}/vault-previous-master-key
```

1. Make the new key: `mv secrets/vault-master-key secrets/vault-previous-master-key`, then
   `(umask 077 && openssl rand -base64 32 | tr -d '\n' > secrets/vault-master-key) && chmod 0644 secrets/vault-master-key`.
   **Do not restart the API** (nor run `up`, or reboot) between the `mv` and the override being in
   place: it would start with the new key alone, and every stored credential would be unreadable until
   the previous key is back.
2. and 3. With the override in place, `docker compose up -d api`: the API now has both keys, seals new
   credentials under the new one and still opens rows under the old one.
4. Rewrap: `docker compose run --rm api --rotate-vault-keys`, then run it again; the second run must
   print `rotated 0` and `rows not under the current key: 0` (key-rotation.md says what to do if it
   does not).
5. Remove the override and `secrets/vault-previous-master-key`, then `docker compose up -d api`.

Changing `jwt-signing-key` ends every admin session and every access token at once (devices renew with
their refresh tokens); there is no reason to change it unless it leaked.

`Summarization__FallbackApiKey` is not supplied by this layout: the service has no fallback drafting
provider wired yet. When it does, it goes in the same way as the vault's previous key above, as a
secret file with target `Summarization__FallbackApiKey`, never in `api.env`.

## 9. What not to do

- **Never set `ASPNETCORE_FORWARDEDHEADERS_ENABLED`.** The API trusts `X-Forwarded-For` only from the
  proxy's fixed address (`ForwardedHeaders__KnownProxies__0`, set by compose from `SCREENTRAIL_PROXY_IP`)
  and refuses to start with the variable on as well (ADR-0009).
- **Never publish PostgreSQL's port or the API's.** Only the proxy has ports; the `data` network has no
  route out. Reach the database with `docker compose exec postgres psql -U screentail`.
- **Never put a secret in `.env`, `api.env` or `compose.yaml`**, and never commit `secrets/`.
- **Never run the API in Development** on a host: Development reads user secrets and allows the demo
  PSA and the scripted drafting provider, which the API refuses anywhere else for good reason.
- **Never add an `AAAA` record or publish the proxy on IPv6.** The edge network is IPv4 only, so Docker
  would hand every IPv6 connection to Caddy from the network's gateway, and the API would count every
  IPv6 client as that one address: one of them could lock all the others out of sign-in and
  activation. `compose.yaml` publishes on `0.0.0.0` only. Full IPv6 is a follow-up (below).
- **Never set `ForwardedHeaders__KnownNetworks`** to the edge subnet (or anything wider than the
  proxy's one address). The subnet holds Docker's gateway, which is where the host and, with IPv6,
  every IPv6 client come from, so it would trust them to name their own address.
- **Never run `docker compose down -v`** (or `--volumes`): it deletes the database volume and Caddy's
  certificates. `docker compose down` alone keeps them.
- **Never run this under rootless Docker or Podman**: their port forwarding hides each client's
  address (see section 1).
- **Never run the Docker daemon with `"iptables": false`**: every published connection then goes
  through `docker-proxy`, so every client arrives from the edge network's gateway and shares one count.
- **Never keep a copy of `secrets/` readable by anyone else**: back it up with `umask 077`, files 0600.
- Do not turn on Caddy's access log: a request's path can carry text a technician typed (INV-10).
- Do not put another proxy or CDN in front without telling Caddy how to find the real client, or every
  client's address becomes the CDN's and shares one rate-limit count. Plain `trusted_proxies` is not
  enough: Caddy then takes the left-most `X-Forwarded-For` entry, which the client wrote. Use
  `trusted_proxies_strict` with the CDN's ranges, or the CDN's own client-address header (for
  Cloudflare, `client_ip_headers CF-Connecting-IP` with `trusted_proxies` set to Cloudflare's ranges),
  and let only the CDN's ranges reach ports 80 and 443 at the host's firewall.

## 10. Owner decisions still open

- **The host and the name** (above), and whether staging is a second copy of this on another name.
- **A mail provider** for invites and the offboarding receipt (ST-010); until then codes are handed on.
- **ADR-0009's list**: the signup allowlist and seats, session and nonce lifetimes, one rate budget or
  two for an office behind one address (17), IPv6 width (18), binding the nonce to the browser (19),
  more than one API instance (20; this layout runs one).
- **HSTS beyond `max-age=31536000`** (`includeSubDomains`, `preload`), which reaches other names.
- **Backups**: the scripts exist (section 8). Still to choose: where copies go off the host, how often
  to back up and how many to keep, how the alert is sent, which second machine runs the remote health
  check, and who reads the restore check's result.
- **Full IPv6**: an IPv6 subnet on the edge network with a fixed IPv6 address for the proxy, listed as
  `ForwardedHeaders__KnownProxies__1`, then publishing on `[::]` and adding the `AAAA` record.
- **A superuser as the schema owner.** `POSTGRES_USER` (`screentail`), which migrations and backups use,
  is a superuser, as the postgres image makes it. A non-superuser owner of the database and schema would
  narrow what a leaked `migrate-connection` can do.
- **Plaintext between the API and PostgreSQL** on the internal bridge. If PostgreSQL moves off this host
  (a managed database), the connection string needs `SSL Mode=VerifyFull` and the server's CA.
- **Memory and process limits.** The API has `mem_limit` 2g by default (`SCREENTRAIL_API_MEMORY` in
  `.env`). It is a backstop, not a guarantee. The friendlier of the two choices was taken: 1536m would
  have left PostgreSQL room on a 2 GB host, but .NET caps its heap at 75% of the limit, about 1.15 GB,
  which is under a rough 1.2 GB estimate for one tenant's full burst of drafts and publishes at their
  largest, so a burst a team can really make could fail mid-request. At 2g the heap cap is 1.5 GB. On a
  2 GB host the limit therefore equals the host and keeps nothing back for PostgreSQL; on a larger host,
  set it to leave PostgreSQL and Caddy a gigabyte or more. The gates are per tenant, so no fixed figure
  covers every tenant bursting at once. PostgreSQL and Caddy have no memory limit, and no container has
  `pids_limit`: sized to the host once it is chosen.
- **The proxy build's two Alpine packages are not pinned** (`libcap-getcap`, `libcap-setcap`, used only
  to strip a file capability and then removed); the base images are pinned by digest.
- **Processes on the host can reach the API directly** on the edge network, bypassing Caddy (but not
  the forwarded-headers trust, which names only the proxy's address). This layout assumes a host that
  runs nothing else of anybody else's.
- The rest of ST-007's ticket (Terraform for a chosen cloud, managed Postgres, a KMS in place of the
  vault key file, a release-feed bucket for ST-113, a CI deployment with manual approval and the cost
  estimate) waits for the cloud choice; on that day, add the cloud's platform addresses in public ranges
  to `PublicNetwork.NotPublicV4` (the ticket's note).

## How this is checked

`deploy/smoke.sh` builds the images and starts the stack on the machine it runs on, with throwaway
secrets and `localhost` under Caddy's own CA, and checks it from outside: the configuration (only the
proxy publishes a port, on IPv4 only; no network has IPv6; the database network is internal; postgres
logs tersely; nobody is root, writable or capable), that nothing answers on IPv6, the database roles
(the API's role cannot write the migration record or create a table, temporary or not), the page's
headers against `web/security-headers.ts` plus HSTS, that `/health` and `/v1` reach the API and
`/swagger` and `/dev/demo-psa` do not, the migration twice, a device activating through the proxy with
an invite (rows written as `screentail_app`), that a client's own `X-Forwarded-For` is ignored while a
second client is counted as its own address rather than the gateway's, the three scripts of section 8
(a backup only its owner can read, never inside the checkout, with older ones removed as asked; the
newest backup restored into a scratch database, matched table by table to the live one and removed; a
dump cut in half refused with the live database untouched; the health check quiet while all is well,
alerting once when the API is stopped and once when it is back, and alerting when no backup is
recent), and that the forwarded-headers switch is refused. CI runs it in the
Backend job whenever `deploy/`, the backend or the page's headers change. The proxy's header snippet is
generated from `web/security-headers.ts` when the image is built (`deploy/web/page-headers.ts`, tested
by `web/src/deployHeaders.test.ts`), so the two cannot drift, and `DeploymentSurfaceTests` holds the
API to mapping nothing outside `/health` and `/v1` in Production.
