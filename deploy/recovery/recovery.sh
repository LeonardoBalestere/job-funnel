#!/bin/bash
# The recovery drill and the memory measurement of the single node (ADR 0010). Runs on the owner's
# machine, with the owner's AWS credentials, the AWS CLI, curl and jq. What it needs from inside
# the node it gets by sending deploy/node/recovery.sh through Systems Manager Run Command, as the
# pipeline sends deployments. See deploy/recovery.md.
#
#   recovery.sh measure [--for <seconds>]
#       Prints the memory the node, each pod and the node's own processes use: one sample, or the
#       lowest and highest of the samples taken every five seconds for that long.
#   recovery.sh state
#       Prints the cluster's nodes and pods, and a fingerprint of the cluster's node and volumes
#       and of the database's data.
#   recovery.sh interrupt
#       Terminates the node's instance, as a spot interruption does, and waits for the system to
#       come back by itself. Takes a backup first. Prints how long each step took, and fails
#       unless the replacement is in the same zone, holds the same address and data volume, and
#       the fingerprint of the cluster and of its data is what it was before. The API is down for the minutes it takes.
#
# Inputs, from the environment:
#   AWS_REGION    the region of the permanent environment
#   API_HOSTNAME  the API's public host name, `terraform output -raw api_hostname` in infra/base
#   DATABASE      the database, Funnel unless set
#   TENANTS       the tenants whose rows the fingerprint covers, separated by commas; the owner's
#                 and the demonstration's unless set
set -euo pipefail
# Command substitutions fail on the first error too, as the rest of the script does.
shopt -s inherit_errexit

usage() {
  echo "usage: $0 measure [--for <seconds>] | $0 state | $0 interrupt" >&2
  exit 2
}

: "${AWS_REGION:?}" "${API_HOSTNAME:?}"
export AWS_DEFAULT_REGION="$AWS_REGION"
DATABASE=${DATABASE:-Funnel}

NODE_SCRIPTS="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/node"
# TenantId.Demonstration in src/funnel/JobFunnel.Funnel.Domain/Tenancy/TenantId.cs.
DEMONSTRATION_TENANT=d3e0f1a2-5b6c-4d7e-8f90-a1b2c3d4e5f6
# Written by infra/base/identity.tf: the owner's subject, which is also the owner's tenant id.
OWNER_TENANT_PARAMETER=/job-funnel/funnel-api/Tenancy__OwnerSubject
EXECUTION_TIMEOUT_SECONDS=3600
POLL_SECONDS=5
# The start script of a new instance waits up to an hour for the data volume.
RECOVERY_ATTEMPTS=900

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

# The command carries one of deploy/node's scripts and its NAME=value settings inline.
# AWS-RunShellScript runs the command with sh, so the one POSIX line around it hands the rest to
# bash.
build_command() {
  local script=$1 bundle setting
  shift
  bundle=$(mktemp -d)
  cp "$NODE_SCRIPTS/$script" "$bundle/$script"
  for setting in "$@"; do
    printf 'export %q\n' "$setting"
  done >"$bundle/settings.sh"
  echo "exec bash -c \"\$(cat <<'RECOVERY'"
  cat <<COMMAND
set -euo pipefail
bundle=\$(mktemp -d)
trap 'rm -rf "\$bundle"' EXIT
base64 -d <<'BUNDLE' | tar -xzf - -C "\$bundle"
$(tar -czf - -C "$bundle" "$script" settings.sh | base64 -w0)
BUNDLE
(set -a && . "\$bundle/settings.sh" && exec bash "\$bundle/$script") </dev/null
COMMAND
  printf '%s\n' RECOVERY ')"'
  rm -rf "$bundle"
}

# Sends the node one of its scripts, waits for it, prints its output, and succeeds only if it
# succeeded.
run_on_node() {
  local instance_id=$1 comment=$2 parameters command_id="" attempt status deadline
  shift 2
  parameters=$(mktemp)
  build_command "$@" | jq --raw-input --slurp --arg timeout "$EXECUTION_TIMEOUT_SECONDS" \
    '{commands: [.], executionTimeout: [$timeout]}' >"$parameters"

  # The agent on a new instance takes a moment to register with Systems Manager.
  for attempt in $(seq 10); do
    if command_id=$(aws ssm send-command --instance-ids "$instance_id" --document-name AWS-RunShellScript \
      --comment "$comment" --parameters "file://$parameters" --timeout-seconds 600 \
      --query Command.CommandId --output text); then
      break
    fi
    command_id=""
    log "the node did not accept the command; retrying ($attempt)"
    sleep 30
  done
  rm -f "$parameters"
  if [[ -z "$command_id" ]]; then
    log "ERROR: $comment: the node did not accept the command"
    return 1
  fi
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

tenants() {
  local owner
  if [[ -n "${TENANTS:-}" ]]; then
    echo "$TENANTS"
    return
  fi
  # Read on its own line: a failure inside the echo's argument would go unnoticed, and the
  # fingerprint would leave the owner's tenant out.
  owner=$(aws ssm get-parameter --name "$OWNER_TENANT_PARAMETER" --query Parameter.Value --output text)
  if [[ -z "$owner" || "$owner" = None ]]; then
    log "ERROR: $OWNER_TENANT_PARAMETER does not name the owner's tenant"
    return 1
  fi
  echo "$DEMONSTRATION_TENANT,$owner"
}

# Prints the node's state, and leaves the data's fingerprint, sorted, in the file $2.
node_state() {
  local instance_id=$1 fingerprint_file=$2 covered output status=0
  covered=$(tenants)
  output=$(run_on_node "$instance_id" "Read the state of the node" recovery.sh ACTION=state \
    "DATABASE=$DATABASE" "TENANTS=$covered") || status=$?
  echo "$output"
  if [[ "$status" -ne 0 ]]; then return "$status"; fi
  if ! grep '^fingerprint: ' <<<"$output" | sort >"$fingerprint_file"; then
    log "ERROR: the node returned no fingerprint of $DATABASE"
    return 1
  fi
}

# What the API's health check answers: Healthy, or anything else, nothing included.
health() { curl -sS --max-time 5 "https://$API_HOSTNAME/health" 2>/dev/null || true; }

# "zone address type launch-time" of an instance.
describe_node() {
  aws ec2 describe-instances --instance-ids "$1" --output text \
    --query 'Reservations[0].Instances[0].[Placement.AvailabilityZone, PublicIpAddress, InstanceType, LaunchTime]'
}

# The volumes that outlive the instance they are attached to: the data volume.
data_volumes() {
  aws ec2 describe-volumes --output text --query 'Volumes[].VolumeId' \
    --filters "Name=attachment.instance-id,Values=$1" Name=attachment.delete-on-termination,Values=false
}

# The instance that replaces $1, once the auto scaling group has launched it.
replacement_of() {
  local old=$1 ids id
  ids=$(aws ec2 describe-instances \
    --filters Name=tag:JobFunnelRole,Values=node Name=instance-state-name,Values=pending,running \
    --query 'Reservations[].Instances[].InstanceId' --output text 2>/dev/null || true)
  for id in $ids; do
    if [[ "$id" != "$old" ]]; then
      echo "$id"
      return
    fi
  done
}

# Reports whether what the replacement has ($3) is what the interrupted instance had ($2).
as_before() {
  if [[ "$2" = "$3" ]]; then
    echo "$1: $3, as before"
  else
    echo "ERROR: $1: ${3:-none}, was $2"
    return 1
  fi
}

interrupt() {
  local old new="" zone address volumes new_zone new_address new_type launched new_volumes
  local before after started status down_after="" healthy_after="" launched_after failures=0

  old=$(find_node)
  if [[ "$(health)" != Healthy ]]; then
    log "ERROR: https://$API_HOSTNAME/health is not healthy; the drill starts from a healthy system"
    return 1
  fi
  read -r zone address _ <<<"$(describe_node "$old")"
  volumes=$(data_volumes "$old")
  if [[ -z "$zone" || -z "$address" || -z "$volumes" ]]; then
    log "ERROR: could not read the zone, the address and the data volume of $old"
    return 1
  fi

  # The volume survives the interruption with the hour since the last backup on it; the backup is
  # for the case this drill exists to rule out.
  run_on_node "$old" "Back up $DATABASE before the interruption" restore.sh ACTION=backup "DATABASE=$DATABASE" >&2
  before=$(mktemp)
  after=$(mktemp)
  node_state "$old" "$before" >&2

  log "terminating $old"
  started=$(date +%s)
  aws ec2 terminate-instances --instance-ids "$old" >/dev/null
  echo "Interrupted $old at $(date -u -d "@$started" +%FT%TZ)"

  for _ in $(seq "$RECOVERY_ATTEMPTS"); do
    status=$(health)
    if [[ -z "$down_after" && "$status" != Healthy ]]; then
      down_after=$(($(date +%s) - started))
      log "the API stopped answering"
    fi
    if [[ -z "$new" ]]; then
      new=$(replacement_of "$old")
      if [[ -n "$new" ]]; then log "the auto scaling group launched $new"; fi
    fi
    if [[ -n "$down_after" && -n "$new" && "$status" = Healthy ]]; then
      healthy_after=$(($(date +%s) - started))
      break
    fi
    sleep "$POLL_SECONDS"
  done
  if [[ -z "$healthy_after" ]]; then
    log "ERROR: the API was not healthy again after $((RECOVERY_ATTEMPTS * POLL_SECONDS)) seconds; replacement: ${new:-none}"
    return 1
  fi

  read -r new_zone new_address new_type launched <<<"$(describe_node "$new")"
  if [[ -z "$launched" ]]; then
    log "ERROR: could not read the zone, the address and the launch time of $new"
    return 1
  fi
  launched_after=$(($(date -u -d "$launched" +%s) - started))
  new_volumes=$(data_volumes "$new")
  echo "Replacement $new ($new_type) launched after $launched_after s"
  echo "The API stopped answering after $down_after s and was healthy again after $healthy_after s"

  as_before "Availability zone" "$zone" "$new_zone" || failures=$((failures + 1))
  as_before "Fixed address" "$address" "$new_address" || failures=$((failures + 1))
  as_before "Data volume" "$volumes" "$new_volumes" || failures=$((failures + 1))

  node_state "$new" "$after" >&2
  if diff "$before" "$after" >&2; then
    echo "Cluster and data: $(wc -l <"$after") fingerprints of the cluster and of $DATABASE, each as before"
  else
    echo "ERROR: Cluster and data: the fingerprint of the cluster or of $DATABASE changed, see the differences above"
    failures=$((failures + 1))
  fi
  rm -f "$before" "$after"

  [[ "$failures" -eq 0 ]]
}

main() {
  local mode=${1:-} seconds=0 fingerprint instance_id
  shift || true
  case "$mode" in
    measure)
      if [[ $# -eq 2 && "$1" = --for && "$2" =~ ^(0|[1-9][0-9]*)$ ]]; then
        seconds=$2
      elif [[ $# -ne 0 ]]; then
        usage
      fi
      if [[ "$seconds" -gt $((EXECUTION_TIMEOUT_SECONDS - 60)) ]]; then
        log "ERROR: a measurement lasts at most $((EXECUTION_TIMEOUT_SECONDS - 60)) seconds"
        exit 2
      fi
      instance_id=$(find_node)
      run_on_node "$instance_id" "Measure the node's memory" recovery.sh ACTION=measure "SAMPLE_SECONDS=$seconds"
      ;;
    state)
      [[ $# -eq 0 ]] || usage
      instance_id=$(find_node)
      fingerprint=$(mktemp)
      node_state "$instance_id" "$fingerprint"
      rm -f "$fingerprint"
      ;;
    interrupt)
      [[ $# -eq 0 ]] || usage
      interrupt
      ;;
    *) usage ;;
  esac
}

main "$@"
