#!/bin/bash
# Restores SQL Server's Funnel database from the backup bucket, on the node. Runs on the owner's
# machine, with the owner's AWS credentials: the node's own role may only write backups, so this
# script lists the backups, presigns the ones to restore for an hour, and sends the node
# deploy/node/restore.sh through Systems Manager Run Command, as the pipeline sends deployments.
# See deploy/backups.md.
#
#   restore.sh check
#       Takes a backup now, restores the latest full backup and every log backup after it into a
#       separate database, compares it with Funnel table by table, and drops it. Fails if any row
#       differs.
#   restore.sh replace [--until <UTC time, such as 20261206T120000Z>]
#       Restores Funnel itself, over the database there, from the latest full backup taken at or
#       before --until and the log backups after it, up to --until. The API must be stopped first.
#
# Inputs, from the environment:
#   AWS_REGION     the region of the permanent environment
#   BACKUP_BUCKET  the backup bucket, `terraform output -raw backup_bucket` in infra/base
#   DATABASE       the database, Funnel unless set
set -euo pipefail
# Command substitutions fail on the first error too, as the rest of the script does.
shopt -s inherit_errexit

usage() {
  echo "usage: $0 check | $0 replace [--until <UTC time, such as 20261206T120000Z>]" >&2
  exit 2
}

: "${AWS_REGION:?}" "${BACKUP_BUCKET:?}"
export AWS_DEFAULT_REGION="$AWS_REGION"
DATABASE=${DATABASE:-Funnel}

NODE_SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/node/restore.sh"
# Run Command limits a command's parameters to 64 KB. Compressed, a day's presigned URLs take a few.
MAX_COMMAND_BYTES=48000
EXECUTION_TIMEOUT_SECONDS=3600
URL_LIFETIME_SECONDS=3600
STAMP='[0-9]{8}T[0-9]{6}Z'

log() { echo "$(date -u +%FT%TZ) $*" >&2; }

# The auto scaling group replaces the instance, so it is found by its tag.
find_node() {
  local attempt ids
  for attempt in $(seq 20); do
    ids=$(aws ec2 describe-instances \
      --filters Name=tag:JobFunnelRole,Values=node Name=instance-state-name,Values=running \
      --query 'Reservations[].Instances[].InstanceId' --output text)
    if [[ "$(wc -w <<<"$ids")" -eq 1 ]]; then
      echo "$ids"
      return 0
    fi
    log "expected one running node, found: ${ids:-none}; waiting ($attempt)"
    sleep 30
  done
  return 1
}

# The keys to restore, in order: the latest full backup taken at or before $1, then every log
# backup after it, up to $1. Times sort as text.
select_backups() {
  local until=$1 keys key stamp full="" logs=()
  keys=$(aws s3api list-objects-v2 --bucket "$BACKUP_BUCKET" --prefix "$DATABASE/" \
    --query 'Contents[].Key' --output text)
  for key in $keys; do
    if [[ "$key" =~ ^$DATABASE/full/($STAMP)\.bak$ ]]; then
      stamp=${BASH_REMATCH[1]}
      [[ "$stamp" > "$until" ]] && continue
      [[ -z "$full" || "$key" > "$full" ]] && full=$key
    elif [[ "$key" =~ ^$DATABASE/log/($STAMP)\.trn$ ]]; then
      stamp=${BASH_REMATCH[1]}
      [[ "$stamp" > "$until" ]] || logs+=("$key")
    fi
  done
  if [[ -z "$full" ]]; then
    log "ERROR: no full backup of $DATABASE in $BACKUP_BUCKET up to $until"
    return 1
  fi
  echo "$full"
  local full_stamp=${full##*/}
  full_stamp=${full_stamp%.bak}
  for key in "${logs[@]}"; do
    stamp=${key##*/}
    stamp=${stamp%.trn}
    # An if, not &&: an older log backup listed last must not end the loop, and so the script, in
    # failure.
    if [[ "$stamp" > "$full_stamp" ]]; then
      echo "$key"
    fi
  done | sort
}

presign() {
  local key
  while read -r key; do
    log "  $key"
    aws s3 presign "s3://$BACKUP_BUCKET/$key" --expires-in "$URL_LIFETIME_SECONDS"
  done
}

# The command carries deploy/node/restore.sh and its NAME=value settings inline, compressed: the
# presigned URLs share most of their text, so they compress well. AWS-RunShellScript runs the
# command with sh, so the one POSIX line around it hands the rest to bash.
build_command() {
  local bundle setting
  bundle=$(mktemp -d)
  cp "$NODE_SCRIPT" "$bundle/restore.sh"
  for setting in "$@"; do
    printf 'export %q\n' "$setting"
  done >"$bundle/settings.sh"
  echo "exec bash -c \"\$(cat <<'RESTORE'"
  cat <<COMMAND
set -euo pipefail
bundle=\$(mktemp -d)
trap 'rm -rf "\$bundle"' EXIT
base64 -d <<'BUNDLE' | tar -xzf - -C "\$bundle"
$(tar -czf - -C "$bundle" restore.sh settings.sh | base64 -w0)
BUNDLE
(set -a && . "\$bundle/settings.sh" && exec bash "\$bundle/restore.sh") </dev/null
COMMAND
  printf '%s\n' RESTORE ')"'
  rm -rf "$bundle"
}

# Sends the command, waits for it, prints its output, and succeeds only if it succeeded.
run_on_node() {
  local instance_id=$1 comment=$2 parameters command_id status deadline
  shift 2
  parameters=$(mktemp)
  build_command "$@" | jq --raw-input --slurp --arg timeout "$EXECUTION_TIMEOUT_SECONDS" \
    '{commands: [.], executionTimeout: [$timeout]}' >"$parameters"
  if [[ "$(wc -c <"$parameters")" -gt "$MAX_COMMAND_BYTES" ]]; then
    rm -f "$parameters"
    log "ERROR: the command is larger than $MAX_COMMAND_BYTES bytes; restore up to an earlier --until"
    return 1
  fi

  command_id=$(aws ssm send-command --instance-ids "$instance_id" --document-name AWS-RunShellScript \
    --comment "$comment" --parameters "file://$parameters" --timeout-seconds 600 \
    --query Command.CommandId --output text)
  rm -f "$parameters"
  log "$comment: command $command_id"

  deadline=$((SECONDS + EXECUTION_TIMEOUT_SECONDS + 120))
  while [[ "$SECONDS" -lt "$deadline" ]]; do
    sleep 10
    status=$(aws ssm get-command-invocation --command-id "$command_id" --instance-id "$instance_id" \
      --query Status --output text 2>/dev/null || echo Pending)
    case "$status" in
      Pending | InProgress | Delayed) continue ;;
    esac
    aws ssm get-command-invocation --command-id "$command_id" --instance-id "$instance_id" \
      --query '[StandardOutputContent, StandardErrorContent]' --output text
    log "$comment: $status"
    [[ "$status" = Success ]]
    return
  done
  log "ERROR: $comment did not end in time"
  return 1
}

main() {
  local mode=${1:-} until=99999999T999999Z instance_id urls
  shift || true
  case "$mode" in
    check) [[ $# -eq 0 ]] || usage ;;
    replace)
      if [[ $# -eq 2 && "$1" = --until && "$2" =~ ^$STAMP$ ]]; then
        until=$2
      elif [[ $# -ne 0 ]]; then
        usage
      fi
      ;;
    *) usage ;;
  esac

  instance_id=$(find_node)

  if [[ "$mode" = check ]]; then
    run_on_node "$instance_id" "Back up $DATABASE" ACTION=backup "DATABASE=$DATABASE"
  fi

  log "restoring from:"
  urls=$(select_backups "$until" | presign)

  if [[ "$mode" = check ]]; then
    run_on_node "$instance_id" "Check a restore of $DATABASE" ACTION=restore "DATABASE=$DATABASE" \
      "TARGET=${DATABASE}_RestoreCheck" CHECK=true "BACKUP_URLS=$urls"
  else
    run_on_node "$instance_id" "Restore $DATABASE" ACTION=restore "DATABASE=$DATABASE" \
      "TARGET=$DATABASE" CHECK=false "BACKUP_URLS=$urls"
  fi
}

main "$@"
