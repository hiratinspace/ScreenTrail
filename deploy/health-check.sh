#!/bin/sh
# Is the deployment up, and is there a recent backup (ST-007)? Made to be run every few minutes by a
# scheduler. It is silent to the outside while all is well, and runs the owner's alert command once
# when something fails, again every so often while it stays failed, and once when it is well again.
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
# Settings:
#   SCREENTRAIL_HEALTH_URL             the address to ask. Without it, https://<SCREENTRAIL_DOMAIN>/health
#                                      from the .env beside this file.
#   SCREENTRAIL_HEALTH_CACERT          a CA file for curl, for a name with a private certificate.
#   SCREENTRAIL_ALERT_COMMAND          a program run with one argument, a one-line message, and with
#                                      SCREENTRAIL_ALERT_STATUS set to "down" or "ok". No provider is
#                                      chosen here: docs/dev/deploy.md shows examples. Without it the
#                                      result is only printed and returned as the exit status.
#   SCREENTRAIL_ALERT_REPEAT_MINUTES   how long before a failure that has not cleared is sent again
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
remote=0
for arg in "$@"; do
    case "$arg" in
        --remote) remote=1 ;;
        *) echo "health-check.sh: unknown option $arg" >&2; exit 2 ;;
    esac
done

url="${SCREENTRAIL_HEALTH_URL:-}"
if [ -z "$url" ] && [ -f "$here/.env" ]; then
    domain=$(sed -n 's/^SCREENTRAIL_DOMAIN=//p' "$here/.env" | head -n 1)
    [ -z "$domain" ] || url="https://$domain/health"
fi
[ -n "$url" ] || { echo "health-check.sh: set SCREENTRAIL_HEALTH_URL (there is no .env beside this file to read the name from)." >&2; exit 2; }
command -v curl >/dev/null 2>&1 || { echo "health-check.sh: curl was not found." >&2; exit 2; }

repeat="${SCREENTRAIL_ALERT_REPEAT_MINUTES:-60}"
max_age="${SCREENTRAIL_BACKUP_MAX_AGE_HOURS:-0}"
for number in "$repeat" "$max_age"; do
    case "$number" in
        '' | *[!0-9]*) echo "health-check.sh: SCREENTRAIL_ALERT_REPEAT_MINUTES and SCREENTRAIL_BACKUP_MAX_AGE_HOURS must be whole numbers." >&2; exit 2 ;;
    esac
done
backup_dir="${SCREENTRAIL_BACKUP_DIR:-$HOME/screentrail-backups}"
state_dir="${SCREENTRAIL_HEALTH_STATE_DIR:-$HOME/.screentrail-health}"

failed=""
note() { echo "$1"; }
bad() { echo "FAIL    $1"; failed="${failed:+$failed; }$1"; }

# 1. The address, as a browser or a device reaches it.
if [ -n "${SCREENTRAIL_HEALTH_CACERT:-}" ]; then
    answer=$(curl --silent --max-time 10 --cacert "$SCREENTRAIL_HEALTH_CACERT" "$url" 2>/dev/null || true)
else
    answer=$(curl --silent --max-time 10 "$url" 2>/dev/null || true)
fi
if [ "$answer" = '{"status":"ok"}' ]; then
    note "ok      the health address answers"
else
    bad "the health address did not answer ok"
fi

# 2. The containers, as Docker sees them.
if [ "$remote" -eq 0 ]; then
    if command -v docker >/dev/null 2>&1; then
        cd "$here"
        for service in postgres api proxy; do
            id=$(docker compose ps --quiet "$service" 2>/dev/null | head -n 1)
            if [ -z "$id" ]; then
                bad "the $service container is not running"
                continue
            fi
            state=$(docker inspect --format '{{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "$id" 2>/dev/null || echo "unknown")
            if [ "$state" = "running healthy" ]; then
                note "ok      the $service container is running and healthy"
            else
                bad "the $service container is $state"
            fi
        done
    else
        bad "docker was not found, so the containers were not checked (use --remote away from the host)"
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

# What was true last time, so an outage is one message and not one every run.
umask 077
mkdir -p "$state_dir"
state_file="$state_dir/status"
previous="ok"
last_sent=0
if [ -f "$state_file" ]; then
    read -r previous last_sent < "$state_file" || true
    case "$last_sent" in '' | *[!0-9]*) last_sent=0 ;; esac
fi
now=$(date +%s)
host=$(hostname 2>/dev/null || echo "this host")

send() {
    # $1 status, $2 message. Returns non-zero when the alert could not be sent.
    [ -n "${SCREENTRAIL_ALERT_COMMAND:-}" ] || return 0
    SCREENTRAIL_ALERT_STATUS="$1" "$SCREENTRAIL_ALERT_COMMAND" "$2"
}

if [ -n "$failed" ]; then
    due=0
    if [ "$previous" != "down" ]; then
        due=1
        message="ScreenTrail on $host is DOWN: $failed"
    elif [ "$repeat" -gt 0 ] && [ $((now - last_sent)) -ge $((repeat * 60)) ]; then
        due=1
        message="ScreenTrail on $host is STILL DOWN: $failed"
    fi
    if [ "$due" -eq 1 ]; then
        if send down "$message"; then
            echo "down $now" > "$state_file"
        else
            # Not recorded as sent, so the next run tries again.
            echo "health-check.sh: the alert command failed; it will be tried again on the next run." >&2
            [ "$previous" = "down" ] || echo "pending 0" > "$state_file"
        fi
    fi
    echo "not healthy: $failed"
    exit 1
fi

if [ "$previous" = "down" ]; then
    if send ok "ScreenTrail on $host is OK again"; then
        echo "ok 0" > "$state_file"
    else
        echo "health-check.sh: the alert command failed; the recovery will be sent on the next run." >&2
    fi
else
    echo "ok 0" > "$state_file"
fi
echo "healthy"
