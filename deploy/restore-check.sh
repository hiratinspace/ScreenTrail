#!/bin/sh
# Proves a backup can be restored (ST-007): restores the newest dump into a scratch database beside the
# live one, checks what arrived, and removes the scratch database again. The live database is only read.
#
#   ./restore-check.sh                       # the newest dump in ~/screentrail-backups
#   ./restore-check.sh /mnt/backups/screentrail
#   ./restore-check.sh /mnt/backups/screentrail/backup-20261129T020000Z.dump
#   ./restore-check.sh --compare-live ...    # also require every table's row count to equal the live one
#
# What it checks: pg_restore finishes without an error; every table the dump lists is there; the record
# of applied migrations is there and not empty. It prints each table's row count beside the live
# database's count now. A difference is normal when rows were written after the backup, so it fails the
# check only with --compare-live (for a backup taken a moment ago with nothing writing, as CI does).
# Only names and counts are printed, never a row: when pg_restore fails, its own message can quote the
# row it stopped at, so only the name of the object it was restoring is shown.
#
# It does not know how many rows there should be: read the counts. The newest dump is the newest by the
# file's time, and the script says which file it used.
#
# The scratch database is named screentail_restore_check and lives in the same PostgreSQL, so it needs
# as much free space on the data volume as the database itself. It is closed to every role but the
# schema's owner, restored without the API role's grants, and dropped when the script ends, whether it
# passed or not (a script killed outright cannot; the next run drops what it left). Exit status: 0 the
# backup restored and checked, 1 it did not.
set -eu

here=$(cd "$(dirname "$0")" && pwd -P)
live=screentail
scratch=screentail_restore_check

die() { echo "restore-check.sh: $*" >&2; exit 1; }

compare_live=0
target=""
for arg in "$@"; do
    case "$arg" in
        --compare-live) compare_live=1 ;;
        -*) die "unknown option $arg" ;;
        *) [ -z "$target" ] || die "give one directory or one dump, not two"; target=$arg ;;
    esac
done
target="${target:-${SCREENTRAIL_BACKUP_DIR:-$HOME/screentrail-backups}}"
# From wherever it was called: the script moves to its own directory below.
case "$target" in
    /*) ;;
    *) target="$(pwd -P)/$target" ;;
esac

if [ -f "$target" ]; then
    dump=$target
elif [ -d "$target" ]; then
    # shellcheck disable=SC2012 # newest by modification time; the names are backup.sh's own
    dump=$(ls -1t "$target"/backup-*.dump 2>/dev/null | head -n 1)
    [ -n "$dump" ] || die "no backup-*.dump in $target."
else
    die "$target is neither a dump nor a directory of them."
fi
[ -s "$dump" ] || die "$dump is empty."
command -v docker >/dev/null 2>&1 || die "docker was not found (a scheduler may need PATH set, see docs/dev/deploy.md)."

cd "$here"
[ -n "$(docker compose ps --quiet postgres)" ] || die "the postgres container is not running."

# Answers only, one per line, as the schema's owner. Its input is closed, so a call inside a loop
# that reads a file does not swallow the rest of the file.
query() {
    docker compose exec -T postgres psql --no-psqlrc --quiet --tuples-only --no-align -v ON_ERROR_STOP=1 \
        --username "$live" --dbname "$1" --command "$2" < /dev/null
}
drop_scratch() { query postgres "DROP DATABASE IF EXISTS $scratch WITH (FORCE)" >/dev/null 2>&1; }

work=$(mktemp -d "${TMPDIR:-/tmp}/screentrail-restore-check.XXXXXX")
cleanup() {
    status=$?
    drop_scratch || echo "restore-check.sh: warning: the scratch database $scratch could not be dropped; the next run will try again." >&2
    rm -rf "$work"
    exit "$status"
}
trap cleanup EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

echo "restoring $dump into the scratch database $scratch"
drop_scratch || true
query postgres "CREATE DATABASE $scratch" >/dev/null || die "could not create the scratch database."
query postgres "REVOKE ALL ON DATABASE $scratch FROM PUBLIC" >/dev/null

# The tables the dump says it holds, read from the file before anything is restored.
docker compose exec -T postgres pg_restore --list < "$dump" > "$work/toc" 2>/dev/null \
    || die "the dump cannot be read (not a pg_dump custom-format file, or damaged)."
awk '$4 == "TABLE" && $5 == "public" { print $6 }' "$work/toc" | sort > "$work/expected"
[ -s "$work/expected" ] || die "the dump lists no table."

if ! docker compose exec -T postgres pg_restore --username "$live" --dbname "$scratch" --no-privileges --exit-on-error \
        < "$dump" > "$work/restore.out" 2>&1; then
    # Never pg_restore's own lines: a data error quotes the row. The object's name says where it stopped.
    where=$(sed -n 's/^pg_restore: from TOC entry [0-9]*; [0-9]* [0-9]* \(.*\)$/\1/p' "$work/restore.out" | head -n 1)
    die "pg_restore failed${where:+ while restoring: $where}. Run pg_restore by hand to see its message."
fi

query "$scratch" "SELECT tablename FROM pg_tables WHERE schemaname = 'public'" | sort > "$work/restored"
if ! cmp -s "$work/expected" "$work/restored"; then
    echo "tables the dump lists and the restore lacks, or the reverse:" >&2
    diff "$work/expected" "$work/restored" >&2 || true
    die "the restored tables are not the dump's."
fi

migrations=$(query "$scratch" 'SELECT count(*) FROM "__EFMigrationsHistory"' 2>/dev/null) \
    || die "the restored copy has no record of applied migrations."
[ "$migrations" -ge 1 ] || die "the restored copy's record of applied migrations is empty."
newest=$(query "$scratch" 'SELECT max("MigrationId") FROM "__EFMigrationsHistory"')
newest_live=$(query "$live" 'SELECT max("MigrationId") FROM "__EFMigrationsHistory"' 2>/dev/null || true)
echo "migrations in the copy: $migrations, newest $newest"
if [ -n "$newest_live" ] && [ "$newest" != "$newest_live" ]; then
    echo "note: the live database is at $newest_live; restoring this dump for real needs the migrate step after it"
fi

tables=0
total=0
differ=0
while IFS= read -r table; do
    case "$table" in
        '' | *[!A-Za-z0-9_]*) die "a table name the script will not put in a query: $table" ;;
    esac
    restored_rows=$(query "$scratch" "SELECT count(*) FROM public.\"$table\"")
    live_rows=$(query "$live" "SELECT count(*) FROM public.\"$table\"" 2>/dev/null || echo "none")
    echo "rows  $table  $restored_rows  (live now: $live_rows)"
    tables=$((tables + 1))
    total=$((total + restored_rows))
    [ "$restored_rows" = "$live_rows" ] || differ=$((differ + 1))
done < "$work/restored"

if [ "$compare_live" -eq 1 ] && [ "$differ" -gt 0 ]; then
    die "$differ table(s) differ from the live database, and --compare-live was asked."
fi

if drop_scratch; then
    echo "restore check passed: $dump, $tables tables, $total rows; the scratch database is removed"
else
    echo "restore check passed: $dump, $tables tables, $total rows"
    echo "restore-check.sh: warning: the scratch database $scratch could not be dropped; the next run will try again." >&2
fi
trap 'rm -rf "$work"' EXIT
