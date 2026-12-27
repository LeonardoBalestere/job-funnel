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
  echo '[]' >"$root/parameters/alloy.json"
  echo '[]' >"$root/parameters/catalog-api.json"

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
  "get secret rabbitmq-credentials --namespace job-funnel") [ -z "\${RABBITMQ_SECRET_MISSING:-}" ] || exit 1; echo '{"A":"Yg=="}' ;;
  "get secret mongodb-credentials --namespace job-funnel") [ -z "\${MONGODB_SECRET_MISSING:-}" ] || exit 1; echo '{"A":"Yg=="}' ;;
  "get secret redis-credentials --namespace job-funnel") [ -z "\${REDIS_SECRET_MISSING:-}" ] || exit 1 ;;
  "get secret mongodb-dashboard-credentials --namespace job-funnel") [ -z "\${DASHBOARD_SECRET_MISSING:-}" ] || exit 1 ;;
  "get secret mongodb-dashboard-credentials --namespace job-funnel --output jsonpath="*) printf 'ab12cd34' | base64 ;;
  "get secret"*) echo '{"A":"Yg=="}' ;;
  "exec --stdin"*) cat >>"$root/stdin" ;;
  apply*) cat >/dev/null ;;
  "get pod rabbitmq-0"*) [ -n "\${RABBITMQ_READY:-}" ] && echo true ;;
  "rollout status statefulset/rabbitmq"*) [ -z "\${RABBITMQ_FAILS:-}" ] || exit 1 ;;
esac
STUB

  cat >"$root/bin/helm" <<STUB
#!/bin/bash
echo "helm \$*" >>"$root/calls"
case "\$1" in
  version) echo v3.22.1 ;;
  upgrade)
    [ -z "\${HELM_FAILS:-}" ] || exit 1
    ;;
  history) printf 'REVISION\tSTATUS\n%b' "\${RABBITMQ_HISTORY:-1\tdeployed\n2\tfailed\n}" ;;
esac
STUB

  chmod +x "$root/bin/"*
}

run_deploy() {
  local root=$1
  PATH="$root/bin:/usr/bin:/bin" \
    RELEASE="${DEPLOYED_RELEASE:-funnel-api}" ENVIRONMENT=single-node \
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
check "cert-manager, the issuer, SQL Server, RabbitMQ, MongoDB and Redis are deployed before the service" \
  bash -c "grep -n '^helm upgrade' '$root/calls' | cut -d' ' -f4 | tr '\n' ' ' | grep -qx 'cert-manager platform sql-server rabbitmq mongodb redis funnel-api '"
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

# --- RabbitMQ ------------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
RABBITMQ_SECRET_MISSING=1 run_deploy "$root"
status=$?
check "a first deployment of RabbitMQ succeeds" test "$status" -eq 0
check "RabbitMQ's credentials are generated when they do not exist" \
  calls_contain "$root" "kubectl create secret generic rabbitmq-credentials --namespace job-funnel"
check "its user is job-funnel" grep -qxF "RABBITMQ_DEFAULT_USER=job-funnel" "$root/secret"
check "its password is long and random" grep -qE "^RABBITMQ_DEFAULT_PASS=[0-9a-f]{48}$" "$root/secret"
check "the password is never passed on a command line" \
  bash -c "! grep -qF \"\$(sed -n 's/^RABBITMQ_DEFAULT_PASS=//p' '$root/secret')\" '$root/calls'"
check "RabbitMQ is deployed with this environment's values" \
  bash -c "grep '^helm upgrade --install rabbitmq ' '$root/calls' | grep -qF 'environments/single-node/rabbitmq.yaml'"
check "but not with Helm's waits, which would wait on a broken pod" \
  bash -c "! grep '^helm upgrade --install rabbitmq ' '$root/calls' | grep -qE -- '--atomic|--wait'"
check "a pod that is not ready is replaced, so it starts from the new template" \
  calls_contain "$root" "kubectl delete pod rabbitmq-0 --namespace job-funnel --ignore-not-found --wait=false"
check "and the rollout is waited for" calls_contain "$root" "kubectl rollout status statefulset/rabbitmq --namespace job-funnel --timeout 6m"
check "a changed secret restarts RabbitMQ" \
  bash -c "grep '^helm upgrade --install rabbitmq ' '$root/calls' | grep -qE -- '--set-string credentials.checksum=[0-9a-f]{64}'"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
run_deploy "$root"
check "existing RabbitMQ credentials are kept" bash -c "! grep -q 'create secret generic rabbitmq-credentials' '$root/calls'"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
RABBITMQ_READY=1 run_deploy "$root"
check "a ready RabbitMQ pod is left for the StatefulSet to replace" bash -c "! grep -q '^kubectl delete pod rabbitmq-0' '$root/calls'"
rm -rf "$root"

# --- Redis ---------------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
REDIS_SECRET_MISSING=1 run_deploy "$root"
status=$?
check "a first deployment of Redis succeeds" test "$status" -eq 0
check "Redis's password is generated when it does not exist, long and random" \
  bash -c "grep -q 'kubectl create secret generic redis-credentials --namespace job-funnel' '$root/calls' && grep -qE '^REDIS_PASSWORD=[0-9a-f]{48}$' '$root/secret'"
check "Redis's password is never passed on a command line" \
  bash -c "! grep -qF \"\$(sed -n 's/^REDIS_PASSWORD=//p' '$root/secret')\" '$root/calls'"
check "Redis is deployed with this environment's values, its secret's checksum, and waited for" \
  bash -c "grep '^helm upgrade --install redis ' '$root/calls' | grep -F 'environments/single-node/redis.yaml' | grep -E -- '--set-string credentials.checksum=[0-9a-f]{64}' | grep -F -- '--atomic' | grep -qF -- '--wait'"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
run_deploy "$root"
check "an existing Redis password is kept" bash -c "! grep -q 'create secret generic redis-credentials' '$root/calls'"
rm -rf "$root"

# --- MongoDB -------------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
MONGODB_SECRET_MISSING=1 run_deploy "$root"
status=$?
check "a first deployment of MongoDB succeeds" test "$status" -eq 0
check "MongoDB's credentials are generated when they do not exist" \
  calls_contain "$root" "kubectl create secret generic mongodb-credentials --namespace job-funnel"
check "its root user is root, and Catalog's user is catalog" \
  bash -c "grep -qxF MONGO_INITDB_ROOT_USERNAME=root '$root/secret' && grep -qxF CATALOG_USERNAME=catalog '$root/secret'"
check "its passwords are long and random" \
  bash -c "grep -qE '^MONGO_INITDB_ROOT_PASSWORD=[0-9a-f]{48}$' '$root/secret' && grep -qE '^CATALOG_PASSWORD=[0-9a-f]{48}$' '$root/secret'"
check "its key file is long, random and in MongoDB's alphabet" grep -qE "^keyfile=[0-9a-f]{96}$" "$root/secret"
check "the passwords are never passed on a command line" \
  bash -c "! grep -qF \"\$(sed -n 's/^CATALOG_PASSWORD=//p' '$root/secret')\" '$root/calls' && ! grep -qF \"\$(sed -n 's/^MONGO_INITDB_ROOT_PASSWORD=//p' '$root/secret')\" '$root/calls'"
check "MongoDB is deployed with this environment's values and waited for" \
  bash -c "grep '^helm upgrade --install mongodb ' '$root/calls' | grep -F 'environments/single-node/mongodb.yaml' | grep -F -- '--atomic' | grep -qF -- '--wait'"
check "a changed secret restarts MongoDB" \
  bash -c "grep '^helm upgrade --install mongodb ' '$root/calls' | grep -qE -- '--set-string credentials.checksum=[0-9a-f]{64}'"
check "the replica set is bootstrapped in the pod, after MongoDB is deployed and before the service" \
  bash -c "grep -n '^helm upgrade --install mongodb \\|^kubectl exec mongodb-0 \\|^helm upgrade --install funnel-api ' '$root/calls' | cut -d' ' -f1,2,3 | cut -d: -f2 | tr '\n' '|' | grep -qx 'helm upgrade --install|kubectl exec mongodb-0|helm upgrade --install|'"
check "Dashboard's user is set from its own Secret, after the bootstrap and before the service" \
  bash -c "grep -n '^kubectl exec mongodb-0 \\|^kubectl exec --stdin mongodb-0 \\|^helm upgrade --install funnel-api ' '$root/calls' | cut -d' ' -f2,3 | cut -d: -f2 | tr '\n' '|' | grep -qx 'exec mongodb-0|exec --stdin|upgrade --install|'"
check "Dashboard's user gets read and write on its own database, with the Secret's password" \
  bash -c "grep -qF 'pwd = \"ab12cd34\"' '$root/stdin' && grep -qF 'db: \"dashboard\"' '$root/stdin'"
check "Dashboard's password is never passed on a command line" bash -c "! grep -qF ab12cd34 '$root/calls'"
check "the bootstrap runs the chart's script with mongosh" \
  calls_contain "$root" "kubectl exec mongodb-0 --namespace job-funnel --container mongodb -- mongosh --quiet --file /etc/job-funnel/bootstrap.js"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
run_deploy "$root"
check "existing MongoDB credentials are kept" bash -c "! grep -q 'create secret generic mongodb-credentials' '$root/calls'"
check "existing Dashboard credentials are kept" bash -c "! grep -q 'create secret generic mongodb-dashboard-credentials' '$root/calls'"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
DASHBOARD_SECRET_MISSING=1 run_deploy "$root"
check "Dashboard's MongoDB credentials are generated when they do not exist" \
  calls_contain "$root" "kubectl create secret generic mongodb-dashboard-credentials --namespace job-funnel"
check "Dashboard's user is dashboard, with a long random password" \
  bash -c "grep -qxF DASHBOARD_USERNAME=dashboard '$root/secret' && grep -qE '^DASHBOARD_PASSWORD=[0-9a-f]{48}$' '$root/secret'"
rm -rf "$root"

# --- Catalog -------------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
DEPLOYED_RELEASE=catalog-api run_deploy "$root"
status=$?
check "a deployment of Catalog's API succeeds" test "$status" -eq 0
check "Catalog's API is deployed from its chart, with its own parameters, after the data stores" \
  bash -c "grep -n '^helm upgrade' '$root/calls' | cut -d' ' -f4 | tr '\n' ' ' | grep -qx 'cert-manager platform sql-server rabbitmq mongodb redis catalog-api '"
check "Catalog's parameters are read from its own path" \
  calls_contain "$root" "aws ssm get-parameters-by-path --path /job-funnel/catalog-api --with-decryption"
rm -rf "$root"

# --- Alloy, once Grafana Cloud's parameters are in the store ------------------------------------
root=$(mktemp -d)
make_stubs "$root"
cat >"$root/parameters/alloy.json" <<'JSON'
[
  {"Name": "/job-funnel/alloy/GRAFANA_CLOUD_OTLP_ENDPOINT", "Value": "https://otlp.example/otlp"},
  {"Name": "/job-funnel/alloy/GRAFANA_CLOUD_INSTANCE_ID", "Value": "123456"},
  {"Name": "/job-funnel/alloy/GRAFANA_CLOUD_API_TOKEN", "Value": "glc_t0ken"}
]
JSON
run_deploy "$root"
status=$?
check "a deployment with Alloy succeeds" test "$status" -eq 0
check "Alloy is deployed before SQL Server and the service" \
  bash -c "grep -n '^helm upgrade' '$root/calls' | cut -d' ' -f4 | tr '\n' ' ' | grep -qx 'cert-manager platform alloy sql-server rabbitmq mongodb redis funnel-api '"
check "Alloy is deployed from Grafana's chart at a fixed version, with this environment's values" \
  bash -c "grep '^helm upgrade --install alloy alloy ' '$root/calls' | grep -F -- '--repo https://grafana.github.io/helm-charts' | grep -F -- '--version 1.' | grep -qF 'environments/single-node/alloy.yaml'"
check "Grafana Cloud's token becomes a key of Alloy's secret" grep -qxF "GRAFANA_CLOUD_API_TOKEN=glc_t0ken" "$root/secret"
check "the token is never passed on a command line" bash -c "! grep -q 't0ken' '$root/calls'"
check "a changed secret restarts Alloy" \
  bash -c "grep '^helm upgrade --install alloy ' '$root/calls' | grep -qE -- '--set-string controller.podAnnotations.job-funnel/secrets-checksum=[0-9a-f]{64}'"
rm -rf "$root"

# --- Alloy without Grafana Cloud's parameters ----------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo '[{"Name": "/job-funnel/alloy/GRAFANA_CLOUD_INSTANCE_ID", "Value": "123456"}]' >"$root/parameters/alloy.json"
run_deploy "$root"
status=$?
check "a deployment without Grafana Cloud's parameters still succeeds" test "$status" -eq 0
check "and does not deploy Alloy" bash -c "! grep -q '^helm upgrade --install alloy ' '$root/calls'"
check "and names what is missing" \
  grep -qF "missing parameters under /job-funnel/alloy: GRAFANA_CLOUD_OTLP_ENDPOINT GRAFANA_CLOUD_API_TOKEN" "$root/output"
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

root=$(mktemp -d)
make_stubs "$root"
RABBITMQ_FAILS=1 run_deploy "$root"
status=$?
check "a failed RabbitMQ upgrade fails the deployment" test "$status" -ne 0
check "and prints its pod's logs" calls_contain "$root" "kubectl logs rabbitmq-0 --namespace job-funnel --container rabbitmq --tail 40"
check "and is rolled back" calls_contain "$root" "helm rollback rabbitmq --namespace job-funnel --history-max 5"
check "and its pod is replaced again, so it starts from the previous template" \
  bash -c "[ \$(grep -c '^kubectl delete pod rabbitmq-0' '$root/calls') -eq 2 ]"
check "and nothing after RabbitMQ is deployed" bash -c "! grep -qE '^helm upgrade --install (mongodb|funnel-api) ' '$root/calls'"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
RABBITMQ_FAILS=1 RABBITMQ_HISTORY='1\tfailed\n' run_deploy "$root"
status=$?
check "a failed first RabbitMQ release fails the deployment" test "$status" -ne 0
check "and has nothing to roll back to" bash -c "! grep -q '^helm rollback' '$root/calls'"
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
