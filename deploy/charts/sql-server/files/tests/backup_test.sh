#!/bin/bash
# Tests of deploy/charts/sql-server/files/backup.sh against a stand-in for sqlcmd, which plays SQL
# Server: it writes the backup file the script's T-SQL names. What SQL Server itself does with that
# T-SQL is covered by deploy/restore/tests/backup_restore_test.sh.
# Run: deploy/charts/sql-server/files/tests/backup_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/backup.sh"
failures=0

# The stand-in keeps its arguments in $1/calls and the T-SQL in $1/sql, and writes a log backup
# under the suffix the T-SQL gives its file. With VERIFY_FAILS set it then fails, as sqlcmd does
# when RESTORE VERIFYONLY rejects the backup just written.
make_stubs() {
  local root=$1
  mkdir -p "$root/bin" "$root/backup"
  cat >"$root/bin/sqlcmd" <<STUB
#!/bin/bash
echo "sqlcmd \$*" >>"$root/calls"
cat >"$root/sql"
suffix=\$(grep -oE "N'\.unverified'" "$root/sql" | head -n1 | tr -d "N'")
echo log >"$root/backup/Funnel.log.20261206T010500Z.trn\$suffix"
[ -z "\${VERIFY_FAILS:-}" ] || { echo "Msg 3189, the backup set is damaged" >&2; exit 1; }
STUB
  chmod +x "$root/bin/sqlcmd"
}

run_backup() {
  local root=$1
  SQLCMD="$root/bin/sqlcmd" SQL_SERVER_HOST=sql-server DATABASE=Funnel BACKUP_DIRECTORY="$root/backup" \
    "$SCRIPT" >"$root/output" 2>&1
}

check() {
  local description=$1
  shift
  if "$@"; then
    echo "pass: $description"
  else
    echo "FAIL: $description"
    failures=$((failures + 1))
  fi
}

# --- A backup that verifies ---------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_backup "$root"
status=$?
check "a backup succeeds" test "$status" -eq 0
check "SQL Server writes it under a name the upload does not take" grep -qF "N'.unverified'" "$root/sql"
check "once verified, it gets the name the upload takes" test -f "$root/backup/Funnel.log.20261206T010500Z.trn"
check "and nothing unverified is left" bash -c "! ls '$root/backup' | grep -q unverified"
check "a run after a clean one decides full or log as usual" grep -qF "ForceFull=0" "$root/calls"
rm -rf "$root"

# --- A backup that fails verification -----------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
VERIFY_FAILS=1 run_backup "$root"
status=$?
check "a backup that fails verification fails the job" test "$status" -ne 0
check "and says so in the log" grep -qF "ERROR: the backup of Funnel failed" "$root/output"
check "and is left under a name the upload does not take" \
  test "$(ls "$root/backup")" = Funnel.log.20261206T010500Z.trn.unverified

# The retry, or the next hour's run.
: >"$root/calls"
run_backup "$root"
status=$?
check "the next run succeeds" test "$status" -eq 0
check "it discards the unverified backup" grep -qF "discarding" "$root/output"
check "and takes a full backup, since the log chain may have lost that one" grep -qF "ForceFull=1" "$root/calls"
check "only the new backup is left for the upload" \
  test "$(ls "$root/backup")" = Funnel.log.20261206T010500Z.trn
rm -rf "$root"

# --- Another database's unverified backup -------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo other >"$root/backup/Other.log.20261206T000500Z.trn.unverified"
run_backup "$root"
check "another database's unverified backup is left alone" \
  test -f "$root/backup/Other.log.20261206T000500Z.trn.unverified"
check "and does not force a full backup of this one" grep -qF "ForceFull=0" "$root/calls"
rm -rf "$root"

# --- SQL Server's volume is not mounted ---------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
# sqlcmd succeeds, but the backup is nowhere this script can see.
printf '#!/bin/bash\ncat >/dev/null\n' >"$root/bin/sqlcmd"
run_backup "$root"
status=$?
check "a backup this script cannot find fails the job" test "$status" -ne 0
check "and says where it looked" grep -qF "ERROR: no verified backup in $root/backup" "$root/output"
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
