#!/usr/bin/env bash
# The deployment, end to end, on this machine (ST-007). Builds the images, starts PostgreSQL, the API
# and the proxy from deploy/compose.yaml with throwaway secrets and the name `localhost` (Caddy's own
# CA), migrates, and checks from outside what a browser and a device would see:
#
#   - the configuration: only the proxy publishes a port, the database network has no way out, every
#     container is non-root, read-only, without capabilities, and ASPNETCORE_FORWARDEDHEADERS_ENABLED
#     is set nowhere;
#   - the page is served with exactly the headers in web/security-headers.ts, plus HSTS;
#   - /health and /v1 reach the API, and nothing else does: /swagger and /dev/demo-psa are the page's
#     404, not the API's;
#   - the migration step is explicit and runs twice cleanly; a device activates through the proxy with
#     an invite, which writes rows as the API's own database role, and its token works;
#   - X-Forwarded-For is the proxy's and only the proxy's: a client cannot choose its rate-limit
#     partition, and a second client is counted apart from the first;
#   - the kit beside it: backup.sh writes a dump only its owner can read and keeps as many as asked;
#     restore-check.sh restores the newest into a scratch database, compares it with the live one and
#     removes it, and fails on a damaged dump without touching the live database; health-check.sh is
#     quiet while all is well, alerts once when the API stops and once when it is back, and alerts
#     when no backup is recent;
#   - the API refuses to start with ASPNETCORE_FORWARDEDHEADERS_ENABLED on.
#
# CI runs it in the Backend job. It needs Docker with compose, python3, curl, and ports 80 and 443 free
# (SMOKE_HTTP_PORT and SMOKE_HTTPS_PORT move them). Everything it made is removed when it ends.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/.." && pwd)
scratch=$(mktemp -d "${TMPDIR:-/tmp}/screentrail-smoke.XXXXXX")
project="screentrail-smoke-$$"
http_port="${SMOKE_HTTP_PORT:-80}"
https_port="${SMOKE_HTTPS_PORT:-443}"
origin="https://localhost:$https_port"
[ "$https_port" = 443 ] && origin="https://localhost"
curl_image="curlimages/curl:8.23.0@sha256:3fb7e13e5d179a845c97d78204f3f1064d1907037f26a3ebf91710571151fd93"

compose() { docker compose -p "$project" -f "$here/compose.yaml" --env-file "$scratch/compose.env" "$@"; }
fail() { echo "::error::deploy smoke: $*" >&2; exit 1; }
pass() { echo "ok      $*"; }

# with_timeout SECONDS COMMAND...: `timeout`, or the same thing in Python where there is none (some Macs).
# The exit status is timeout's: the command's own, 128 plus the signal that ended it, 124 when the limit
# did, 126 or 127 when it could not be started. The command gets a session of its own, so whatever it
# started is stopped with it, and is killed if it is still there ten seconds after being asked to stop.
with_timeout() {
    if command -v timeout >/dev/null 2>&1; then timeout "$@"; else python3 -I -c "$timeout_py" "$@"; fi
}
timeout_py='
import os, signal, subprocess, sys

def send(number):
    try:
        os.killpg(child.pid, number)
    except (ProcessLookupError, PermissionError):
        pass  # Nothing is left in the group, or only what has already ended.

def stop(number, status):
    send(number)
    try:
        child.wait(10)
    except subprocess.TimeoutExpired:
        status = 128 + signal.SIGKILL
    send(signal.SIGKILL)
    child.wait()
    sys.exit(status)

try:
    child = subprocess.Popen(sys.argv[2:], start_new_session=True)
except OSError as error:
    print(f"with_timeout: {error}", file=sys.stderr)
    sys.exit(127 if isinstance(error, FileNotFoundError) else 126)
for caught in (signal.SIGHUP, signal.SIGINT, signal.SIGTERM):
    signal.signal(caught, lambda number, frame: stop(number, 128 + number))
try:
    status = child.wait(float(sys.argv[1]))
except subprocess.TimeoutExpired:
    stop(signal.SIGTERM, 124)
sys.exit(status if status >= 0 else 128 - status)
'

cleanup() {
    local status=$?
    if [ "$status" -ne 0 ] && [ -f "$scratch/compose.env" ]; then
        compose ps -a || true
        compose logs --no-color --tail 60 || true
    fi
    if [ -f "$scratch/compose.env" ]; then
        compose --profile tools down --volumes --remove-orphans >/dev/null 2>&1 || true
    fi
    rm -rf "$scratch"
    exit "$status"
}
trap cleanup EXIT

# --- The configuration, from the examples the owner copies ------------------------------------------

if grep -Eq '^[[:space:]]*(Jwt__SigningKey|Vault__|Summarization__ApiKey|Summarization__FallbackApiKey|ConnectionStrings__|ASPNETCORE_FORWARDEDHEADERS_ENABLED|ForwardedHeaders__|Admin__GoogleClientId)[[:space:]]*=' "$here/api.env.example"; then
    fail "api.env.example sets a secret, the forwarded-headers switch, or a key compose.yaml owns."
fi
pass "the examples hold no secret"

"$here/make-secrets.sh" "$scratch/secrets" >/dev/null
cp "$here/api.env.example" "$scratch/api.env"
sed -e "s|^SCREENTRAIL_DOMAIN=.*|SCREENTRAIL_DOMAIN=localhost|" \
    -e "s|^ADMIN_GOOGLE_CLIENT_ID=.*|ADMIN_GOOGLE_CLIENT_ID=smoke-test-placeholder.apps.googleusercontent.com|" \
    -e "s|^SCREENTRAIL_HTTP_PORT=.*|SCREENTRAIL_HTTP_PORT=$http_port|" \
    -e "s|^SCREENTRAIL_HTTPS_PORT=.*|SCREENTRAIL_HTTPS_PORT=$https_port|" \
    -e "s|^SCREENTRAIL_SECRETS_DIR=.*|SCREENTRAIL_SECRETS_DIR=$scratch/secrets|" \
    -e "s|^SCREENTRAIL_API_ENV=.*|SCREENTRAIL_API_ENV=$scratch/api.env|" \
    "$here/env.example" > "$scratch/compose.env"

compose config --quiet
compose config --format json > "$scratch/config.json"
python3 -I - "$scratch/config.json" <<'EOF'
import json, sys
config = json.load(open(sys.argv[1]))
bad = []
services = config["services"]
for name, service in services.items():
    if name != "proxy" and service.get("ports"):
        bad.append(f"{name} publishes a port; only the proxy may")
    if not service.get("read_only"):
        bad.append(f"{name} has a writable root filesystem")
    if service.get("cap_drop") != ["ALL"] or service.get("cap_add"):
        bad.append(f"{name} keeps a capability")
    if "no-new-privileges:true" not in service.get("security_opt", []):
        bad.append(f"{name} can gain privileges")
    if service.get("privileged") or service.get("network_mode") == "host" or service.get("pid") == "host":
        bad.append(f"{name} shares the host's privileges or namespaces")
    if str(service.get("user", "")).split(":")[0] in ("0", "root"):
        bad.append(f"{name} runs as root")
    if any(k.upper() == "ASPNETCORE_FORWARDEDHEADERS_ENABLED" for k in (service.get("environment") or {})):
        bad.append(f"{name} sets ASPNETCORE_FORWARDEDHEADERS_ENABLED")
if set(services["postgres"].get("networks", {})) != {"data"}:
    bad.append("postgres is on a network other than data")
if not config["networks"]["data"].get("internal"):
    bad.append("the data network has a way out")
if [p.get("target") for p in services["proxy"].get("ports", [])] != [80, 443, 443]:
    bad.append("the proxy publishes something other than 80 and 443")
# IPv6 would reach Caddy from the edge network's gateway, and every IPv6 client would share that one
# address's rate-limit count: published on IPv4 only, and no network with IPv6.
for port in services["proxy"].get("ports", []):
    if port.get("host_ip") != "0.0.0.0":
        bad.append(f"the proxy's port {port.get('target')} is published on {port.get('host_ip') or 'every address'}, not IPv4 only")
for name, network in config["networks"].items():
    if network.get("enable_ipv6") is not False:
        bad.append(f"the {name} network does not say enable_ipv6: false")
# INV-10: a unique violation's DETAIL quotes the value (an address, a company's name).
if "log_error_verbosity=terse" not in (services["postgres"].get("command") or []):
    bad.append("postgres logs errors with their DETAIL lines")
print("\n".join(bad) if bad else "")
sys.exit(1 if bad else 0)
EOF
pass "only the proxy publishes a port, on IPv4 only; postgres is internal and terse; no service is root, writable or capable"

# --- Build, migrate, start ---------------------------------------------------------------------------

compose build --quiet
compose up --detach --wait --wait-timeout 120 postgres

first=$(compose --profile tools run --rm -T migrate)
second=$(compose --profile tools run --rm -T migrate)
echo "$first" | grep -q "^migrations: applied " || fail "the first migrate applied nothing: $first"
[ "$second" = "migrations: the database is up to date" ] || fail "the second migrate was not a no-op: $second"
pass "migrate applies the schema once and then has nothing to do"

compose up --detach --wait --wait-timeout 180
pass "api and proxy are healthy"

# The running containers as Docker describes them, read as JSON rather than from `docker compose port`
# or `ps` text: Compose 5 prints "invalid IP:0" and exits 0 for a port that is not published, where
# Compose 2 printed nothing and failed.
ids=$(compose ps --quiet)
[ -n "$ids" ] || fail "compose ps listed no running container"
# shellcheck disable=SC2086 # one argument per container id
docker inspect $ids > "$scratch/containers.json"
python3 -I - "$scratch/containers.json" <<'EOF' || fail "a running container breaks the configuration (listed above)"
import json, sys
containers = json.load(open(sys.argv[1]))
bad = []
seen = set()
for c in containers:
    name = c["Name"].lstrip("/")
    service = (c["Config"].get("Labels") or {}).get("com.docker.compose.service", name)
    seen.add(service)
    if str(c["Config"].get("User") or "").split(":")[0] in ("", "0", "root"):
        bad.append(f"{name} runs as root")
    if c["HostConfig"].get("ReadonlyRootfs") is not True:
        bad.append(f"{name} has a writable root filesystem")
    # A binding asked for (HostConfig) and one Docker made (NetworkSettings); an exposed port that is
    # not published is null or an empty list in both.
    bindings = {}
    for source in (c["HostConfig"].get("PortBindings") or {}, c["NetworkSettings"].get("Ports") or {}):
        for port, hosts in source.items():
            bindings.setdefault(port, []).extend(hosts or [])
    for port, hosts in sorted(bindings.items()):
        if not hosts:
            continue
        if service != "proxy":
            bad.append(f"{service} is published on the host: {port} -> {hosts}")
        elif any(h.get("HostIp") != "0.0.0.0" for h in hosts):
            bad.append(f"the proxy's {port} is bound beyond IPv4: {hosts}")
for service in ("postgres", "api", "proxy"):
    if service not in seen:
        bad.append(f"no running {service} container to check")
print("\n".join(bad) if bad else "")
sys.exit(1 if bad else 0)
EOF
pass "every running container is non-root with a read-only root filesystem"
pass "postgres and the api have no port on the host; the proxy's ports are bound on IPv4 only"

# Asked as a browser would, so a listener there would answer: plain HTTP, and HTTPS with the name in
# SNI (without it Caddy picks no certificate and the handshake would fail whether or not it listens).
# Any HTTP status means something listened; 000 means no connection.
v6_http=$(curl --silent --output /dev/null --write-out '%{http_code}' --max-time 5 --globoff "http://[::1]:$http_port/" 2>/dev/null || true)
v6_https=$(curl --silent --output /dev/null --write-out '%{http_code}' --max-time 5 --insecure \
    --resolve "localhost:$https_port:[::1]" "https://localhost:$https_port/" 2>/dev/null || true)
if [ "${v6_http:-000}" != 000 ] || [ "${v6_https:-000}" != 000 ]; then
    fail "the proxy answers on IPv6 (http $v6_http, https $v6_https), where every client would look like the edge network's gateway"
fi
pass "the proxy does not answer on IPv6"

# The database as each role sees it. The API's role reads and writes rows and does nothing else: no
# table, no temporary table, no large object, no write to the record of which migrations ran, and no
# connection to the server's other databases.
psql_as() { compose exec -T postgres psql --no-psqlrc --quiet --tuples-only --no-align -v ON_ERROR_STOP=1 --username "$1" --dbname "${3:-screentail}" --command "$2" 2>&1; }
[ "$(psql_as screentail 'SHOW log_error_verbosity')" = terse ] || fail "postgres is not logging tersely"
psql_as screentail_app 'SELECT count(*) FROM "__EFMigrationsHistory"' | grep -Eq '^[1-9][0-9]*$' \
    || fail "the API's role cannot read the migration history (the control for the refusals below)"
for statement in \
    "INSERT INTO \"__EFMigrationsHistory\" VALUES ('99999999999999_Forged', '0')" \
    "UPDATE \"__EFMigrationsHistory\" SET \"ProductVersion\" = '0'" \
    "DELETE FROM \"__EFMigrationsHistory\"" \
    "CREATE TABLE forged (id int)" \
    "CREATE TEMPORARY TABLE forged (id int)" \
    "SELECT lo_create(0)" \
    "SELECT lo_creat(-1)" \
    "SELECT lo_from_bytea(0, '\\x00')"; do
    answer=$(psql_as screentail_app "$statement") && fail "the API's role was allowed: $statement"
    echo "$answer" | grep -q "permission denied" || fail "the API's role was refused for another reason: $answer"
done
for other_db in postgres template1; do
    answer=$(psql_as screentail_app "SELECT 1" "$other_db") && fail "the API's role could connect to the $other_db database"
    echo "$answer" | grep -q "permission denied for database" || fail "the API's role was kept out of $other_db for another reason: $answer"
done
pass "postgres logs tersely; the API's role cannot write the migration history, create a table, a temporary one or a large object, or connect to another database"

# Caddy's own CA for `localhost`, made as it starts, so the checks below verify the chain rather than
# skipping it.
for _ in $(seq 1 30); do
    compose cp proxy:/data/caddy/pki/authorities/local/root.crt "$scratch/root.crt" >/dev/null 2>&1 && break
    sleep 1
done
[ -s "$scratch/root.crt" ] || fail "Caddy made no local CA for localhost"
# A certificate, not a secret: readable by the client container below, which runs as its own user.
chmod 0644 "$scratch/root.crt"
fetch() { curl --silent --show-error --cacert "$scratch/root.crt" --max-time 20 "$@"; }
for _ in $(seq 1 30); do
    fetch --output /dev/null "$origin/health" 2>/dev/null && break
    sleep 1
done

# --- The page and its headers ------------------------------------------------------------------------

node_image=$(sed -n 's/^FROM \(node:[^ ]*\) AS build$/\1/p' "$here/web/Dockerfile")
[ -n "$node_image" ] || fail "could not read the node image from deploy/web/Dockerfile"
docker run --rm --network none --read-only -v "$repo/web/security-headers.ts:/repo/web/security-headers.ts:ro" \
    -v "$repo/deploy/web/page-headers.ts:/repo/deploy/web/page-headers.ts:ro" "$node_image" \
    node /repo/deploy/web/page-headers.ts --json > "$scratch/expected.json"

fetch --dump-header "$scratch/page.headers" --output "$scratch/page.html" "$origin/"
fetch --dump-header "$scratch/health.headers" --output "$scratch/health.json" "$origin/health"
for path in /dev/demo-psa/ /swagger/v1/swagger.json /no/such/page; do
    fetch --dump-header "$scratch/404$(echo "$path" | tr '/.' '__').headers" --output /dev/null "$origin$path"
done
asset=$(sed -n 's/.*src="\(\/assets\/[^"]*\.js\)".*/\1/p' "$scratch/page.html" | head -n 1)
[ -n "$asset" ] || fail "the page names no script under /assets"
fetch --dump-header "$scratch/asset.headers" --output /dev/null "$origin$asset"
curl --silent --output /dev/null --dump-header "$scratch/redirect.headers" --max-time 20 "http://localhost:$http_port/"

python3 -I - "$scratch" <<'EOF'
import glob, json, os, sys
scratch = sys.argv[1]
expected = json.load(open(os.path.join(scratch, "expected.json")))
api_csp = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'"
hsts = "max-age=31536000"

def read(name):
    lines = open(os.path.join(scratch, name), encoding="latin-1").read().splitlines()
    status = int(lines[0].split()[1])
    headers = {}
    for line in lines[1:]:
        if ":" in line:
            key, value = line.split(":", 1)
            headers.setdefault(key.strip().lower(), []).append(value.strip())
    return status, headers

bad = []
def page_headers(name, headers):
    for key, value in expected.items():
        if headers.get(key.lower()) != [value]:
            bad.append(f"{name}: {key} is {headers.get(key.lower())}, expected exactly [{value!r}]")
    if headers.get("strict-transport-security") != [hsts]:
        bad.append(f"{name}: HSTS is {headers.get('strict-transport-security')}")
    if "server" in headers:
        bad.append(f"{name}: names its server")

status, page = read("page.headers")
if status != 200: bad.append(f"/: {status}")
page_headers("/", page)
if page.get("cache-control") != ["no-cache"]: bad.append(f"/: Cache-Control {page.get('cache-control')}")
if '<div id="root">' not in open(os.path.join(scratch, "page.html")).read(): bad.append("/: not the admin page")

status, asset = read("asset.headers")
if status != 200: bad.append(f"asset: {status}")
page_headers("asset", asset)
if asset.get("cache-control") != ["public, max-age=31536000, immutable"]: bad.append(f"asset: Cache-Control {asset.get('cache-control')}")

status, health = read("health.headers")
if status != 200 or json.load(open(os.path.join(scratch, "health.json"))) != {"status": "ok"}:
    bad.append(f"/health: {status}, not the API's answer")
if health.get("content-security-policy") != [api_csp]: bad.append(f"/health: CSP {health.get('content-security-policy')}, not the API's")
if health.get("strict-transport-security") != [hsts]: bad.append(f"/health: HSTS {health.get('strict-transport-security')}")
if "server" in health: bad.append("/health: names its server")

# Answered by the proxy (the page's CSP), never by the API (its closed one).
for name in sorted(glob.glob(os.path.join(scratch, "404*.headers"))):
    name = os.path.basename(name)
    status, headers = read(name)
    if status != 404: bad.append(f"{name}: {status}")
    page_headers(name, headers)

status, redirect = read("redirect.headers")
if status not in (301, 308) or not redirect.get("location", [""])[0].startswith("https://localhost"):
    bad.append(f"http: {status} {redirect.get('location')}, not a redirect to https")

print("\n".join(bad))
sys.exit(1 if bad else 0)
EOF
pass "the page, its assets and its 404s carry exactly web/security-headers.ts and HSTS; /health is the API's; http redirects"

# --- A device, through the proxy, with the API's own database role ----------------------------------

invite=$(compose run --rm -T api --invite new:Smoke:2 smoke@example.com)
code=$(echo "$invite" | sed -n 's/^code[[:space:]]*\([^[:space:]]*\)$/\1/p')
[ -n "$code" ] || fail "--invite printed no code"
activated=$(fetch --fail-with-body -X POST -H 'Content-Type: application/json' \
    --data "{\"code\":\"$code\",\"deviceName\":\"smoke\"}" "$origin/v1/devices/activate")
token=$(printf '%s' "$activated" | python3 -I -c 'import json,sys; print(json.load(sys.stdin)["accessToken"])')
me=$(fetch --fail-with-body -H "Authorization: Bearer $token" "$origin/v1/me")
printf '%s' "$me" | python3 -I -c 'import json,sys; json.load(sys.stdin)' || fail "/v1/me did not answer JSON"
unset code token activated invite
pass "an invite issued with --invite activates a device through the proxy, and its token reads /v1/me"

# --- Whose address the API counts -------------------------------------------------------------------

# From this machine, every call naming a different X-Forwarded-For: the proxy sets that header itself,
# so they all count as this machine and the nonce's own limit is hit. That limit is RateLimit__PermitLimit,
# as the API is given it, times AnonymousRateLimit.NonceMultiple in the backend: both read here, not
# written, and ten calls more are sent (DeploySmokeTests checks the script still reads them this way).
permits=$(sed -nE 's/^RateLimit__PermitLimit=([0-9]+)$/\1/p' "$scratch/api.env")
multiple=$(sed -nE 's/^ *public const int NonceMultiple = ([0-9]+);$/\1/p' "$repo/backend/src/ScreenTrail.Api/Auth/AnonymousRateLimit.cs")
echo "$permits" | grep -Eqx '[0-9]+' && echo "$multiple" | grep -Eqx '[0-9]+' \
    || fail "could not read the nonce's limit (RateLimit__PermitLimit '$permits', NonceMultiple '$multiple')"
calls=$(( permits * multiple + 10 ))
limited=""
for i in $(seq 1 "$calls"); do
    status=$(fetch --output /dev/null --write-out '%{http_code}' -X POST -H "X-Forwarded-For: 198.51.100.$i" "$origin/v1/admin/session/nonce")
    if [ "$status" = 429 ]; then limited=$i; break; fi
    [ "$status" = 200 ] || fail "the sign-in nonce answered $status"
done
[ -n "$limited" ] || fail "$calls calls naming $calls forwarded addresses were never limited: the client chose its partition"
pass "a client's own X-Forwarded-For is not believed (limited at call $limited)"

# Another client, from another address on the edge network: counted apart, which it is only if the API
# reads the proxy's X-Forwarded-For. With the proxy unlisted, both would be the proxy and share a count.
# The calls above came from this machine through Docker's port forwarding, so they arrived from the edge
# network's gateway and used up the gateway's count: this one is answered only if the API counts it as
# the container's own address, not the gateway's (what every IPv6 client would look like, were IPv6
# published).
proxy_ip=$(sed -n 's/^SCREENTRAIL_PROXY_IP=//p' "$scratch/compose.env")
other=$(docker run --rm --network "${project}_edge" --read-only --cap-drop ALL --security-opt no-new-privileges:true \
    -v "$scratch/root.crt:/root.crt:ro" "$curl_image" \
    --silent --show-error --output /dev/null --write-out '%{http_code}' --cacert /root.crt --max-time 20 \
    --resolve "localhost:443:$proxy_ip" -X POST https://localhost/v1/admin/session/nonce) \
    || fail "the second client could not reach the proxy (curl exit $?)"
[ "$other" = 200 ] || fail "a second client was answered $other: the API is not reading the listed proxy's X-Forwarded-For"
pass "a second client is counted as its own address, apart from the first and from the gateway"

# --- Backups, a restore that is checked, and the health check's alert --------------------------------

# The three scripts as the owner's scheduler would run them: from deploy/, finding the stack through
# Compose's own variables (on a host that is deploy/.env and the default project name).
kit() {
    COMPOSE_PROJECT_NAME="$project" COMPOSE_FILE="$here/compose.yaml" COMPOSE_ENV_FILES="$scratch/compose.env" "$@"
}
count_rows() { psql_as screentail "SELECT count(*) FROM $1"; }
devices_before=$(count_rows devices)
[ "$devices_before" = 1 ] || fail "expected the one device activated above, found '$devices_before'"

kit "$here/backup.sh" "$scratch/backups" > "$scratch/backup.out" 2>&1 || fail "backup.sh failed: $(cat "$scratch/backup.out")"
first_backup=$(ls "$scratch/backups"/backup-*.dump)
[ -s "$first_backup" ] || fail "backup.sh wrote no dump"
python3 -I - "$scratch/backups" "$first_backup" <<'EOF' || fail "a backup or its directory is readable by others"
import os, stat, sys
directory, dump = sys.argv[1], sys.argv[2]
bad = []
if stat.S_IMODE(os.stat(directory).st_mode) != 0o700: bad.append(f"{directory} is not 0700")
if stat.S_IMODE(os.stat(dump).st_mode) != 0o600: bad.append(f"{dump} is not 0600")
left = [n for n in os.listdir(directory) if not (n.startswith("backup-") and n.endswith(".dump"))]
if left: bad.append(f"left beside the dump: {left}")
print("\n".join(bad))
sys.exit(1 if bad else 0)
EOF
if kit "$here/backup.sh" "$here/backups-in-the-checkout" > "$scratch/backup.out" 2>&1; then
    rm -rf "$here/backups-in-the-checkout"
    fail "backup.sh wrote a dump inside the checkout"
fi
[ ! -e "$here/backups-in-the-checkout" ] || fail "backup.sh made a directory inside the checkout before refusing"
sleep 1
SCREENTRAIL_BACKUP_KEEP=1 kit "$here/backup.sh" "$scratch/backups" > "$scratch/backup.out" 2>&1 \
    || fail "the second backup failed: $(cat "$scratch/backup.out")"
# shellcheck disable=SC2012 # the names are the script's own: backup-<UTC time>.dump
[ "$(ls "$scratch/backups" | wc -l | tr -d ' ')" = 1 ] || fail "SCREENTRAIL_BACKUP_KEEP=1 left more than one dump"
[ ! -e "$first_backup" ] || fail "SCREENTRAIL_BACKUP_KEEP=1 kept the older dump and removed the newer"
# A directory that was already there is somebody else's: its mode is left alone, the dump is still 0600.
mkdir "$scratch/shared"
chmod 0755 "$scratch/shared"
kit "$here/backup.sh" "$scratch/shared" > "$scratch/backup.out" 2>&1 || fail "backup.sh failed in an existing directory: $(cat "$scratch/backup.out")"
python3 -I - "$scratch/shared" <<'EOF' || fail "backup.sh changed a directory it did not make, or left a dump readable"
import os, stat, sys
directory = sys.argv[1]
bad = []
if stat.S_IMODE(os.stat(directory).st_mode) != 0o755: bad.append(f"{directory} is no longer 0755")
for name in os.listdir(directory):
    if stat.S_IMODE(os.stat(os.path.join(directory, name)).st_mode) != 0o600: bad.append(f"{name} is not 0600")
print("\n".join(bad))
sys.exit(1 if bad else 0)
EOF
# One that others can write to is refused: they could plant or swap a dump there.
mkdir "$scratch/open"
chmod 0777 "$scratch/open"
if kit "$here/backup.sh" "$scratch/open" > "$scratch/backup.out" 2>&1; then
    fail "backup.sh wrote into a directory that others can write to"
fi
# shellcheck disable=SC2012 # counting, not parsing
[ "$(ls -A "$scratch/open" | wc -l | tr -d ' ')" = 0 ] || fail "backup.sh left a file in a directory it refused"
# A dump named for a later time (a clock that was ahead): tonight's dump is never the one removed.
mkdir "$scratch/clock"
: > "$scratch/clock/backup-29991231T000000Z.dump"
SCREENTRAIL_BACKUP_KEEP=1 kit "$here/backup.sh" "$scratch/clock" > "$scratch/backup.out" 2>&1 \
    || fail "backup.sh failed beside a later-named dump: $(cat "$scratch/backup.out")"
# shellcheck disable=SC2012 # the names are the script's own
[ "$(ls "$scratch/clock" | grep -vc '^backup-2999')" = 1 ] || fail "backup.sh removed the dump it had just written: $(cat "$scratch/backup.out")"
grep -qi 'warning' "$scratch/backup.out" || fail "backup.sh did not warn about a dump named for a later time"
pass "backup.sh writes a dump only its owner can read, never inside the checkout, leaves an existing directory's mode alone, keeps as many as asked, and never removes the dump it has just written"

kit "$here/restore-check.sh" --compare-live "$scratch/backups" > "$scratch/restore.out" 2>&1 \
    || fail "restore-check.sh failed on a fresh backup: $(cat "$scratch/restore.out")"
grep -Eq '^rows +devices +1( |$)' "$scratch/restore.out" \
    || fail "restore-check.sh did not count the device in the restored copy: $(cat "$scratch/restore.out")"
grep -q '^restore check passed' "$scratch/restore.out" || fail "restore-check.sh did not say it passed"
(cd "$scratch" && kit "$here/restore-check.sh" backups > "$scratch/restore-relative.out" 2>&1) \
    || fail "restore-check.sh failed with a relative path from another directory: $(cat "$scratch/restore-relative.out")"
scratch_dbs() { psql_as screentail "SELECT count(*) FROM pg_database WHERE datname LIKE '%restore_check%'"; }
[ "$(scratch_dbs)" = 0 ] || fail "restore-check.sh left its scratch database behind"

# A dump cut in half: refused, the scratch database removed, the live database as it was.
mkdir "$scratch/damaged"
newest_backup=$(ls "$scratch/backups"/backup-*.dump)
backup_bytes=$(wc -c < "$newest_backup")
head -c $(( backup_bytes / 2 )) "$newest_backup" > "$scratch/damaged/backup-damaged.dump"
if kit "$here/restore-check.sh" "$scratch/damaged" > "$scratch/restore.out" 2>&1; then
    fail "restore-check.sh passed a dump cut in half"
fi
[ "$(scratch_dbs)" = 0 ] || fail "restore-check.sh left its scratch database behind after a failed restore"
[ "$(count_rows devices)" = "$devices_before" ] || fail "restore-check.sh changed the live database"
if kit "$here/restore-check.sh" "$scratch/no-such-directory" > "$scratch/restore.out" 2>&1; then
    fail "restore-check.sh passed with no backup to restore"
fi
pass "restore-check.sh restores the newest backup into a scratch database, matches it to the live one, removes it, and fails on a damaged or missing dump"

# The health check, with a stand-in for the owner's alert command that records what it was told.
cat > "$scratch/alert.sh" <<'EOF'
#!/bin/sh
printf '%s %s\n' "$SCREENTRAIL_ALERT_STATUS" "$1" >> "$(dirname "$0")/alerts.log"
EOF
chmod 0755 "$scratch/alert.sh"
: > "$scratch/alerts.log"
health_backups="$scratch/backups"
health() {
    SCREENTRAIL_HEALTH_URL="$origin/health" SCREENTRAIL_HEALTH_CACERT="$scratch/root.crt" \
    SCREENTRAIL_HEALTH_STATE_DIR="$scratch/health-state" SCREENTRAIL_ALERT_COMMAND="$scratch/alert.sh" \
    SCREENTRAIL_BACKUP_DIR="$health_backups" SCREENTRAIL_BACKUP_MAX_AGE_HOURS=1 \
        kit "$here/health-check.sh" > "$scratch/health.out" 2>&1
}
alerts() { wc -l < "$scratch/alerts.log" | tr -d ' '; }
health || fail "health-check.sh failed on a healthy stack: $(cat "$scratch/health.out")"
[ "$(alerts)" = 0 ] || fail "health-check.sh alerted on a healthy stack: $(cat "$scratch/alerts.log")"

compose stop api >/dev/null 2>&1
if health; then fail "health-check.sh passed with the API stopped"; fi
[ "$(alerts)" = 1 ] || fail "health-check.sh sent $(alerts) alerts when the API stopped, not one"
grep -q '^down ' "$scratch/alerts.log" || fail "the alert did not say down: $(cat "$scratch/alerts.log")"
if health; then fail "health-check.sh passed with the API still stopped"; fi
[ "$(alerts)" = 1 ] || fail "health-check.sh alerted again a moment later, for the same outage"
# A second thing failing during the outage is news, and is sent at once.
mkdir "$scratch/no-backups"
health_backups="$scratch/no-backups"
if health; then fail "health-check.sh passed with the API stopped and no backup"; fi
[ "$(alerts)" = 2 ] || fail "health-check.sh did not report a second failure during an outage"
tail -n 1 "$scratch/alerts.log" | grep -qi 'backup' || fail "the second alert did not name the backup: $(cat "$scratch/alerts.log")"
health_backups="$scratch/backups"
if health; then fail "health-check.sh passed with the API still stopped"; fi
[ "$(alerts)" = 3 ] || fail "health-check.sh did not report that one of two failures had cleared"
compose up --detach --wait --wait-timeout 180 >/dev/null 2>&1
for _ in $(seq 1 30); do
    fetch --output /dev/null "$origin/health" 2>/dev/null && break
    sleep 1
done
health || fail "health-check.sh failed after the API came back: $(cat "$scratch/health.out")"
[ "$(alerts)" = 4 ] || fail "health-check.sh did not say the API was back"
tail -n 1 "$scratch/alerts.log" | grep -q '^ok ' || fail "the recovery alert did not say ok: $(cat "$scratch/alerts.log")"

health_backups="$scratch/no-backups"
if health; then fail "health-check.sh passed with no backup at all"; fi
[ "$(alerts)" = 5 ] || fail "health-check.sh did not alert for a missing backup"
tail -n 1 "$scratch/alerts.log" | grep -qi 'backup' || fail "the alert did not name the backup: $(cat "$scratch/alerts.log")"
tail -n 1 "$scratch/alerts.log" | grep -q ' is DOWN' && fail "a stale backup alone was announced as the service being down"
# A state directory that cannot be made is "could not check" (2), never "not healthy" (1).
: > "$scratch/not-a-directory"
status=0
SCREENTRAIL_HEALTH_URL="$origin/health" SCREENTRAIL_HEALTH_CACERT="$scratch/root.crt" \
    SCREENTRAIL_HEALTH_STATE_DIR="$scratch/not-a-directory/state" kit "$here/health-check.sh" > "$scratch/health.out" 2>&1 || status=$?
[ "$status" = 2 ] || fail "health-check.sh exited $status, not 2, when it could not keep its state"
pass "health-check.sh is quiet while healthy, alerts once when the API stops, again when a second thing fails or one clears, once when it is back, and alerts when no backup is recent"

# --- The switch ADR-0009 says to leave unset -------------------------------------------------------

if refused=$(with_timeout 90 docker compose -p "$project" -f "$here/compose.yaml" --env-file "$scratch/compose.env" \
        run --rm -T --no-deps -e ASPNETCORE_FORWARDEDHEADERS_ENABLED=true api 2>&1); then
    fail "the API started with ASPNETCORE_FORWARDEDHEADERS_ENABLED and a proxy listed"
fi
echo "$refused" | grep -q "ASPNETCORE_FORWARDEDHEADERS_ENABLED is on" || fail "the API stopped, but not for the forwarded-headers switch"
pass "the API refuses to start with ASPNETCORE_FORWARDEDHEADERS_ENABLED on"

echo "deploy smoke: every check passed"
