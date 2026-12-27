#!/bin/bash
# Deploys every service to the on-demand EKS cluster (#79, infra/managed), from the pipeline's runner
# with the deploy role: the cluster's API is reachable, so Helm runs here rather than on a node.
# It reuses deploy/node/deploy.sh, with this cluster's values and the demonstration's parameters
# under /job-funnel-demo, so the cluster serves the demonstration tenant alone.
#
# Inputs, from the environment:
#   CLUSTER_NAME       the cluster, job-funnel-demo
#   IMAGE_TAG          the commit whose images, already in infra/base's registry, are deployed
#   API_HOSTNAME       the demonstration API's host name, in the owner's Route 53 zone
#   AWS_REGION         the cluster's region, and the registry's
set -Eeuo pipefail

: "${CLUSTER_NAME:?}" "${IMAGE_TAG:?}" "${API_HOSTNAME:?}" "${AWS_REGION:?}"

TRAEFIK_CHART_VERSION=39.0.9
SERVICES=(funnel-api catalog-api catalog-worker dashboard-api)
DEPLOY_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
export AWS_DEFAULT_REGION="$AWS_REGION"

# shellcheck source=deploy/managed/common.sh
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"

apply() { kubectl apply --server-side --field-manager=job-funnel-deploy --force-conflicts -f - >/dev/null; }

# EKS creates no storage class; the data stores' volumes are gp3, deleted with their claims.
create_storage_class() {
  apply <<'YAML'
apiVersion: storage.k8s.io/v1
kind: StorageClass
metadata:
  name: gp3
  annotations:
    storageclass.kubernetes.io/is-default-class: "true"
provisioner: ebs.csi.aws.com
parameters:
  type: gp3
  encrypted: "true"
reclaimPolicy: Delete
volumeBindingMode: WaitForFirstConsumer
allowVolumeExpansion: true
YAML
}

# Traefik, the ingress controller k3s bundles on the single-node cluster, behind an AWS load balancer.
deploy_traefik() {
  log "deploying Traefik $TRAEFIK_CHART_VERSION"
  helm upgrade --install traefik traefik \
    --repo https://traefik.github.io/charts --version "$TRAEFIK_CHART_VERSION" \
    --namespace traefik --create-namespace \
    --set ingressClass.name=traefik --set ingressClass.isDefaultClass=true \
    --set service.type=LoadBalancer \
    --wait --timeout 10m --history-max 5
}

# Points the host name at the load balancer, so the certificate authority's HTTP challenge, and
# the site, reach Traefik.
point_host_name() {
  local target attempt
  for attempt in $(seq 30); do
    target=$(load_balancer)
    [[ -n "$target" ]] && break
    log "waiting for the load balancer ($attempt)"
    sleep 10
  done
  [[ -n "$target" ]] || { log "the load balancer has no address"; return 1; }

  log "pointing $API_HOSTNAME at $target"
  change_host_name UPSERT "$target"
}

log "using the cluster $CLUSTER_NAME"
aws eks update-kubeconfig --name "$CLUSTER_NAME" --region "$AWS_REGION" >/dev/null
create_storage_class
deploy_traefik
point_host_name

registry="$(aws sts get-caller-identity --query Account --output text).dkr.ecr.$AWS_REGION.amazonaws.com"
export IMAGE_TAG API_HOSTNAME AWS_REGION
export ENVIRONMENT=managed PARAMETER_ROOT=/job-funnel-demo INSTALL_HELM=false
export KUBECONFIG="${KUBECONFIG:-$HOME/.kube/config}"
for release in "${SERVICES[@]}"; do
  RELEASE="$release" IMAGE_REPOSITORY="$registry/job-funnel/$release" "$DEPLOY_DIR/node/deploy.sh"
done
log "the demonstration runs at https://$API_HOSTNAME"
