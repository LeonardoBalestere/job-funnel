#!/bin/bash
# Tests of deploy/charts/sql-server/files/upload.sh against a stand-in for the AWS CLI, which keeps
# what it is given under $root/bucket. Run: deploy/charts/sql-server/files/tests/upload_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/upload.sh"
failures=0

make_stubs() {
  local root=$1
  mkdir -p "$root/bin" "$root/backup" "$root/bucket"
  cat >"$root/bin/aws" <<STUB
#!/bin/bash
echo "aws \$*" >>"$root/calls"
[ -z "\${AWS_FAILS:-}" ] || { echo "upload failed: AccessDenied" >&2; exit 1; }
if [ "\$1 \$2" = "s3 cp" ]; then
  key=\${4#s3://}
  mkdir -p "$root/bucket/\$(dirname "\$key")"
  cp "\$3" "$root/bucket/\$key"
fi
STUB
  chmod +x "$root/bin/aws"
}

run_upload() {
  local root=$1
  PATH="$root/bin:/usr/bin:/bin" BACKUP_DIRECTORY="$root/backup" BACKUP_BUCKET=job-funnel-backups-111122223333 \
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

# --- A full backup, and a log backup left over from a run whose upload failed --------------------
root=$(mktemp -d)
make_stubs "$root"
echo full >"$root/backup/Funnel.full.20261206T000500Z.bak"
echo log >"$root/backup/Funnel.log.20261205T230500Z.trn"
run_upload "$root"
status=$?
check "an upload succeeds" test "$status" -eq 0
check "a full backup is kept under <database>/full/<time>.bak" \
  test "$(cat "$root/bucket/job-funnel-backups-111122223333/Funnel/full/20261206T000500Z.bak")" = full
check "a log backup is kept under <database>/log/<time>.trn" \
  test "$(cat "$root/bucket/job-funnel-backups-111122223333/Funnel/log/20261205T230500Z.trn")" = log
check "the older backup is uploaded first" \
  bash -c "head -n1 '$root/calls' | grep -qF 20261205T230500Z.trn"
check "uploaded files are removed from the volume" test -z "$(ls -A "$root/backup")"
check "each upload is logged with its key" grep -qF "uploaded Funnel/full/20261206T000500Z.bak" "$root/output"
rm -rf "$root"

# --- A database name with dots, and a file that is not a backup --------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo full >"$root/backup/My.Db.full.20261206T000500Z.bak"
echo other >"$root/backup/restore-check"
echo damaged >"$root/backup/Funnel.log.20261206T010500Z.trn.unverified"
run_upload "$root"
check "the database name is everything before the kind" \
  test -f "$root/bucket/job-funnel-backups-111122223333/My.Db/full/20261206T000500Z.bak"
check "anything else in the directory is left alone" test -f "$root/backup/restore-check"
check "a backup not yet verified is not uploaded" \
  bash -c "! grep -q unverified '$root/calls'"
check "and is left for the backup step to discard" test -f "$root/backup/Funnel.log.20261206T010500Z.trn.unverified"
rm -rf "$root"

# --- An upload that fails -----------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo full >"$root/backup/Funnel.full.20261206T000500Z.bak"
AWS_FAILS=1 run_upload "$root"
status=$?
check "a failed upload fails the job" test "$status" -ne 0
check "and says so in the log" grep -qF "ERROR: the upload of the backups failed" "$root/output"
check "and keeps the backup for the next run" test -f "$root/backup/Funnel.full.20261206T000500Z.bak"
rm -rf "$root"

# --- Nothing to upload --------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_upload "$root"
status=$?
check "a run that finds no backup fails, since the backup step just wrote one" test "$status" -ne 0
check "and says so" grep -qF "ERROR: no backup to upload" "$root/output"
rm -rf "$root"

# --- No bucket ----------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo full >"$root/backup/Funnel.full.20261206T000500Z.bak"
PATH="$root/bin:/usr/bin:/bin" BACKUP_DIRECTORY="$root/backup" BACKUP_BUCKET="" "$SCRIPT" >"$root/output" 2>&1
status=$?
check "without a bucket the job fails" test "$status" -ne 0
check "and names the missing parameter" grep -qF "/job-funnel/sql-server/BACKUP_BUCKET" "$root/output"
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
