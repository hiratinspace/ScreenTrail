#!/bin/sh
# One backup of the deployment's database (ST-007), made to be run by a scheduler on the host:
#
#   ./backup.sh                          # into ~/screentrail-backups
#   ./backup.sh /mnt/backups/screentrail # or another directory, outside this checkout
#
# It runs pg_dump inside the postgres container as the schema's owner and writes one file,
# backup-<UTC time>.dump, readable by its owner only. The dump is written under another name first and
# read back by pg_restore before it takes its place, so a dump that stopped half way is never left
# looking like a backup. Nothing is printed but the file's name and size: no row, no secret.
#
# Settings, all optional:
#   SCREENTRAIL_BACKUP_DIR    where the dumps go when no directory is given (~/screentrail-backups)
#   SCREENTRAIL_BACKUP_KEEP   how many dumps to keep; older ones are removed after a good backup.
#                             0, the default, keeps every dump: how long to keep them is the owner's
#                             choice, and until it is made nothing is removed.
#
# It finds the stack the way `docker compose` does when run from this directory (compose.yaml and .env
# here). A dump holds every tenant's rows, the sealed credentials included: keep copies off the host,
# and apart from the secrets directory (docs/dev/deploy.md, "Backups, restore and the health check").
# restore-check.sh proves a dump can be restored.
set -eu

here=$(cd "$(dirname "$0")" && pwd -P)
repo=$(cd "$here/.." && pwd -P)
dir="${1:-${SCREENTRAIL_BACKUP_DIR:-$HOME/screentrail-backups}}"
keep="${SCREENTRAIL_BACKUP_KEEP:-0}"

die() { echo "backup.sh: $*" >&2; exit 1; }

case "$keep" in
    '' | *[!0-9]*) die "SCREENTRAIL_BACKUP_KEEP must be a whole number, 0 to keep every dump (it is '$keep')." ;;
esac
command -v docker >/dev/null 2>&1 || die "docker was not found."

# The directory as it will be once made, without making it: a dump must never land in the checkout,
# where a careless `git add` or a build context could pick it up.
case "$dir" in
    /*) ;;
    *) dir="$(pwd -P)/$dir" ;;
esac
parent=$dir
while [ ! -d "$parent" ]; do parent=$(dirname "$parent"); done
resolved="$(cd "$parent" && pwd -P)${dir#"$parent"}"
case "$resolved/" in
    "$repo"/*) die "$dir is inside the checkout. Give a directory outside it." ;;
esac

umask 077
mkdir -p "$dir"
chmod 0700 "$dir"
dir=$(cd "$dir" && pwd -P)

cd "$here"
[ -n "$(docker compose ps --quiet postgres 2>/dev/null)" ] \
    || die "the postgres container is not running (docker compose ps). Nothing was written."

stamp=$(date -u +%Y%m%dT%H%M%SZ)
final="$dir/backup-$stamp.dump"
partial="$dir/.backup-$stamp.$$.partial"
[ ! -e "$final" ] || die "$final already exists. Nothing was written."
trap 'rm -f "$partial"' EXIT

# The custom format: compressed, and what pg_restore reads. The database and its owner are named in
# compose.yaml (POSTGRES_DB, POSTGRES_USER).
docker compose exec -T postgres pg_dump --username screentail --format custom screentail > "$partial" \
    || die "pg_dump failed. Nothing was kept."
[ -s "$partial" ] || die "pg_dump wrote nothing. Nothing was kept."
docker compose exec -T postgres pg_restore --list < "$partial" > /dev/null \
    || die "the dump could not be read back. Nothing was kept."

chmod 0600 "$partial"
mv "$partial" "$final"
trap - EXIT
echo "backup written: $final ($(wc -c < "$final" | tr -d ' ') bytes)"

if [ "$keep" -gt 0 ]; then
    removed=0
    # Newest first by the time in the name, which is the script's own and sorts as text.
    for old in $(cd "$dir" && ls -1 | grep -E '^backup-[0-9]{8}T[0-9]{6}Z\.dump$' | sort -r | tail -n +$((keep + 1))); do
        rm -f "$dir/$old"
        removed=$((removed + 1))
    done
    echo "kept the newest $keep, removed $removed older"
fi
