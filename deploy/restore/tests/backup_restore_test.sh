#!/bin/bash
# End-to-end test of the backups and the restore, against SQL Server in Docker with Funnel's real
# schema, applied by the API's own `migrate`. Only AWS and Kubernetes are stand-ins: the bucket is a
# directory, a presigned URL is a file:// URL, "the node" runs on this machine, and kubectl execs
# into the SQL Server container. The backup job's two steps run as the CronJob runs them: backup.sh
# in SQL Server's image, then upload.sh, both as SQL Server's user.
#
# Needs Docker, jq, and the Funnel API built in Release, or FUNNEL_MIGRATE set to a command that
# migrates the database named by ConnectionStrings__Funnel. Run from the repository's root:
# deploy/restore/tests/backup_restore_test.sh
# With KEEP=1, the container and the temporary directory are left behind for a look.
set -uo pipefail

REPO=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)
FILES="$REPO/deploy/charts/sql-server/files"
RESTORE="$REPO/deploy/restore/restore.sh"
NODE_RESTORE="$REPO/deploy/node/restore.sh"
FUNNEL_MIGRATE=${FUNNEL_MIGRATE:-dotnet run --project "$REPO/src/funnel/JobFunnel.Funnel.Api" --configuration Release --no-build -- migrate}
IMAGE="$(awk '/^  repository:/ { print $2; exit }' "$REPO/deploy/charts/sql-server/values.yaml"):$(awk '/^  tag:/ { print $2; exit }' "$REPO/deploy/charts/sql-server/values.yaml")"
PASSWORD='Backup-Test-1a!'
BUCKET=job-funnel-backups-111122223333
DEMONSTRATION=d3e0f1a2-5b6c-4d7e-8f90-a1b2c3d4e5f6
OWNER=0f1e2d3c-4b5a-4968-8776-a5b4c3d2e1f0
failures=0

root=$(mktemp -d)
chmod 755 "$root"
name="job-funnel-backup-test-$$"
mkdir -p "$root/bin" "$root/node-bin" "$root/bucket" "$root/volume-backup"
# SQL Server and the backup job write here as SQL Server's user.
chmod 777 "$root/bucket" "$root/volume-backup"

cleanup() {
  docker rm -f "$name" >/dev/null 2>&1
  docker network rm "$name" >/dev/null 2>&1
  # Files the containers wrote belong to SQL Server's user.
  docker run --rm -v "$root:/root-dir" --user 0 --entrypoint /bin/rm "$IMAGE" -rf /root-dir/bucket /root-dir/volume-backup >/dev/null 2>&1
  rm -rf "$root"
}
[[ -n "${KEEP:-}" ]] || trap cleanup EXIT

check() {
  local description=$1
  shift
  if "$@"; then
    echo "pass: $description"
  else
    echo "FAIL: $description"
    failures=$((failures + 1))
    # So a check can be followed by `|| cat <output>`, for the log of a failed run.
    return 1
  fi
}

# --- Stand-ins ------------------------------------------------------------------------------------

# The AWS CLI inside the backup job: uploads into the bucket directory.
cat >"$root/bin/aws-upload" <<'STUB'
#!/bin/bash
[ "$1 $2" = "s3 cp" ] || exit 1
key=${4#s3://}
mkdir -p "/bucket/$(dirname "$key")"
# Readable by anyone, as an object in the bucket is to whoever may read it: SQL Server writes its
# backups readable by its own user only.
install -m 0644 "$3" "/bucket/$key"
STUB

# The AWS CLI on the owner's machine. Run Command runs the command here, with the node's tools.
cat >"$root/bin/aws" <<STUB
#!/bin/bash
case "\$1 \$2" in
  "s3api list-objects-v2")
    prefix=\$(for ((i = 1; i <= \$#; i++)); do [ "\${!i}" = --prefix ] && { j=\$((i + 1)); echo "\${!j}"; }; done)
    # As the CLI does, "None" when there is nothing under the prefix.
    keys=\$(cd "$root/bucket/$BUCKET" 2>/dev/null && find . -type f -path "./\$prefix*" | sed 's|^\./||' | sort | tr '\n' '\t')
    echo "\${keys:-None}" ;;
  "s3 presign") echo "file://$root/bucket/\${3#s3://}" ;;
  "ec2 describe-instances") echo i-0123456789abcdef0 ;;
  "ssm send-command")
    for arg in "\$@"; do case "\$arg" in file://*) jq -r '.commands[0]' "\${arg#file://}" >"$root/command.sh" ;; esac; done
    if PATH="$root/node-bin:/usr/bin:/bin" sh "$root/command.sh" >"$root/node-output" 2>&1; then
      echo Success >"$root/status"
    else
      echo Failed >"$root/status"
    fi
    echo command-1 ;;
  "ssm get-command-invocation")
    case "\$*" in *"--query Status"*) cat "$root/status" ;; *) cat "$root/node-output" ;; esac ;;
  *) echo "unexpected: aws \$*" >&2; exit 1 ;;
esac
STUB

# kubectl on the node: SQL Server's pod is the container, and the backup CronJob runs here.
cat >"$root/node-bin/kubectl" <<STUB
#!/bin/bash
case "\$1" in
  exec)
    while [ "\$1" != -- ]; do shift; done
    shift
    exec docker exec -i "$name" "\$@" ;;
  create)
    if "$root/backup-job" >"$root/job-log" 2>&1; then echo Complete >"$root/job-status"; else echo Failed >"$root/job-status"; fi ;;
  get) cat "$root/job-status" ;;
  logs) cat "$root/job-log" ;;
  *) echo "unexpected: kubectl \$*" >&2; exit 1 ;;
esac
STUB

# One run of the backup CronJob: backup.sh, then upload.sh. DATABASE may be overridden.
cat >"$root/backup-job" <<STUB
#!/bin/bash
docker run --rm --network "$name" --user 10001:10001 -v "$FILES:/scripts:ro" \\
  -v "$root/volume-backup:/var/opt/mssql/backup" \\
  -e SQL_SERVER_HOST="$name" -e DATABASE="\${DATABASE:-Funnel}" -e BACKUP_DIRECTORY=/var/opt/mssql/backup \\
  -e SQLCMDPASSWORD='$PASSWORD' "$IMAGE" /bin/bash /scripts/backup.sh || exit 1
docker run --rm --user 10001:10001 -v "$FILES:/scripts:ro" -v "$root/bin/aws-upload:/stub/aws:ro" \\
  -v "$root/volume-backup:/var/opt/mssql/backup" -v "$root/bucket:/bucket" \\
  -e PATH=/stub:/usr/bin:/bin -e BACKUP_DIRECTORY=/var/opt/mssql/backup -e BACKUP_BUCKET=$BUCKET \\
  --entrypoint /bin/bash "$IMAGE" /scripts/upload.sh
STUB
printf '#!/bin/bash\nexit 0\n' >"$root/bin/sleep"
cp "$root/bin/sleep" "$root/node-bin/sleep"
chmod 755 "$root/bin/"* "$root/node-bin/"* "$root/backup-job"

# --- SQL Server and Funnel's schema ------------------------------------------------------------

sql() {
  docker exec -i "$name" /bin/bash -c \
    'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b -h -1 -W "$@"' sqlcmd "$@"
}

# Rows of a table one tenant sees, in Funnel or another database.
count() {
  sql -d "${3:-Funnel}" -Q "SET NOCOUNT ON; EXEC sys.sp_set_session_context N'TenantId', '$1'; SELECT COUNT(*) FROM funnel.$2;" </dev/null
}

# A new Opportunity and its first Transition for the owner, copied from one of the demonstration's.
add_owner_opportunity() {
  sql -d Funnel -i /dev/stdin <<SQL
SET NOCOUNT ON;
EXEC sys.sp_set_session_context N'TenantId', '$DEMONSTRATION';
SELECT TOP (1) * INTO #o FROM funnel.Opportunities;
EXEC sys.sp_set_session_context N'TenantId', '$OWNER';
DECLARE @id uniqueidentifier = NEWID();
UPDATE #o SET Id = @id, TenantId = '$OWNER', PostingId = CONVERT(nvarchar(64), @id), Notes = N'$1';
INSERT INTO funnel.Opportunities SELECT * FROM #o;
INSERT INTO funnel.Transitions (Id, FromStatus, ToStatus, DiscardReason, OccurredAt, Actor, Voided, OpportunityId, TenantId)
VALUES (NEWID(), N'New', N'ToApply', NULL, SYSDATETIMEOFFSET(), N'Owner', 0, @id, '$OWNER');
SQL
}

docker network create "$name" >/dev/null
docker run -d --name "$name" --network "$name" -p 127.0.0.1::1433 \
  -e ACCEPT_EULA=Y -e MSSQL_PID=Express -e MSSQL_SA_PASSWORD="$PASSWORD" \
  -v "$root/volume-backup:/var/opt/mssql/backup" "$IMAGE" >/dev/null
for _ in $(seq 60); do
  sql -Q "SELECT 1" >/dev/null 2>&1 </dev/null && break
  /usr/bin/sleep 2
done
port=$(docker port "$name" 1433/tcp | head -n1 | cut -d: -f2)
ConnectionStrings__Funnel="Server=127.0.0.1,$port;Database=Funnel;User Id=sa;Password=$PASSWORD;Encrypt=True;TrustServerCertificate=True" \
  bash -c "$FUNNEL_MIGRATE" >"$root/migrate-output" 2>&1 || { cat "$root/migrate-output"; echo "FAIL: Funnel's migrations"; exit 1; }
check "the demonstration tenant is seeded" test "$(count "$DEMONSTRATION" Opportunities)" -gt 0

# --- Before any backup ---------------------------------------------------------------------------
PATH="$root/bin:/usr/bin:/bin" AWS_REGION=us-east-1 BACKUP_BUCKET=$BUCKET "$RESTORE" replace >"$root/output" 2>&1
check "a restore without a full backup fails" test $? -ne 0
check "and says so" grep -qF "ERROR: no full backup of Funnel in $BUCKET" "$root/output"
PATH="$root/bin:/usr/bin:/bin" AWS_REGION=us-east-1 BACKUP_BUCKET=$BUCKET "$RESTORE" replace --until yesterday >"$root/output" 2>&1
check "a time that is not a backup's time is refused" test $? -eq 2

# --- Backups ----------------------------------------------------------------------------------
# A database in the simple recovery model has no log backups.
sql -Q "ALTER DATABASE Funnel SET RECOVERY SIMPLE;" </dev/null >/dev/null
add_owner_opportunity "before the full backup"

"$root/backup-job" >"$root/job-log" 2>&1
check "the first backup succeeds" test $? -eq 0
check "it switches the database to the full recovery model" \
  test "$(sql -Q "SET NOCOUNT ON; SELECT recovery_model_desc FROM sys.databases WHERE name = N'Funnel'" </dev/null)" = FULL
check "the first backup is a full backup, kept under Funnel/full/" \
  test "$(find "$root/bucket/$BUCKET/Funnel/full" -name '*.bak' | wc -l)" -eq 1
check "the backup leaves nothing behind on SQL Server's volume" test -z "$(ls -A "$root/volume-backup")"

add_owner_opportunity "between the backups"
/usr/bin/sleep 1
"$root/backup-job" >"$root/job-log" 2>&1
check "the next backup of the same day is a log backup, kept under Funnel/log/" \
  test "$(find "$root/bucket/$BUCKET/Funnel/log" -name '*.trn' 2>/dev/null | wc -l)" -eq 1
owner_opportunities_at_second_backup=$(count "$OWNER" Opportunities)
second_backup=$(basename "$(find "$root/bucket/$BUCKET/Funnel/log" -name '*.trn')" .trn)

# --- A failed backup ----------------------------------------------------------------------------
DATABASE=Missing "$root/backup-job" >"$root/job-log" 2>&1
check "a failed backup fails the job" test $? -ne 0
check "and logs the failure" grep -qF "ERROR: the backup of Missing failed" "$root/job-log"

# --- The restore check -------------------------------------------------------------------------
add_owner_opportunity "after the last scheduled backup"
/usr/bin/sleep 1
PATH="$root/bin:/usr/bin:/bin" AWS_REGION=us-east-1 BACKUP_BUCKET=$BUCKET "$RESTORE" check >"$root/output" 2>&1
status=$?
check "a restore check succeeds" test "$status" -eq 0 || cat "$root/output" "$root/node-output"
check "it takes a backup first, so the copy is as recent as Funnel" \
  test "$(find "$root/bucket/$BUCKET/Funnel/log" -name '*.trn' | wc -l)" -eq 2
check "it restores the full backup and both log backups after it" \
  grep -qF "from a full backup and 2 log backups" "$root/node-output"
check "the restored opportunities match Funnel's" \
  grep -qE "^funnel\.Opportunities: [0-9]+ rows in Funnel, [0-9]+ restored, 0 differ$" "$root/node-output"
check "the restored transitions match Funnel's" \
  grep -qE "^funnel\.Transitions: [0-9]+ rows in Funnel, [0-9]+ restored, 0 differ$" "$root/node-output"
check "both tenants are in the copy" \
  grep -qF "funnel.Opportunities: $(($(count "$OWNER" Opportunities) + $(count "$DEMONSTRATION" Opportunities))) rows in Funnel" "$root/node-output"
check "the copy is dropped afterwards" \
  test -z "$(sql -Q "SET NOCOUNT ON; SELECT name FROM sys.databases WHERE name = N'Funnel_RestoreCheck'" </dev/null)"
check "and the downloaded backups are removed" \
  test -z "$(docker exec "$name" ls /var/opt/mssql/backup/restore 2>/dev/null)"
cp "$root/node-output" "$root/check-output"

# --- A copy that differs is caught -------------------------------------------------------------
add_owner_opportunity "after every backup"
urls=$(cd "$root/bucket/$BUCKET" && { ls Funnel/full/*.bak; ls Funnel/log/*.trn; } | sed "s|^|file://$root/bucket/$BUCKET/|")
PATH="$root/node-bin:/usr/bin:/bin" ACTION=restore DATABASE=Funnel TARGET=Funnel_RestoreCheck CHECK=true \
  BACKUP_URLS="$urls" "$NODE_RESTORE" >"$root/output" 2>&1 </dev/null
check "a copy that misses a row fails the check" test $? -ne 0
check "and names the table that differs" \
  grep -qE "^funnel\.Opportunities: [0-9]+ rows in Funnel, [0-9]+ restored, 1 differ$" "$root/output"
sql -Q "DROP DATABASE IF EXISTS Funnel_RestoreCheck;" </dev/null >/dev/null

# --- Replacing Funnel up to a point in time --------------------------------------------------
PATH="$root/bin:/usr/bin:/bin" AWS_REGION=us-east-1 BACKUP_BUCKET=$BUCKET \
  "$RESTORE" replace --until "$second_backup" >"$root/output" 2>&1
status=$?
check "Funnel can be restored over itself" test "$status" -eq 0 || cat "$root/output" "$root/node-output"
check "to the state of the backup at --until" \
  test "$(count "$OWNER" Opportunities)" -eq "$owner_opportunities_at_second_backup"
check "the demonstration's data comes back too" test "$(count "$DEMONSTRATION" Opportunities)" -gt 0

"$root/backup-job" >"$root/job-log" 2>&1
check "the first backup after a restore is a full backup, starting a new chain" \
  test "$(find "$root/bucket/$BUCKET/Funnel/full" -name '*.bak' | wc -l)" -eq 2

# --- A full backup with no log backup after it yet ----------------------------------------------
# As in the hour after each day's full backup: every log backup in the bucket is older than it.
PATH="$root/bin:/usr/bin:/bin" AWS_REGION=us-east-1 BACKUP_BUCKET=$BUCKET "$RESTORE" replace >"$root/output" 2>&1
status=$?
check "Funnel can be restored from the latest full backup alone" test "$status" -eq 0 || cat "$root/output" "$root/node-output"
check "without the older log backups" grep -qF "from a full backup and 0 log backups" "$root/node-output"
check "to the state of that backup" \
  test "$(count "$OWNER" Opportunities)" -eq "$owner_opportunities_at_second_backup"

# --- A backup that cannot be downloaded ---------------------------------------------------------
PATH="$root/node-bin:/usr/bin:/bin" ACTION=restore DATABASE=Funnel TARGET=Funnel_Partial CHECK=false \
  BACKUP_URLS="$urls"$'\nfile:///nonexistent/Funnel/log/20261206T235900Z.trn' "$NODE_RESTORE" >"$root/output" 2>&1 </dev/null
check "a backup that fails to download fails the restore" test $? -ne 0
check "before anything is restored" \
  test -z "$(sql -Q "SET NOCOUNT ON; SELECT name FROM sys.databases WHERE name = N'Funnel_Partial'" </dev/null)"

# --- A broken log chain -------------------------------------------------------------------------
"$root/backup-job" >"$root/job-log" 2>&1
/usr/bin/sleep 1
"$root/backup-job" >"$root/job-log" 2>&1
# The first log backup after the latest full one goes missing.
latest_full=$(basename "$(find "$root/bucket/$BUCKET/Funnel/full" -name '*.bak' | sort | tail -n1)" .bak)
missing_log=$(find "$root/bucket/$BUCKET/Funnel/log" -name '*.trn' | sort | awk -F/ -v full="$latest_full" '$NF > full' | head -n1)
docker run --rm -v "$root:/root-dir" --user 0 --entrypoint /bin/rm "$IMAGE" -f "/root-dir/bucket/$BUCKET/Funnel/log/$(basename "$missing_log")"
PATH="$root/bin:/usr/bin:/bin" AWS_REGION=us-east-1 BACKUP_BUCKET=$BUCKET "$RESTORE" check >"$root/output" 2>&1
check "a restore with a log backup missing from the chain fails" test $? -ne 0
check "and SQL Server says why" grep -qF "too recent to apply" "$root/node-output"
check "and the incomplete copy is never brought online" \
  test "$(sql -Q "SET NOCOUNT ON; SELECT state_desc FROM sys.databases WHERE name = N'Funnel_RestoreCheck'" </dev/null)" = RESTORING

# --- A backup an earlier run left unverified ---------------------------------------------------
# As after a run whose backup failed verification, or was cut short by an interruption.
full_backups=$(find "$root/bucket/$BUCKET/Funnel/full" -name '*.bak' | wc -l)
echo damaged >"$root/volume-backup/Funnel.log.20261206T235800Z.trn.unverified"
"$root/backup-job" >"$root/job-log" 2>&1
check "a run that finds an unverified backup succeeds" test $? -eq 0 || cat "$root/job-log"
check "the unverified backup is never uploaded" \
  test -z "$(find "$root/bucket/$BUCKET" -name '20261206T235800Z*')"
check "and is discarded" test -z "$(ls -A "$root/volume-backup")"
check "and the run takes a full backup, which does not depend on it" \
  test "$(find "$root/bucket/$BUCKET/Funnel/full" -name '*.bak' | wc -l)" -eq "$((full_backups + 1))"

echo
echo "The restore check's output on the node:"
grep -E '^funnel\.|copy matches|restoring|restored' "$root/check-output"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
