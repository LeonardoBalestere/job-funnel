#!/bin/bash
# Tests of deploy/node/deploy.sh against stand-ins for aws, kubectl and helm, which record how
# they were called. Run: deploy/node/tests/deploy_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/deploy.sh"
failures=0

# Writes the stand-ins into $1/bin. The parameters aws returns for /job-funnel/<release> are in
# $1/parameters/<release>.json; SQL Server's start with its required password.
make_stubs() {
  local root=$1
  mkdir -p "$root/bin" "$root/parameters"
  echo '[{"Name": "/job-funnel/sql-server/MSSQL_SA_PASSWORD", "Value": "sa p4ssword"}]' >"$root/parameters/sql-server.json"
  echo '[]' >"$root/parameters/funnel-api.json"

  cat >"$root/bin/aws" <<STUB
#!/bin/bash
echo "aws \$*" >>"$root/calls"
for arg in "\$@"; do
  case "\$arg" in /job-funnel/*) cat "$root/parameters/\${arg#/job-funnel/}.json" ;; esac
done
STUB

  cat >"$root/bin/kubectl" <<STUB
#!/bin/bash
echo "kubectl \$*" >>"$root/calls"
case "\$*" in
  "create secret"*)
    for arg in "\$@"; do
      case "\$arg" in --from-file=*)
        dir=\${arg#--from-file=}
        for file in "\$dir"/*; do echo "\$(basename "\$file")=\$(cat "\$file")" >>"$root/secret"; done ;;
      esac
    done
    echo "kind: Secret" ;;
  "get secret"*) echo '{"A":"Yg=="}' ;;
  apply*) cat >/dev/null ;;
esac
STUB

  cat >"$root/bin/helm" <<STUB
#!/bin/bash
echo "helm \$*" >>"$root/calls"
case "\$1" in
  version) echo v3.22.1 ;;
  upgrade) [ -z "\${HELM_FAILS:-}" ] || exit 1 ;;
esac
STUB

  chmod +x "$root/bin/"*
}

run_deploy() {
  local root=$1
  PATH="$root/bin:/usr/bin:/bin" \
    RELEASE=funnel-api ENVIRONMENT=single-node \
    IMAGE_REPOSITORY=111122223333.dkr.ecr.us-east-1.amazonaws.com/job-funnel/funnel-api \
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

calls_contain() { grep -qF -- "$2" "$1/calls"; }

# --- A deployment with two secrets -------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
cat >"$root/parameters/funnel-api.json" <<'JSON'
[
  {"Name": "/job-funnel/funnel-api/ConnectionStrings__Funnel", "Value": "Server=sql;Password=s3cret value"},
  {"Name": "/job-funnel/funnel-api/Api__Key", "Value": "line one\nline two"}
]
JSON
run_deploy "$root"
status=$?

check "a deployment succeeds" test "$status" -eq 0
check "secrets are read from the service's path, decrypted" \
  calls_contain "$root" "aws ssm get-parameters-by-path --path /job-funnel/funnel-api --with-decryption"
check "each parameter becomes a key of the service's secret, named after the parameter" \
  grep -qxF "ConnectionStrings__Funnel=Server=sql;Password=s3cret value" "$root/secret"
check "values with new lines are kept whole" \
  test "$(grep -A1 '^Api__Key=' "$root/secret")" = "$(printf 'Api__Key=line one\nline two')"
check "no secret value appears in the output" bash -c "! grep -q 's3cret' '$root/output'"
check "no secret value is passed on a command line" bash -c "! grep -q 's3cret' '$root/calls'"
check "the service is deployed with the image built from the commit" \
  bash -c "grep '^helm upgrade --install funnel-api ' '$root/calls' | grep -qF -- '--set-string image.tag=0123abc'"
check "the service is deployed with this environment's values" \
  bash -c "grep '^helm upgrade --install funnel-api ' '$root/calls' | grep -qF -- 'environments/single-node/funnel-api.yaml'"
check "a failed rollout is rolled back and waited for" \
  bash -c "grep '^helm upgrade --install funnel-api ' '$root/calls' | grep -F -- '--atomic' | grep -qF -- '--wait'"
check "a changed secret restarts the pods" \
  bash -c "grep '^helm upgrade --install funnel-api ' '$root/calls' | grep -qE -- '--set-string secrets.checksum=[0-9a-f]{64}'"
check "cert-manager, the issuer and SQL Server are deployed before the service" \
  bash -c "grep -n '^helm upgrade' '$root/calls' | cut -d' ' -f4 | tr '\n' ' ' | grep -qx 'cert-manager platform sql-server funnel-api '"
check "SQL Server's secrets are read from its own path" \
  calls_contain "$root" "aws ssm get-parameters-by-path --path /job-funnel/sql-server --with-decryption"
check "SQL Server's password becomes a key of its own secret" \
  grep -qxF "MSSQL_SA_PASSWORD=sa p4ssword" "$root/secret"
check "SQL Server is deployed with this environment's values and waited for" \
  bash -c "grep '^helm upgrade --install sql-server ' '$root/calls' | grep -F 'environments/single-node/sql-server.yaml' | grep -qF -- '--wait'"
check "SQL Server's backups go to the bucket in the node's region" \
  bash -c "grep '^helm upgrade --install sql-server ' '$root/calls' | grep -qF -- '--set-string backup.region=us-east-1'"
check "the SQL Server password is never passed on a command line" bash -c "! grep -q 'p4ssword' '$root/calls'"
rm -rf "$root"

# --- A service without secrets ------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_deploy "$root"
status=$?
check "a service without parameters is deployed with an empty secret" test "$status" -eq 0
check "the empty secret is still created" calls_contain "$root" "kubectl create secret generic funnel-api-parameters --namespace job-funnel --dry-run=client"
rm -rf "$root"

# --- A parameter that cannot be an environment variable -----------------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo '[{"Name": "/job-funnel/funnel-api/not-a-variable", "Value": "x"}]' >"$root/parameters/funnel-api.json"
run_deploy "$root"
status=$?
check "a parameter whose name is not an environment variable fails the deployment" test "$status" -ne 0
check "and the service is not deployed" bash -c "! grep -q '^helm upgrade --install funnel-api ' '$root/calls'"
rm -rf "$root"

# --- SQL Server without its password ------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo '[]' >"$root/parameters/sql-server.json"
run_deploy "$root"
status=$?
check "a missing SQL Server password fails the deployment" test "$status" -ne 0
check "and names the parameter" grep -qF "/job-funnel/sql-server/MSSQL_SA_PASSWORD is required" "$root/output"
check "and neither SQL Server nor the service is deployed" bash -c "! grep -qE '^helm upgrade --install (sql-server|funnel-api) ' '$root/calls'"
rm -rf "$root"

# --- A rollout that fails -----------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
HELM_FAILS=1 run_deploy "$root"
status=$?
check "a failed rollout fails the deployment" test "$status" -ne 0
check "and prints the namespace's recent events" calls_contain "$root" "kubectl get events --namespace job-funnel"
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
