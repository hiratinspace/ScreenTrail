#!/bin/sh
# Is the deployment up, and is there a recent backup (ST-007)? Made to be run every few minutes by a
# scheduler. It prints one line per check and a verdict on every run, and runs the owner's alert command
# only when there is news: once when something fails, again when what is failing changes, again every so
# often while it stays failed, and once when all is well again.
#
#   SCREENTRAIL_HEALTH_URL=https://admin.example.com/health ./health-check.sh
#   SCREENTRAIL_HEALTH_URL=https://admin.example.com/health ./health-check.sh --remote
#
# What it checks:
#   1. the address answers {"status":"ok"} over HTTPS within ten seconds (the API, through the proxy);
#   2. the postgres, api and proxy containers are running and healthy (skipped with --remote);
#   3. the newest backup is recent enough (only when SCREENTRAIL_BACKUP_MAX_AGE_HOURS is set).
#
# A check on the host cannot report that the host itself is down. Run it a second time from another
# machine with --remote: that needs only this file, sh and curl, and checks the address alone.
#
# One failed run is a message: there is no "twice in a row" rule, so a ten-second blip that a run
# happens to meet is one "down" and, a run later, one "ok".
#
# Settings:
#   SCREENTRAIL_HEALTH_URL             the address to ask. Without it, https://<SCREENTRAIL_DOMAIN>/health
#                                      from the .env beside this file.
#   SCREENTRAIL_HEALTH_CACERT          a CA file for curl, for a name with a private certificate.
#   SCREENTRAIL_ALERT_COMMAND          a program run with one argument, a one-line message, and with
#                                      SCREENTRAIL_ALERT_STATUS set to "down" or "ok". No provider is
#                                      chosen here: docs/dev/deploy.md shows examples. It must exit
#                                      non-zero when the message was not sent, so the next run tries
#                                      again. Without it the result is only printed and returned.
#   SCREENTRAIL_ALERT_REPEAT_MINUTES   how long before a failure that has not changed is sent again
#                                      (60; 0 for never).
#   SCREENTRAIL_BACKUP_DIR             where backup.sh writes (~/screentrail-backups).
#   SCREENTRAIL_BACKUP_MAX_AGE_HOURS   fail when no backup is newer than this. Unset or 0: not checked,
#                                      because how often to back up is the owner's choice.
#   SCREENTRAIL_HEALTH_STATE_DIR       where the last result is remembered (~/.screentrail-health).
#
# The message names which check failed and the host's name, and nothing else: no row, no address of a
# client, no secret (INV-10). Exit status: 0 healthy, 1 not healthy, 2 it could not check.
set -eu

here=$(cd "$(dirname "$0")" && pwd -P)
cannot() { echo "health-check.sh: $*" >&2; exit 2; }

remote=0
for arg in "$@"; do
    case "$arg" in
        --remote) remote=1 ;;
        *) cannot "unknown option $arg" ;;
    esac
done

url="${SCREENTRAIL_HEALTH_URL:-}"
if [ -z "$url" ] && [ -f "$here/.env" ]; then
    domain=$(sed -n 's/^SCREENTRAIL_DOMAIN=//p' "$here/.env" | head -n 1)
    [ -z "$domain" ] || url="https://$domain/health"
fi
[ -n "$url" ] || cannot "set SCREENTRAIL_HEALTH_URL (there is no .env beside this file to read the name from)."
command -v curl >/dev/null 2>&1 || cannot "curl was not found."

repeat="${SCREENTRAIL_ALERT_REPEAT_MINUTES:-60}"
max_age="${SCREENTRAIL_BACKUP_MAX_AGE_HOURS:-0}"
# Whole numbers without a leading zero, which the shell would read as octal.
for number in "$repeat" "$max_age"; do
    case "$number" in
        0) ;;
        '' | *[!0-9]* | 0*) cannot "SCREENTRAIL_ALERT_REPEAT_MINUTES and SCREENTRAIL_BACKUP_MAX_AGE_HOURS must be whole numbers (no leading zero)." ;;
    esac
done

# From wherever it was called: the script moves to its own directory for the container checks.
absolute() {
    case "$1" in
        /*) printf '%s' "$1" ;;
        *) printf '%s/%s' "$(pwd -P)" "$1" ;;
    esac
}
backup_dir=$(absolute "${SCREENTRAIL_BACKUP_DIR:-$HOME/screentrail-backups}")
state_dir=$(absolute "${SCREENTRAIL_HEALTH_STATE_DIR:-$HOME/.screentrail-health}")

# Before anything is checked: a run that cannot remember its result would alert on every run.
umask 077
mkdir -p "$state_dir" 2>/dev/null || cannot "cannot make $state_dir to remember the last result in."
state_file="$state_dir/status"
[ ! -e "$state_file" ] || [ -w "$state_file" ] || cannot "cannot write $state_file."

# A Docker daemon that has hung is one of the things this is here to notice.
limited() {
    if command -v timeout >/dev/null 2>&1; then timeout 20 "$@"; else "$@"; fi
}

failed=""
service_failed=0
note() { echo "$1"; }
bad() { echo "FAIL    $1"; failed="${failed:+$failed; }$1"; }

# 1. The address, as a browser or a device reaches it.
if [ -n "${SCREENTRAIL_HEALTH_CACERT:-}" ]; then
    answer=$(curl --silent --max-time 10 --cacert "$SCREENTRAIL_HEALTH_CACERT" "$url" 2>/dev/null || true)
else
    answer=$(curl --silent --max-time 10 "$url" 2>/dev/null || true)
fi
address_ok=0
if [ "$answer" = '{"status":"ok"}' ]; then
    address_ok=1
    note "ok      the health address answers"
else
    bad "the health address did not answer ok"
    service_failed=1
fi

# 2. The containers, as Docker sees them.
if [ "$remote" -eq 0 ]; then
    if command -v docker >/dev/null 2>&1; then
        cd "$here"
        for service in postgres api proxy; do
            id=$(limited docker compose ps --quiet "$service" 2>/dev/null | head -n 1) || id=""
            if [ -z "$id" ]; then
                bad "the $service container is not running"
                service_failed=1
                continue
            fi
            state=$(limited docker inspect --format '{{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "$id" 2>/dev/null || echo "unknown")
            if [ "$state" = "running healthy" ]; then
                note "ok      the $service container is running and healthy"
            elif [ "$state" = "running starting" ] && [ "$address_ok" -eq 1 ]; then
                # Just restarted (an update does this): Docker has not made its first probe yet, and
                # the address has already answered.
                note "ok      the $service container is running (its first health probe is still to come)"
            else
                bad "the $service container is $state"
                service_failed=1
            fi
        done
    else
        bad "docker was not found, so the containers were not checked (use --remote away from the host, or set PATH for the scheduler)"
        service_failed=1
    fi
fi

# 3. The newest backup.
if [ "$max_age" -gt 0 ]; then
    recent=""
    if [ -d "$backup_dir" ]; then
        recent=$(find "$backup_dir" -name 'backup-*.dump' -type f -mmin "-$((max_age * 60))" 2>/dev/null | head -n 1)
    fi
    if [ -n "$recent" ]; then
        note "ok      a backup newer than $max_age hours exists"
    else
        bad "no backup newer than $max_age hours"
    fi
fi

# What was true last time, so an outage is one message and not one every run. Line one: the state and
# when it was last sent. Line two: what was failing, so a different failure is news.
previous="ok"
last_sent=0
previous_failed=""
if [ -f "$state_file" ]; then
    {
        read -r previous last_sent || true
        IFS= read -r previous_failed || true
    } < "$state_file"
    case "$last_sent" in '' | *[!0-9]*) last_sent=0 ;; esac
fi
now=$(date +%s)
host=$(hostname 2>/dev/null || echo "this host")

send() {
    # $1 status, $2 message. Returns non-zero when the alert could not be sent.
    [ -n "${SCREENTRAIL_ALERT_COMMAND:-}" ] || return 0
    SCREENTRAIL_ALERT_STATUS="$1" "$SCREENTRAIL_ALERT_COMMAND" "$2"
}
remember() { printf '%s %s\n%s\n' "$1" "$2" "$3" > "$state_file"; }

if [ -n "$failed" ]; then
    # Only a stale backup is not an outage, and is not called one.
    if [ "$service_failed" -eq 1 ]; then what="is DOWN"; else what="needs attention"; fi
    due=0
    if [ "$previous" != "down" ]; then
        due=1
        message="ScreenTrail on $host $what: $failed"
    elif [ "$failed" != "$previous_failed" ]; then
        due=1
        message="ScreenTrail on $host $what (changed): $failed"
    elif [ "$repeat" -gt 0 ] && [ $((now - last_sent)) -ge $((repeat * 60)) ]; then
        due=1
        message="ScreenTrail on $host $what (unchanged): $failed"
    fi
    if [ "$due" -eq 1 ]; then
        if send down "$message"; then
            remember down "$now" "$failed"
        else
            # Not recorded as sent, so the next run tries again.
            echo "health-check.sh: the alert command failed; it will be tried again on the next run." >&2
            [ "$previous" = "down" ] || remember pending 0 ""
        fi
    fi
    echo "not healthy: $failed"
    exit 1
fi

if [ "$previous" = "down" ]; then
    if send ok "ScreenTrail on $host is OK again"; then
        remember ok 0 ""
    else
        echo "health-check.sh: the alert command failed; the recovery will be sent on the next run." >&2
    fi
else
    remember ok 0 ""
fi
echo "healthy"
