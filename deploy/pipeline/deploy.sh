#!/bin/bash
# Deploys one service from the pipeline: sends the charts, the environment's values and the node's
# deployment script (deploy/node/deploy.sh) to the node through Systems Manager Run Command, waits
# for it to finish, prints its output and fails when it fails. Needs the deploy role's credentials.
#
# Inputs, from the environment: RELEASE, ENVIRONMENT, IMAGE_REPOSITORY, IMAGE_TAG, API_HOSTNAME
# and AWS_REGION, as deploy/node/deploy.sh describes them.
set -euo pipefail

: "${RELEASE:?}" "${ENVIRONMENT:?}" "${IMAGE_REPOSITORY:?}" "${IMAGE_TAG:?}" "${API_HOSTNAME:?}" "${AWS_REGION:?}"
export AWS_DEFAULT_REGION="$AWS_REGION"

DEPLOY_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
# Run Command limits a command's parameters to 64 KB; the bundle is a few KB.
MAX_COMMAND_BYTES=48000
# Long enough for a first deployment on a new instance: k3s, Helm, cert-manager, pulling and starting
# SQL Server, then the service and its migrations.
EXECUTION_TIMEOUT_SECONDS=2400

log() { echo "$(date -u +%FT%TZ) $*"; }

# The auto scaling group replaces the instance, so it is found by its tag. While one instance
# replaces another, there can briefly be none or two.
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
    log "expected one running node, found: ${ids:-none}; waiting ($attempt)" >&2
    sleep 30
  done
  return 1
}

# The command carries the bundle inline, so what runs on the node is exactly this commit's files.
# AWS-RunShellScript runs it with sh, which on Ubuntu is dash, so the one POSIX line around it
# hands the rest, written for bash, to bash.
build_command() {
  local bundle
  # Only what node/deploy.sh deploys: the charts every release shares and this release's own, and
  # this environment's values. Run Command's limit would not hold every service's chart.
  bundle=$(tar -czf - -C "$DEPLOY_DIR" --exclude=tests \
    charts/platform charts/sql-server charts/rabbitmq charts/mongodb charts/redis "charts/$RELEASE" \
    "environments/$ENVIRONMENT" node | base64 -w0)
  echo "exec bash -c \"\$(cat <<'DEPLOY'"
  cat <<COMMAND
set -euo pipefail
bundle=\$(mktemp -d)
trap 'rm -rf "\$bundle"' EXIT
base64 -d <<'BUNDLE' | tar -xzf - -C "\$bundle"
$bundle
BUNDLE
$(printf 'RELEASE=%q ENVIRONMENT=%q IMAGE_REPOSITORY=%q IMAGE_TAG=%q API_HOSTNAME=%q AWS_REGION=%q' \
    "$RELEASE" "$ENVIRONMENT" "$IMAGE_REPOSITORY" "$IMAGE_TAG" "$API_HOSTNAME" "$AWS_REGION") \\
  bash "\$bundle/node/deploy.sh"
COMMAND
  printf '%s\n' DEPLOY ')"'
}

send_command() {
  local instance_id=$1 parameters attempt
  parameters=$(mktemp)
  build_command | jq --raw-input --slurp --arg timeout "$EXECUTION_TIMEOUT_SECONDS" \
    '{commands: [.], executionTimeout: [$timeout]}' >"$parameters"

  if [[ "$(wc -c <"$parameters")" -gt "$MAX_COMMAND_BYTES" ]]; then
    log "the deployment command is larger than $MAX_COMMAND_BYTES bytes" >&2
    return 1
  fi

  # The agent on a new instance takes a moment to register with Systems Manager.
  for attempt in $(seq 10); do
    if aws ssm send-command \
      --instance-ids "$instance_id" \
      --document-name AWS-RunShellScript \
      --comment "Deploy $RELEASE at $IMAGE_TAG" \
      --parameters "file://$parameters" \
      --timeout-seconds 600 \
      --query Command.CommandId --output text; then
      rm -f "$parameters"
      return 0
    fi
    log "the node did not accept the command; retrying ($attempt)" >&2
    sleep 30
  done
  rm -f "$parameters"
  return 1
}

# Polls until the command ends, prints what it wrote, and succeeds only if it succeeded.
wait_for_command() {
  local command_id=$1 instance_id=$2 status deadline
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
    log "the deployment ended: $status"
    [[ "$status" = Success ]]
    return
  done
  log "the deployment did not end in time"
  return 1
}

main() {
  local instance_id command_id
  instance_id=$(find_node)
  log "deploying $RELEASE at $IMAGE_TAG to $instance_id"
  command_id=$(send_command "$instance_id")
  log "sent command $command_id"
  wait_for_command "$command_id" "$instance_id"
}

main
