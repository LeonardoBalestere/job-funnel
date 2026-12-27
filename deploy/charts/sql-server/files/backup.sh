#!/bin/bash
# Takes one backup of a database, into a file on SQL Server's own volume that upload.sh then sends
# to the backup bucket. Runs every hour in the backup CronJob, from SQL Server's image, which has
# sqlcmd; see deploy/backups.md.
#
# The first backup of each day (UTC) is a full backup; the others are log backups. A full backup is
# also taken whenever the log chain has not started (a new database, or one just switched to the
# full recovery model) or the database was restored since its last full backup. Ensures first that
# the database uses the full recovery model, without which there are no log backups.
#
# SQL Server writes the backup as <name>.unverified, and it gets its name only once it has been read
# back, so upload.sh never sends a backup that failed verification or was cut short. A run that
# finds one left by an earlier run removes it and takes a full backup: the log backups after a
# discarded one could not be restored, and a full backup does not depend on it.
#
# Inputs, from the environment:
#   SQL_SERVER_HOST   the server, such as sql-server
#   DATABASE          the database to back up, such as Funnel
#   BACKUP_DIRECTORY  the directory the backup file is written to, on SQL Server's volume, at the
#                     same path for SQL Server and for this script
#   SQLCMDPASSWORD    the sa password, read by sqlcmd from its environment
#
# The file is named <database>.<full|log>.<UTC time>.<bak|trn>, which upload.sh turns into its key.
set -Eeuo pipefail

: "${SQL_SERVER_HOST:?}" "${DATABASE:?}" "${BACKUP_DIRECTORY:?}"
SQLCMD=${SQLCMD:-/opt/mssql-tools18/bin/sqlcmd}

log() { echo "$(date -u +%FT%TZ) $*"; }
trap 'log "ERROR: the backup of $DATABASE failed"' ERR
# shellcheck source=SCRIPTDIR/report.sh
source "$(dirname "${BASH_SOURCE[0]}")/report.sh"
# A failure, whatever its cause, is reported; a success is reported by upload.sh, which runs next.
on_exit() {
  local status=$?
  [[ $status -eq 0 ]] || report_failure backup "$status"
}
trap on_exit EXIT

# What an earlier run wrote but did not verify.
shopt -s nullglob
unverified=("$BACKUP_DIRECTORY/$DATABASE".*.unverified)
force_full=0
if [[ "${#unverified[@]}" -gt 0 ]]; then
  log "discarding ${#unverified[@]} unverified backup(s) of an earlier run, and taking a full backup"
  rm -f "${unverified[@]}"
  force_full=1
fi

log "backing up $DATABASE"
# -b fails on any error; -C trusts SQL Server's self-signed certificate, inside the cluster only.
"$SQLCMD" -C -b -S "$SQL_SERVER_HOST" -U sa -l 30 -h -1 \
  -v Database="$DATABASE" BackupDirectory="$BACKUP_DIRECTORY" ForceFull="$force_full" \
  -i /dev/stdin <<'SQL'
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @database sysname = N'$(Database)';
DECLARE @directory nvarchar(200) = N'$(BackupDirectory)';

IF DB_ID(@database) IS NULL
    THROW 50000, N'The database does not exist.', 1;

IF (SELECT recovery_model_desc FROM sys.databases WHERE name = @database) <> N'FULL'
BEGIN
    DECLARE @alter nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(@database) + N' SET RECOVERY FULL;';
    EXEC (@alter);
    PRINT N'Set the recovery model to FULL.';
END;

-- msdb keeps times in the server's local time, which in the container is UTC.
DECLARE @lastFull datetime = (
    SELECT MAX(backup_start_date) FROM msdb.dbo.backupset
    WHERE database_name = @database AND type = 'D' AND is_copy_only = 0);
DECLARE @lastRestore datetime = (
    SELECT MAX(restore_date) FROM msdb.dbo.restorehistory WHERE destination_database_name = @database);
DECLARE @logChainStarted bit = (
    SELECT CASE WHEN last_log_backup_lsn IS NULL THEN 0 ELSE 1 END
    FROM sys.database_recovery_status WHERE database_id = DB_ID(@database));

DECLARE @kind nvarchar(4) =
    CASE
        WHEN $(ForceFull) = 1 THEN N'full'
        WHEN @logChainStarted = 0 THEN N'full'
        WHEN @lastFull IS NULL OR @lastFull < CAST(CAST(GETDATE() AS date) AS datetime) THEN N'full'
        WHEN @lastRestore > @lastFull THEN N'full'
        ELSE N'log'
    END;

-- Written as .unverified; the script gives the file its name once this batch has succeeded.
DECLARE @name nvarchar(400) = @directory + N'/' + @database + N'.' + @kind + N'.'
    + FORMAT(SYSUTCDATETIME(), N'yyyyMMdd\THHmmss\Z')
    + CASE @kind WHEN N'full' THEN N'.bak' ELSE N'.trn' END;
DECLARE @file nvarchar(420) = @name + N'.unverified';

EXEC master.sys.xp_create_subdir @directory;

IF @kind = N'full'
    BACKUP DATABASE @database TO DISK = @file WITH CHECKSUM;
ELSE
    BACKUP LOG @database TO DISK = @file WITH CHECKSUM;

-- Reads the file back, so a backup that cannot be restored fails the job now, not on restore.
RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM;

PRINT N'Took a ' + @kind + N' backup: ' + @name;
SQL

verified=("$BACKUP_DIRECTORY/$DATABASE".*.unverified)
if [[ "${#verified[@]}" -eq 0 ]]; then
  log "ERROR: no verified backup in $BACKUP_DIRECTORY; SQL Server's volume must be mounted there"
  exit 1
fi
for path in "${verified[@]}"; do
  mv "$path" "${path%.unverified}"
done
log "backed up $DATABASE"
