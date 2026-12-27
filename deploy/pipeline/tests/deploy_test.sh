#!/bin/bash
# Tests of deploy/pipeline/deploy.sh against a stand-in for the AWS CLI, which plays the node:
# it runs the command the pipeline sends, with stand-ins for what the node has. Run:
# deploy/pipeline/tests/deploy_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/deploy.sh"
failures=0

# $1/instances: the ids describe-instances returns. $1/node-fails: when present, the deployment on
# the node fails.
make_stubs() {
  local root=$1
  mkdir -p "$root/bin" "$root/node-bin"
  echo i-0123456789abcdef0 >"$root/instances"

  cat >"$root/bin/aws" <<STUB
#!/bin/bash
echo "aws \$*" >>"$root/calls"
case "\$1 \$2" in
  "ec2 describe-instances") cat "$root/instances" ;;
  "ssm send-command")
    for arg in "\$@"; do case "\$arg" in file://*) cp "\${arg#file://}" "$root/parameters.json" ;; esac; done
    # Runs the command as the node would, and keeps its result for get-command-invocation.
    jq -r '.commands[0]' "$root/parameters.json" >"$root/command.sh"
    if PATH="$root/node-bin:/usr/bin:/bin" sh "$root/command.sh" >"$root/node-output" 2>&1; then
      echo Success >"$root/status"
    else
      echo Failed >"$root/status"
    fi
    echo command-1 ;;
  "ssm get-command-invocation")
    case "\$*" in
      *"--query Status"*) cat "$root/status" ;;
      *) cat "$root/node-output" ;;
    esac ;;
esac
STUB

  # On the node, the deployment's own tools: it records what reached it.
  cat >"$root/node-bin/aws" <<'STUB'
#!/bin/bash
case "$*" in
  *"--path /job-funnel/sql-server "*) echo '[{"Name": "/job-funnel/sql-server/MSSQL_SA_PASSWORD", "Value": "x"}]' ;;
  *) echo '[]' ;;
esac
STUB
  cat >"$root/node-bin/kubectl" <<'STUB'
#!/bin/bash
case "$*" in
  "create secret"*) echo "kind: Secret" ;;
  "get secret"*"--output jsonpath="*) printf 'ab12' | base64 ;;
  "get secret"*) echo '{}' ;;
  apply* | "exec --stdin"*) cat >/dev/null ;;
esac
STUB
  cat >"$root/node-bin/helm" <<STUB
#!/bin/bash
echo "helm \$*" >>"$root/node-calls"
[ "\$1" = version ] && echo v3.22.1
[ "\$1" = upgrade ] && [ -e "$root/node-fails" ] && { echo "rollout failed"; exit 1; }
exit 0
STUB
  printf '#!/bin/bash\nexit 0\n' >"$root/bin/sleep"
  cp "$root/bin/sleep" "$root/node-bin/sleep"
  chmod +x "$root/bin/"* "$root/node-bin/"*
}

run_deploy() {
  local root=$1
  PATH="$root/bin:/usr/bin:/bin" \
    RELEASE=funnel-api ENVIRONMENT=single-node \
    IMAGE_REPOSITORY="111122223333.dkr.ecr.us-east-1.amazonaws.com/job-funnel/funnel-api" \
    IMAGE_TAG=0123abc API_HOSTNAME=api.example.com AWS_REGION=us-east-1 \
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

# --- A deployment that succeeds -----------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_deploy "$root"
status=$?
check "a deployment that succeeds on the node succeeds" test "$status" -eq 0
check "the command goes to the running node, as a shell script" \
  grep -qF "ssm send-command --instance-ids i-0123456789abcdef0 --document-name AWS-RunShellScript" "$root/calls"
check "the command runs the node's deployment of this commit's image" \
  grep -qF -- "helm upgrade --install funnel-api" "$root/node-calls"
check "with the charts and values sent with it" \
  bash -c "grep '^helm upgrade --install funnel-api ' '$root/node-calls' | grep -F -- '--set-string image.tag=0123abc' | grep -qF 'environments/single-node/funnel-api.yaml'"
check "the node's output is printed in the pipeline" grep -qF "deployed funnel-api at 0123abc" "$root/output"
check "the command has an execution timeout" test "$(jq -r '.executionTimeout[0]' "$root/parameters.json")" = 2400
check "the bundle leaves the tests behind" bash -c "! grep -q deploy_test '$root/command.sh'"
check "the bundle leaves other services' charts behind" \
  bash -c "sed -n '/^BUNDLE\$/q;p' '$root/command.sh' | tail -n 1 | base64 -d | tar -tzf - | grep -q '^charts/funnel-api/' && ! sed -n '/^BUNDLE\$/q;p' '$root/command.sh' | tail -n 1 | base64 -d | tar -tzf - | grep -q '^charts/catalog-api/'"
rm -rf "$root"

# --- A deployment that fails on the node --------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
touch "$root/node-fails"
run_deploy "$root"
status=$?
check "a deployment that fails on the node fails the pipeline" test "$status" -ne 0
check "and the pipeline shows why" grep -qF "rollout failed" "$root/output"
rm -rf "$root"

# --- No node ------------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
: >"$root/instances"
run_deploy "$root"
status=$?
check "without a running node the deployment fails" test "$status" -ne 0
check "and sends nothing" bash -c "! grep -q 'send-command' '$root/calls'"
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
