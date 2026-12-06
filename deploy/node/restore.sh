#!/bin/bash
# Restores a database from its backups, or takes a backup now. Runs on the node as root, through
# Systems Manager Run Command, sent by deploy/restore/restore.sh, which has the owner's credentials:
# the node's own role may only write backups, not read them, so the backups arrive as presigned URLs.
# See deploy/backups.md.
#
# Inputs, from the environment:
#   ACTION       backup: run the backup CronJob now, wait for it and print its log
#                restore: restore TARGET from the backups in BACKUP_URLS
#   DATABASE     the database the backups are of, such as Funnel
#   TARGET       restore: the database to restore into; a database of that name is replaced
#                only when it is DATABASE itself, and the restore runs WITH REPLACE
#   CHECK        restore: "true" to compare the restored copy with DATABASE, table by table, and
#                drop it afterwards; the restore fails if they differ
#   BACKUP_URLS  restore: one URL per line, the full backup first, then the log backups in order
set -Eeuo pipefail
# Command substitutions fail on the first error too, as the rest of the script does.
shopt -s inherit_errexit

: "${ACTION:?}" "${DATABASE:?}"

NAMESPACE=job-funnel
SQL_SERVER=sql-server
POD="$SQL_SERVER-0"
BACKUP_CRONJOB="$SQL_SERVER-backup"
# On SQL Server's volume, beside the backups the CronJob writes.
WORK_DIRECTORY=/var/opt/mssql/backup/restore
DATA_DIRECTORY=/var/opt/mssql/data

export PATH="$PATH:/usr/local/bin"
export KUBECONFIG=${KUBECONFIG:-/etc/rancher/k3s/k3s.yaml}

log() { echo "$(date -u +%FT%TZ) $*"; }
trap 'trap - ERR; log "ERROR: the $ACTION failed"' ERR

# Names go into T-SQL as identifiers and file names, so only plain ones are accepted.
plain_name() { [[ "$1" =~ ^[A-Za-z0-9_]+$ ]] || { log "ERROR: '$1' is not a plain database name"; return 1; }; }

# sqlcmd inside SQL Server's pod, as sa, with the password from the pod's own environment, so it
# never appears on a command line. Standard input is passed through.
sqlcmd_in_pod() {
  # shellcheck disable=SC2016 # expanded in the pod
  kubectl exec -i --namespace "$NAMESPACE" "$POD" --container "$SQL_SERVER" -- /bin/bash -c \
    'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b "$@"' sqlcmd "$@"
}

in_pod() { kubectl exec -i --namespace "$NAMESPACE" "$POD" --container "$SQL_SERVER" -- "$@"; }

backup_now() {
  local job_name status
  job_name="$BACKUP_CRONJOB-now-$(date -u +%Y%m%d%H%M%S)"
  log "running $BACKUP_CRONJOB now, as $job_name"
  kubectl create job --namespace "$NAMESPACE" "$job_name" --from="cronjob/$BACKUP_CRONJOB" >/dev/null
  for _ in $(seq 180); do
    status=$(kubectl get job --namespace "$NAMESPACE" "$job_name" \
      --output jsonpath='{.status.conditions[?(@.status=="True")].type}')
    case " $status " in
      *" Complete "* | *" Failed "*) break ;;
    esac
    sleep 5
  done
  kubectl logs --namespace "$NAMESPACE" "job/$job_name" --all-containers || true
  if [[ " $status " != *" Complete "* ]]; then
    log "ERROR: the backup $job_name did not complete"
    return 1
  fi
  log "the backup $job_name completed"
}

# Copies each backup into SQL Server's pod: the full backup as 000.bak, the log backups as
# 001.trn, 002.trn and so on, in order. Prints their paths in the pod.
download() {
  local index=0 url file
  in_pod mkdir -p "$WORK_DIRECTORY" </dev/null
  while read -r url; do
    [[ -n "$url" ]] || continue
    if [[ "$index" -eq 0 ]]; then
      file=$(printf '%s/%03d.bak' "$WORK_DIRECTORY" "$index")
    else
      file=$(printf '%s/%03d.trn' "$WORK_DIRECTORY" "$index")
    fi
    # shellcheck disable=SC2016 # expanded in the pod
    curl -sSfL --retry 3 "$url" | in_pod /bin/bash -c 'cat >"$1"' copy "$file" || return 1
    echo "$file"
    index=$((index + 1))
  done <<<"$BACKUP_URLS"
}

# The MOVE clauses that put the full backup's files under the target's own names, so a copy never
# touches the files of the database it was taken from.
move_clauses() {
  local full=$1 files logical type data=0 logs=0 suffix
  # Read whole first: a failure inside a process substitution would go unnoticed.
  files=$(sqlcmd_in_pod -h -1 -W -s '|' -Q "SET NOCOUNT ON; RESTORE FILELISTONLY FROM DISK = N'$full'" </dev/null)
  while IFS='|' read -r logical _ type _; do
    case "$type" in
      D) suffix=$([[ "$data" -eq 0 ]] && echo ".mdf" || echo "_$data.ndf"); data=$((data + 1)) ;;
      L) suffix=$([[ "$logs" -eq 0 ]] && echo "_log.ldf" || echo "_log$logs.ldf"); logs=$((logs + 1)) ;;
      *) continue ;;
    esac
    printf ", MOVE N'%s' TO N'%s/%s%s'" "${logical//\'/\'\'}" "$DATA_DIRECTORY" "$TARGET" "$suffix"
  done <<<"$files"
}

restore() {
  local downloaded files=() moves replace=""
  # A failed download must stop the restore: with a log backup missing at the end of the chain,
  # the database would otherwise come online without it.
  downloaded=$(download)
  if [[ -z "$downloaded" ]]; then
    log "ERROR: no backup to restore"
    return 1
  fi
  mapfile -t files <<<"$downloaded"
  log "restoring $TARGET from a full backup and $((${#files[@]} - 1)) log backups"

  moves=$(move_clauses "${files[0]}")
  [[ "$TARGET" = "$DATABASE" ]] && replace=", REPLACE"

  {
    # One batch per step: sqlcmd -b stops at the end of the first batch that fails, so a broken
    # log chain never reaches the recovery, which would bring the database online incomplete.
    if [[ "${CHECK:-}" = true ]]; then
      printf 'DROP DATABASE IF EXISTS [%s];\nGO\n' "$TARGET"
    fi
    printf "RESTORE DATABASE [%s] FROM DISK = N'%s' WITH NORECOVERY, CHECKSUM%s%s;\nGO\n" \
      "$TARGET" "${files[0]}" "$moves" "$replace"
    for file in "${files[@]:1}"; do
      printf "RESTORE LOG [%s] FROM DISK = N'%s' WITH NORECOVERY, CHECKSUM;\nGO\n" "$TARGET" "$file"
    done
    printf 'RESTORE DATABASE [%s] WITH RECOVERY;\nGO\n' "$TARGET"
  } | sqlcmd_in_pod -i /dev/stdin
  log "restored $TARGET"
}

# Compares every table of the restored copy with DATABASE, row by row, and fails if any differs.
# Row-level security hides every row from a session bound to no tenant, so the copy's policies are
# turned off inside a transaction that is rolled back, and DATABASE is read one tenant at a time,
# for each tenant the copy holds. DATABASE's total row counts, which row-level security does not
# filter, then show that it holds no rows of another tenant.
check() {
  log "comparing $TARGET with $DATABASE"
  sqlcmd_in_pod -v Source="$DATABASE" Target="$TARGET" -i /dev/stdin <<'SQL'
SET NOCOUNT ON;
SET XACT_ABORT ON;
USE [$(Target)];

-- label is for messages: sqlcmd drops a message's leading [name] as if it were the driver's prefix.
DECLARE @tables TABLE (id int IDENTITY PRIMARY KEY, name nvarchar(300), label nvarchar(300), tenanted bit, inCopy bit);
INSERT INTO @tables (name, label, tenanted, inCopy)
SELECT QUOTENAME(s.name) + N'.' + QUOTENAME(t.name), s.name + N'.' + t.name,
       CASE WHEN EXISTS (SELECT 1 FROM [$(Source)].sys.security_predicates p
                         WHERE p.target_object_id = t.object_id AND p.predicate_type = 0) THEN 1 ELSE 0 END,
       CASE WHEN OBJECT_ID(QUOTENAME(s.name) + N'.' + QUOTENAME(t.name), N'U') IS NULL THEN 0 ELSE 1 END
FROM [$(Source)].sys.tables t
JOIN [$(Source)].sys.schemas s ON s.schema_id = t.schema_id
WHERE t.is_ms_shipped = 0
ORDER BY 1;

BEGIN TRANSACTION;

DECLARE @sql nvarchar(max) = (
    SELECT STRING_AGG(N'ALTER SECURITY POLICY ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name)
                      + N' WITH (STATE = OFF);', N' ')
    FROM sys.security_policies WHERE is_enabled = 1);
IF @sql IS NOT NULL EXEC (@sql);

DECLARE @tenants TABLE (tenantId uniqueidentifier PRIMARY KEY);
SET @sql = (SELECT STRING_AGG(CAST(N'SELECT TenantId FROM ' + name AS nvarchar(max)), N' UNION ')
            FROM @tables WHERE tenanted = 1 AND inCopy = 1);
IF @sql IS NOT NULL INSERT INTO @tenants EXEC (@sql);

DECLARE @mismatches int = 0, @id int = 0, @name nvarchar(300), @label nvarchar(300), @tenanted bit, @inCopy bit,
        @sourceRows bigint, @copyRows bigint, @differences bigint, @tenantDifferences bigint,
        @tenant uniqueidentifier, @rows nvarchar(max);

WHILE 1 = 1
BEGIN
    SELECT TOP (1) @id = id, @name = name, @label = label, @tenanted = tenanted, @inCopy = inCopy
    FROM @tables WHERE id > @id ORDER BY id;
    IF @@ROWCOUNT = 0 BREAK;

    IF @inCopy = 0
    BEGIN
        PRINT @label + N': missing from the restored copy';
        SET @mismatches += 1;
        CONTINUE;
    END;

    SELECT @sourceRows = SUM(row_count) FROM [$(Source)].sys.dm_db_partition_stats
    WHERE object_id = OBJECT_ID(N'[$(Source)].' + @name) AND index_id IN (0, 1);
    SET @sql = N'SELECT @n = COUNT_BIG(*) FROM ' + @name + N';';
    EXEC sp_executesql @sql, N'@n bigint OUTPUT', @n = @copyRows OUTPUT;

    -- Each row as JSON, so every column type compares, json included.
    SET @rows = N'SELECT CAST((SELECT x.* FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES) AS nvarchar(max)) AS r FROM ';
    SET @sql = N'SELECT @n = COUNT_BIG(*) FROM ((' + @rows + N'[$(Source)].' + @name + N' AS x EXCEPT '
        + @rows + @name + N' AS x' + CASE WHEN @tenanted = 1 THEN N' WHERE x.TenantId = @tenant' ELSE N'' END
        + N') UNION ALL (' + @rows + @name + N' AS x' + CASE WHEN @tenanted = 1 THEN N' WHERE x.TenantId = @tenant' ELSE N'' END
        + N' EXCEPT ' + @rows + N'[$(Source)].' + @name + N' AS x)) AS d;';

    SET @differences = 0;
    IF @tenanted = 1
    BEGIN
        SET @tenant = NULL;
        WHILE 1 = 1
        BEGIN
            SELECT TOP (1) @tenant = tenantId FROM @tenants
            WHERE @tenant IS NULL OR tenantId > @tenant ORDER BY tenantId;
            IF @@ROWCOUNT = 0 BREAK;
            EXEC sys.sp_set_session_context @key = N'TenantId', @value = @tenant;
            EXEC sp_executesql @sql, N'@tenant uniqueidentifier, @n bigint OUTPUT',
                @tenant = @tenant, @n = @tenantDifferences OUTPUT;
            SET @differences += @tenantDifferences;
        END;
    END
    ELSE
        EXEC sp_executesql @sql, N'@tenant uniqueidentifier, @n bigint OUTPUT',
            @tenant = NULL, @n = @differences OUTPUT;

    PRINT CONCAT(@label, N': ', @sourceRows, N' rows in $(Source), ', @copyRows, N' restored, ',
                 @differences, N' differ');
    IF @sourceRows <> @copyRows OR @differences > 0 SET @mismatches += 1;
END;

ROLLBACK TRANSACTION;

IF @mismatches > 0
    THROW 50000, N'The restored copy does not match the source.', 1;
PRINT N'The restored copy matches the source.';
SQL
  log "$TARGET matches $DATABASE"
}

case "$ACTION" in
  backup)
    backup_now
    ;;
  restore)
    : "${TARGET:?}" "${BACKUP_URLS:?}"
    plain_name "$DATABASE"
    plain_name "$TARGET"
    if [[ "${CHECK:-}" = true && "$TARGET" = "$DATABASE" ]]; then
      log "ERROR: a check restores into a database of its own, not into $DATABASE"
      exit 1
    fi
    trap 'in_pod rm -rf "$WORK_DIRECTORY" </dev/null || true' EXIT
    restore
    if [[ "${CHECK:-}" = true ]]; then
      check
      sqlcmd_in_pod -Q "DROP DATABASE [$TARGET];" </dev/null
      log "dropped $TARGET"
    fi
    ;;
  *)
    log "ERROR: unknown action $ACTION"
    exit 1
    ;;
esac
