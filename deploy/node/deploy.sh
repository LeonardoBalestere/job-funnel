#!/bin/bash
# Deploys one service to the single-node cluster. Runs on the node as root, through Systems Manager
# Run Command, from the bundle the pipeline sends with the command (deploy/pipeline/deploy.sh):
# the cluster's API is not exposed (ADR 0010), so Helm runs here.
#
# Inputs, from the environment:
#   RELEASE           the service's chart and Helm release, such as funnel-api
#   ENVIRONMENT       the directory under deploy/environments with this cluster's values
#   IMAGE_REPOSITORY  the service's ECR repository
#   IMAGE_TAG         the commit the image was built from
#   API_HOSTNAME      the API's public host name
#   AWS_REGION        the region of Parameter Store
#   PARAMETER_ROOT    optional: where the parameters are, /job-funnel by default; the on-demand
#                     EKS cluster's deployment (deploy/managed/deploy.sh) reads /job-funnel-demo
#   KUBECONFIG        optional: the cluster, k3s's by default
#   INSTALL_HELM      optional: false where Helm is already installed, as on the pipeline's runner
#
# The service's secrets are the parameters under /job-funnel/<release>/: each becomes an
# environment variable named after the last part of the parameter's name. The data stores the
# service uses are deployed before it, each with its own parameters under /job-funnel/<store>/;
# RabbitMQ's and MongoDB's credentials are generated on the node instead.
set -Eeuo pipefail

: "${RELEASE:?}" "${ENVIRONMENT:?}" "${IMAGE_REPOSITORY:?}" "${IMAGE_TAG:?}" "${API_HOSTNAME:?}" "${AWS_REGION:?}"

HELM_VERSION=v3.22.1
CERT_MANAGER_VERSION=v1.21.3
NAMESPACE=job-funnel
PARAMETER_ROOT="${PARAMETER_ROOT:-/job-funnel}"
# Grafana Alloy, which forwards every service's telemetry to Grafana Cloud, and the parameters
# that say where to and as whom. Until they are in Parameter Store, it is not deployed.
ALLOY_RELEASE=alloy
ALLOY_CHART_VERSION=1.17.0
ALLOY_REQUIRED_PARAMETERS=(GRAFANA_CLOUD_OTLP_ENDPOINT GRAFANA_CLOUD_INSTANCE_ID GRAFANA_CLOUD_API_TOKEN)
# The data stores every service shares, with the parameters each cannot start without.
SQL_SERVER_RELEASE=sql-server
SQL_SERVER_REQUIRED_PARAMETERS=(MSSQL_SA_PASSWORD)
RABBITMQ_RELEASE=rabbitmq
# RabbitMQ's user, which every service connects as. Its password is generated on the node, once,
# and lives only in this Secret, on the data volume with the broker's own data.
RABBITMQ_CREDENTIALS=rabbitmq-credentials
RABBITMQ_USER=job-funnel
# MongoDB, a replica set of one member. Its root user, the replica set's key file and Catalog's
# user are generated on the node, once, as RabbitMQ's credentials.
MONGODB_RELEASE=mongodb
MONGODB_CREDENTIALS=mongodb-credentials
MONGODB_CATALOG_USER=catalog
# Dashboard's MongoDB user, in a Secret of its own: MongoDB's pod reads mongodb-credentials, so
# adding a key there would restart it. Generated on the node, once, as the others.
MONGODB_DASHBOARD_CREDENTIALS=mongodb-dashboard-credentials
MONGODB_DASHBOARD_USER=dashboard
# Redis, Dashboard's cache. Its password is generated on the node, once, as RabbitMQ's.
REDIS_RELEASE=redis
REDIS_CREDENTIALS=redis-credentials

DEPLOY_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
VALUES_DIR="$DEPLOY_DIR/environments/$ENVIRONMENT"

# Run Command starts with a minimal environment: no HOME, and no /snap/bin, where the start script
# installs the AWS CLI.
export HOME="${HOME:-/root}"
export PATH="$PATH:/usr/local/bin:/snap/bin"
export KUBECONFIG="${KUBECONFIG:-/etc/rancher/k3s/k3s.yaml}"
export AWS_DEFAULT_REGION="$AWS_REGION"

log() { echo "$(date -u +%FT%TZ) $*"; }

# On failure, the recent events usually say why: an image that does not pull, a probe that fails.
on_error() {
  log "deployment failed; recent events in $NAMESPACE:"
  kubectl get events --namespace "$NAMESPACE" --sort-by=.lastTimestamp 2>/dev/null | tail -n 20 || true
}
trap on_error ERR

# A replacement instance may still be starting k3s when the command arrives.
wait_for_cluster() {
  local attempt
  for attempt in $(seq 60); do
    if kubectl get --raw=/readyz >/dev/null 2>&1; then
      return 0
    fi
    log "waiting for the cluster ($attempt)"
    sleep 10
  done
  log "the cluster did not become ready"
  return 1
}

# The root volume, where Helm lives, does not survive an instance replacement, so the first
# deployment on a new instance installs it again.
install_helm() {
  if [[ "${INSTALL_HELM:-true}" = false ]]; then
    return 0
  fi
  if [[ "$(helm version --template '{{.Version}}' 2>/dev/null || true)" = "$HELM_VERSION" ]]; then
    return 0
  fi
  log "installing Helm $HELM_VERSION"
  local dir archive
  dir=$(mktemp -d)
  archive="helm-$HELM_VERSION-linux-amd64.tar.gz"
  curl -sSfL --proto =https --proto-redir =https --retry 5 --retry-all-errors -o "$dir/$archive" "https://get.helm.sh/$archive"
  curl -sSfL --proto =https --proto-redir =https --retry 5 --retry-all-errors -o "$dir/$archive.sha256sum" "https://get.helm.sh/$archive.sha256sum"
  (cd "$dir" && sha256sum --check --strict "$archive.sha256sum")
  tar -xzf "$dir/$archive" -C "$dir" linux-amd64/helm
  install -m 0755 "$dir/linux-amd64/helm" /usr/local/bin/helm
  rm -rf "$dir"
}

apply() { kubectl apply --server-side --field-manager=job-funnel-deploy --force-conflicts -f - >/dev/null; }

# cert-manager, and the issuer every service's certificate comes from. Unchanged, both are a no-op.
deploy_platform() {
  log "deploying cert-manager $CERT_MANAGER_VERSION"
  helm upgrade --install cert-manager cert-manager \
    --repo https://charts.jetstack.io --version "$CERT_MANAGER_VERSION" \
    --namespace cert-manager --create-namespace \
    --values "$VALUES_DIR/cert-manager.yaml" \
    --wait --timeout 5m --history-max 5

  log "deploying the platform"
  helm upgrade --install platform "$DEPLOY_DIR/charts/platform" \
    --namespace cert-manager \
    --values "$VALUES_DIR/platform.yaml" \
    --wait --timeout 2m --history-max 5
}

# Copies a release's parameters, under /job-funnel/<release>/, into its Secret, read with the node's
# role. Values go from Parameter Store to the cluster through files only this script can read, never
# through the command line or the command's output. A parameter removed from the store is removed
# from the Secret. The parameters named after the release must exist, or nothing is changed.
sync_secrets() {
  local release=$1 required=("${@:2}") dir key
  dir=$(mktemp -d)
  chmod 700 "$dir"

  aws ssm get-parameters-by-path --path "$PARAMETER_ROOT/$release" --with-decryption --output json \
    --query 'Parameters[].{Name: Name, Value: Value}' |
    python3 -c '
import json, os, re, sys
directory = sys.argv[1]
for parameter in json.load(sys.stdin) or []:
    name = parameter["Name"]
    key = name.rsplit("/", 1)[-1]
    if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", key):
        sys.exit(f"parameter {name}: {key} is not an environment variable name")
    path = os.path.join(directory, key)
    with open(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w") as file:
        file.write(parameter["Value"])
    print(key)
' "$dir" | sed 's/^/  secret: /'

  for key in "${required[@]}"; do
    if [[ ! -f "$dir/$key" ]]; then
      rm -rf "$dir"
      log "the parameter $PARAMETER_ROOT/$release/$key is required; see deploy/README.md"
      return 1
    fi
  done

  # A release without parameters still gets its Secret, empty, so the chart can always refer to it.
  local from_files=()
  if [[ -n "$(ls -A "$dir")" ]]; then
    from_files=(--from-file="$dir")
  fi
  kubectl create secret generic "$release-parameters" --namespace "$NAMESPACE" "${from_files[@]}" \
    --dry-run=client --output yaml | apply
  rm -rf "$dir"
}

# Prints which of the named parameters under /job-funnel/<release>/ are not in Parameter Store.
missing_parameters() {
  local release=$1
  aws ssm get-parameters-by-path --path "$PARAMETER_ROOT/$release" --output json \
    --query 'Parameters[].{Name: Name}' |
    python3 -c '
import json, sys
present = {parameter["Name"].rsplit("/", 1)[-1] for parameter in json.load(sys.stdin) or []}
print(" ".join(key for key in sys.argv[1:] if key not in present))
' "${@:2}"
}

secrets_checksum() {
  kubectl get secret "$1-parameters" --namespace "$NAMESPACE" --output jsonpath='{.data}' | sha256sum | cut -d' ' -f1
}

# SQL Server, on its persistent volume, and its hourly backup to the backup bucket, which is in the
# node's region (deploy/backups.md). Unchanged, it is a no-op; changed, the one pod is replaced,
# so SQL Server is down for the minute it takes to restart. Waits until it accepts connections, so
# the service's migrations, which run next, find it.
deploy_sql_server() {
  sync_secrets "$SQL_SERVER_RELEASE" "${SQL_SERVER_REQUIRED_PARAMETERS[@]}"
  log "deploying SQL Server"
  helm upgrade --install "$SQL_SERVER_RELEASE" "$DEPLOY_DIR/charts/$SQL_SERVER_RELEASE" \
    --namespace "$NAMESPACE" \
    --values "$VALUES_DIR/$SQL_SERVER_RELEASE.yaml" \
    --set-string "secrets.checksum=$(secrets_checksum "$SQL_SERVER_RELEASE")" \
    --set-string "backup.region=$AWS_REGION" \
    --atomic --wait --timeout 10m --history-max 5
}

# Alloy receives OTLP from the services in the namespace and sends it to Grafana Cloud. Without
# its parameters it is left as it is, or not installed, and the services' telemetry goes nowhere,
# which they tolerate: the deployment says so and goes on.
deploy_alloy() {
  local missing
  missing=$(missing_parameters "$ALLOY_RELEASE" "${ALLOY_REQUIRED_PARAMETERS[@]}")
  if [[ -n "$missing" ]]; then
    log "not deploying Alloy: missing parameters under $PARAMETER_ROOT/$ALLOY_RELEASE: $missing; see deploy/README.md"
    return 0
  fi

  sync_secrets "$ALLOY_RELEASE" "${ALLOY_REQUIRED_PARAMETERS[@]}"
  log "deploying Alloy $ALLOY_CHART_VERSION"
  helm upgrade --install "$ALLOY_RELEASE" alloy \
    --repo https://grafana.github.io/helm-charts --version "$ALLOY_CHART_VERSION" \
    --namespace "$NAMESPACE" \
    --values "$VALUES_DIR/$ALLOY_RELEASE.yaml" \
    --set-string "controller.podAnnotations.job-funnel/secrets-checksum=$(secrets_checksum "$ALLOY_RELEASE")" \
    --atomic --wait --timeout 5m --history-max 5
}

# Creates RabbitMQ's credentials the first time; afterwards they are left as they are, since the
# broker creates its user only on its first start. The password goes through a file only this
# script can read, never through the command line or the output.
ensure_rabbitmq_credentials() {
  if kubectl get secret "$RABBITMQ_CREDENTIALS" --namespace "$NAMESPACE" >/dev/null 2>&1; then
    return 0
  fi
  log "generating RabbitMQ's credentials"
  local dir
  dir=$(mktemp -d)
  chmod 700 "$dir"
  printf '%s' "$RABBITMQ_USER" >"$dir/RABBITMQ_DEFAULT_USER"
  python3 -c 'import secrets, sys; open(sys.argv[1], "w").write(secrets.token_hex(24))' "$dir/RABBITMQ_DEFAULT_PASS"
  kubectl create secret generic "$RABBITMQ_CREDENTIALS" --namespace "$NAMESPACE" --from-file="$dir" \
    --dry-run=client --output yaml | apply
  rm -rf "$dir"
}

# RabbitMQ, on its persistent volume. Unchanged, it is a no-op; changed, the one pod is replaced,
# and the services' events wait in their outboxes for the minute it takes. Waits until it accepts
# connections.
#
# Not --atomic, and not Helm's --wait: a StatefulSet does not replace a pod that is not ready,
# whether to apply an upgrade or a rollback, so either would wait on a broken pod until it timed
# out. A pod that is not ready is deleted instead, so that it starts from the current template on
# the same volume; a failed upgrade is rolled back the same way.
deploy_rabbitmq() {
  ensure_rabbitmq_credentials
  log "deploying RabbitMQ"
  helm upgrade --install "$RABBITMQ_RELEASE" "$DEPLOY_DIR/charts/$RABBITMQ_RELEASE" \
    --namespace "$NAMESPACE" \
    --values "$VALUES_DIR/$RABBITMQ_RELEASE.yaml" \
    --set-string "credentials.checksum=$(kubectl get secret "$RABBITMQ_CREDENTIALS" --namespace "$NAMESPACE" --output jsonpath='{.data}' | sha256sum | cut -d' ' -f1)" \
    --history-max 5
  if wait_for_rabbitmq; then
    return 0
  fi

  log "RabbitMQ did not become ready; its pod's last logs, then the rollback"
  kubectl logs "$RABBITMQ_RELEASE-0" --namespace "$NAMESPACE" --container rabbitmq --tail 40 || true
  if [[ "$(helm history "$RABBITMQ_RELEASE" --namespace "$NAMESPACE" --max 2 | tail -n +2 | wc -l)" -lt 2 ]]; then
    log "RabbitMQ's first release failed; nothing to roll back to"
    return 1
  fi
  helm rollback "$RABBITMQ_RELEASE" --namespace "$NAMESPACE" --history-max 5
  wait_for_rabbitmq || true
  return 1
}

# Replaces RabbitMQ's pod if it is not ready, then waits for the StatefulSet's rollout.
wait_for_rabbitmq() {
  if [[ "$(kubectl get pod "$RABBITMQ_RELEASE-0" --namespace "$NAMESPACE" --output jsonpath='{.status.containerStatuses[0].ready}' 2>/dev/null)" != true ]]; then
    kubectl delete pod "$RABBITMQ_RELEASE-0" --namespace "$NAMESPACE" --ignore-not-found --wait=false
  fi
  kubectl rollout status "statefulset/$RABBITMQ_RELEASE" --namespace "$NAMESPACE" --timeout 6m
}

# Creates MongoDB's credentials the first time; afterwards they are left as they are, since MongoDB
# creates its root user only on its first start, and the bootstrap creates Catalog's user only
# once. Hexadecimal, so they need no escaping in a connection string and suit a key file.
ensure_mongodb_credentials() {
  if kubectl get secret "$MONGODB_CREDENTIALS" --namespace "$NAMESPACE" >/dev/null 2>&1; then
    return 0
  fi
  log "generating MongoDB's credentials"
  local dir
  dir=$(mktemp -d)
  chmod 700 "$dir"
  printf '%s' root >"$dir/MONGO_INITDB_ROOT_USERNAME"
  printf '%s' "$MONGODB_CATALOG_USER" >"$dir/CATALOG_USERNAME"
  python3 -c '
import secrets, sys
directory = sys.argv[1]
for key, size in (("MONGO_INITDB_ROOT_PASSWORD", 24), ("CATALOG_PASSWORD", 24), ("keyfile", 48)):
    with open(f"{directory}/{key}", "w") as file:
        file.write(secrets.token_hex(size))
' "$dir"
  kubectl create secret generic "$MONGODB_CREDENTIALS" --namespace "$NAMESPACE" --from-file="$dir" \
    --dry-run=client --output yaml | apply
  rm -rf "$dir"
}

# MongoDB, on its persistent volume. Unchanged, it is a no-op; changed, the one pod is replaced.
# Then the bootstrap in the pod (charts/mongodb/templates/configmap.yaml) initiates the replica
# set the first time and creates Catalog's user; each step is a no-op once done.
deploy_mongodb() {
  ensure_mongodb_credentials
  log "deploying MongoDB"
  helm upgrade --install "$MONGODB_RELEASE" "$DEPLOY_DIR/charts/$MONGODB_RELEASE" \
    --namespace "$NAMESPACE" \
    --values "$VALUES_DIR/$MONGODB_RELEASE.yaml" \
    --set-string "credentials.checksum=$(kubectl get secret "$MONGODB_CREDENTIALS" --namespace "$NAMESPACE" --output jsonpath='{.data}' | sha256sum | cut -d' ' -f1)" \
    --atomic --wait --timeout 10m --history-max 5
  kubectl exec "$MONGODB_RELEASE-0" --namespace "$NAMESPACE" --container mongodb -- \
    mongosh --quiet --file /etc/job-funnel/bootstrap.js
  ensure_mongodb_dashboard_user
}

# Creates Dashboard's credentials the first time, then its user with read and write on its own
# database, or sets the user's password to the Secret's. The script goes to mongosh on standard
# input, so the password is on no command line; mongosh signs in as root from the pod's environment.
ensure_mongodb_dashboard_user() {
  if ! kubectl get secret "$MONGODB_DASHBOARD_CREDENTIALS" --namespace "$NAMESPACE" >/dev/null 2>&1; then
    log "generating Dashboard's MongoDB credentials"
    local dir
    dir=$(mktemp -d)
    chmod 700 "$dir"
    printf '%s' "$MONGODB_DASHBOARD_USER" >"$dir/DASHBOARD_USERNAME"
    python3 -c 'import secrets, sys; open(sys.argv[1], "w").write(secrets.token_hex(24))' "$dir/DASHBOARD_PASSWORD"
    kubectl create secret generic "$MONGODB_DASHBOARD_CREDENTIALS" --namespace "$NAMESPACE" --from-file="$dir" \
      --dry-run=client --output yaml | apply
    rm -rf "$dir"
  fi
  local password
  password=$(kubectl get secret "$MONGODB_DASHBOARD_CREDENTIALS" --namespace "$NAMESPACE" \
    --output jsonpath='{.data.DASHBOARD_PASSWORD}' | base64 --decode)
  # The password is hexadecimal, so it needs no escaping in the script.
  printf '%s\n' \
    'const admin = db.getSiblingDB("admin");' \
    'admin.auth(process.env.MONGO_INITDB_ROOT_USERNAME, process.env.MONGO_INITDB_ROOT_PASSWORD);' \
    "const user = \"$MONGODB_DASHBOARD_USER\", pwd = \"$password\";" \
    'if (admin.getUser(user) === null) {' \
    '  admin.createUser({ user, pwd, roles: [{ role: "readWrite", db: "dashboard" }] });' \
    '  print("created the user " + user);' \
    '} else {' \
    '  admin.updateUser(user, { pwd });' \
    '}' |
    kubectl exec --stdin "$MONGODB_RELEASE-0" --namespace "$NAMESPACE" --container mongodb -- \
      mongosh --quiet --file /dev/stdin
}

# Creates Redis's password the first time; afterwards it is left as it is.
ensure_redis_credentials() {
  if kubectl get secret "$REDIS_CREDENTIALS" --namespace "$NAMESPACE" >/dev/null 2>&1; then
    return 0
  fi
  log "generating Redis's credentials"
  local dir
  dir=$(mktemp -d)
  chmod 700 "$dir"
  python3 -c 'import secrets, sys; open(sys.argv[1], "w").write(secrets.token_hex(24))' "$dir/REDIS_PASSWORD"
  kubectl create secret generic "$REDIS_CREDENTIALS" --namespace "$NAMESPACE" --from-file="$dir" \
    --dry-run=client --output yaml | apply
  rm -rf "$dir"
}

# Redis keeps nothing on disk, so a changed chart or image replaces its pod with an empty cache;
# Dashboard computes from MongoDB meanwhile.
deploy_redis() {
  ensure_redis_credentials
  log "deploying Redis"
  helm upgrade --install "$REDIS_RELEASE" "$DEPLOY_DIR/charts/$REDIS_RELEASE" \
    --namespace "$NAMESPACE" \
    --values "$VALUES_DIR/$REDIS_RELEASE.yaml" \
    --set-string "credentials.checksum=$(kubectl get secret "$REDIS_CREDENTIALS" --namespace "$NAMESPACE" --output jsonpath='{.data}' | sha256sum | cut -d' ' -f1)" \
    --atomic --wait --timeout 5m --history-max 5
}

deploy_service() {
  sync_secrets "$RELEASE"
  log "deploying $RELEASE at $IMAGE_TAG"
  # The chart migrates the database first, in a Job Helm waits for. --atomic rolls back to the
  # running release when the migration fails or the new pods do not become ready in time, so a
  # failed deployment leaves the service running as it was and fails the pipeline.
  helm upgrade --install "$RELEASE" "$DEPLOY_DIR/charts/$RELEASE" \
    --namespace "$NAMESPACE" \
    --values "$VALUES_DIR/$RELEASE.yaml" \
    --set-string "image.repository=$IMAGE_REPOSITORY" \
    --set-string "image.tag=$IMAGE_TAG" \
    --set-string "ingress.host=$API_HOSTNAME" \
    --set-string "secrets.checksum=$(secrets_checksum "$RELEASE")" \
    --atomic --wait --timeout 10m --history-max 10

  kubectl get pods --namespace "$NAMESPACE" --selector "app.kubernetes.io/instance=$RELEASE"
}

wait_for_cluster
install_helm
deploy_platform
kubectl create namespace "$NAMESPACE" --dry-run=client --output yaml | apply
deploy_alloy
deploy_sql_server
deploy_rabbitmq
deploy_mongodb
deploy_redis
deploy_service
log "deployed $RELEASE at $IMAGE_TAG"
