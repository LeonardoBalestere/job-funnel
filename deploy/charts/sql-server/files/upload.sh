#!/bin/bash
# Uploads the backups backup.sh wrote to the backup bucket, oldest first, and removes each from
# SQL Server's volume once it is uploaded. A backup whose upload fails stays and is uploaded by the
# next run. Runs in the backup CronJob, from the AWS CLI's image, with the node's role, which may
# only put objects into the bucket; see deploy/backups.md.
#
# Inputs, from the environment:
#   BACKUP_DIRECTORY  where the backups are, on SQL Server's volume as this container mounts it
#   BACKUP_BUCKET     the bucket, from the /job-funnel/sql-server/BACKUP_BUCKET parameter
#
# <database>.<full|log>.<UTC time>.<bak|trn> is uploaded as <database>/<full|log>/<UTC time>.<bak|trn>.
set -Eeuo pipefail

log() { echo "$(date -u +%FT%TZ) $*"; }
trap 'log "ERROR: the upload of the backups failed"' ERR
# shellcheck source=SCRIPTDIR/report.sh
source "$(dirname "${BASH_SOURCE[0]}")/report.sh"
# The run's outcome: the upload is its last step.
on_exit() {
  local status=$?
  if [[ $status -eq 0 ]]; then report_success; else report_failure upload "$status"; fi
}
trap on_exit EXIT

: "${BACKUP_DIRECTORY:?}"
if [[ -z "${BACKUP_BUCKET:-}" ]]; then
  log "ERROR: no backup bucket; the /job-funnel/sql-server/BACKUP_BUCKET parameter comes from infra/base"
  exit 1
fi

# Every backup, as "<time> <path>", so they sort by the time they were taken.
backups=()
shopt -s nullglob
for path in "$BACKUP_DIRECTORY"/*.bak "$BACKUP_DIRECTORY"/*.trn; do
  name=${path##*/}
  if [[ "$name" =~ ^(.+)\.(full|log)\.([0-9]{8}T[0-9]{6}Z)\.(bak|trn)$ ]]; then
    backups+=("${BASH_REMATCH[3]} $path")
  fi
done

if [[ "${#backups[@]}" -eq 0 ]]; then
  log "ERROR: no backup to upload in $BACKUP_DIRECTORY"
  exit 1
fi

while read -r _ path; do
  name=${path##*/}
  [[ "$name" =~ ^(.+)\.(full|log)\.([0-9]{8}T[0-9]{6}Z)\.(bak|trn)$ ]]
  key="${BASH_REMATCH[1]}/${BASH_REMATCH[2]}/${BASH_REMATCH[3]}.${BASH_REMATCH[4]}"
  aws s3 cp "$path" "s3://$BACKUP_BUCKET/$key" --only-show-errors --no-progress
  rm -f "$path"
  log "uploaded $key"
done < <(printf '%s\n' "${backups[@]}" | sort)
