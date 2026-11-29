#!/bin/sh
# One backup of the deployment's database (ST-007), made to be run by a scheduler on the host:
#
#   ./backup.sh                          # into ~/screentrail-backups
#   ./backup.sh /mnt/backups/screentrail # or another directory, outside this checkout
#
# It runs pg_dump inside the postgres container as the schema's owner and writes one file,
# backup-<UTC time>.dump, readable by its owner only. The dump is written under another name first and
# read back from end to end by pg_restore before it takes its place, so a dump that stopped half way is
# never left looking like a backup. Nothing is printed but the file's name and size: no row, no secret.
#
# Settings, all optional:
#   SCREENTRAIL_BACKUP_DIR    where the dumps go when no directory is given (~/screentrail-backups)
#   SCREENTRAIL_BACKUP_KEEP   how many dumps to keep; older ones are removed after a good backup.
#                             0, the default, keeps every dump: how long to keep them is the owner's
#                             choice, and until it is made nothing is removed.
#
# A directory the script makes is 0700. One that already exists keeps its mode, and is refused when
# its group or everyone can write to it: whoever can write there could plant or swap a dump. The dump
# is 0600 either way. It finds the stack the way `docker compose` does when run from this
# directory (compose.yaml and .env here). A dump holds every tenant's rows, the sealed credentials
# included: keep copies off the host, and apart from the secrets directory (docs/dev/deploy.md,
# "Backups, restore and the health check"). restore-check.sh proves a dump can be restored.
set -eu

here=$(cd "$(dirname "$0")" && pwd -P)
repo=$(cd "$here/.." && pwd -P)
dir="${1:-${SCREENTRAIL_BACKUP_DIR:-$HOME/screentrail-backups}}"
keep="${SCREENTRAIL_BACKUP_KEEP:-0}"

die() { echo "backup.sh: $*" >&2; exit 1; }

# A whole number without a leading zero, which the shell would read as octal.
case "$keep" in
    0) ;;
    '' | *[!0-9]* | 0*) die "SCREENTRAIL_BACKUP_KEEP must be a whole number, 0 to keep every dump (it is '$keep')." ;;
esac
command -v docker >/dev/null 2>&1 || die "docker was not found (a scheduler may need PATH set, see docs/dev/deploy.md)."

inside_checkout() {
    case "$1/" in
        "$repo"/*) return 0 ;;
    esac
    return 1
}

# The directory as it will be once made, without making it: a dump must never land in the checkout,
# where a careless `git add` or a build context could pick it up.
case "$dir" in
    /*) ;;
    *) dir="$(pwd -P)/$dir" ;;
esac
parent=$dir
while [ ! -d "$parent" ]; do parent=$(dirname "$parent"); done
resolved="$(cd "$parent" && pwd -P)${dir#"$parent"}"
inside_checkout "$resolved" && die "$dir is inside the checkout. Give a directory outside it."

umask 077
made_dir=0
if [ ! -d "$dir" ]; then
    mkdir -p "$dir"
    chmod 0700 "$dir"
    made_dir=1
fi
dir=$(cd "$dir" && pwd -P)
# shellcheck disable=SC2012 # the mode string of one directory, not a list of names
mode=$(ls -ld "$dir" | cut -c1-10)
case "$mode" in
    d????w????* | d???????w?*) die "$dir can be written by its group or by everyone ($mode). Give a directory only this account can write to." ;;
esac
# Asked again of the real path, which a ".." after a directory that did not exist yet could hide.
if inside_checkout "$dir"; then
    [ "$made_dir" -eq 0 ] || rmdir "$dir" 2>/dev/null || true
    die "$dir is inside the checkout. Give a directory outside it."
fi

cd "$here"
[ -n "$(docker compose ps --quiet postgres)" ] \
    || die "the postgres container is not running (docker compose ps). Nothing was written."

# What an earlier run left when it was killed: never a backup, and more than a day old.
find "$dir" -maxdepth 1 -type f -name '.backup-partial.*' -mtime +0 -exec rm -f {} + 2>/dev/null || true

stamp=$(date -u +%Y%m%dT%H%M%SZ)
name="backup-$stamp.dump"
final="$dir/$name"
[ ! -e "$final" ] || die "$final already exists. Nothing was written."
# A name nobody can guess, made new and 0600 by mktemp, never an existing file or a link.
partial=$(mktemp "$dir/.backup-partial.$stamp.XXXXXX") || die "could not make a file in $dir. Nothing was written."
trap 'rm -f "$partial"' EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

# The custom format: compressed, and what pg_restore reads. The database and its owner are named in
# compose.yaml (POSTGRES_DB, POSTGRES_USER).
docker compose exec -T postgres pg_dump --username screentail --format custom screentail > "$partial" \
    || die "pg_dump failed. Nothing was kept."
[ -s "$partial" ] || die "pg_dump wrote nothing. Nothing was kept."
# Read back whole, as SQL thrown away: listing the contents would read only the dump's first block.
docker compose exec -T postgres pg_restore --file=/dev/null < "$partial" > /dev/null 2>&1 \
    || die "the dump could not be read back from end to end. Nothing was kept."

chmod 0600 "$partial"
mv "$partial" "$final"
trap - EXIT
echo "backup written: $final ($(wc -c < "$final" | tr -d ' ') bytes)"

# Newest first by the time in the name, which is the script's own and sorts as text.
names() { (cd "$dir" && ls -1 | grep -E '^backup-[0-9]{8}T[0-9]{6}Z\.dump$' | sort -r); }
if [ "$(names | head -n 1)" != "$name" ]; then
    echo "backup.sh: warning: $dir holds a dump named for a later time than now ($(names | head -n 1)). Was the clock wrong? It counts as the newest until it is removed by hand." >&2
fi

if [ "$keep" -gt 0 ]; then
    removed=0
    for old in $(names | tail -n +$((keep + 1))); do
        # Never the dump just written, whatever the names say about which is newest.
        [ "$old" != "$name" ] || continue
        rm -f "$dir/$old"
        removed=$((removed + 1))
    done
    echo "kept the newest $keep, removed $removed older"
fi
