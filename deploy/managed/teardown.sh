#!/bin/bash
# Removes what the cluster created outside Terraform, before `terraform destroy` in infra/managed:
# the data stores' EBS volumes (deleting the namespace deletes their claims, and with them the
# volumes), Traefik's load balancer, which would keep the VPC from being deleted, and the host name.
#
# Inputs, from the environment: CLUSTER_NAME, API_HOSTNAME, AWS_REGION.
set -Eeuo pipefail

: "${CLUSTER_NAME:?}" "${API_HOSTNAME:?}" "${AWS_REGION:?}"
export AWS_DEFAULT_REGION="$AWS_REGION"

# shellcheck source=deploy/managed/common.sh
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"

aws eks update-kubeconfig --name "$CLUSTER_NAME" --region "$AWS_REGION" >/dev/null

target=$(load_balancer 2>/dev/null || true)

log "deleting the services and their data"
kubectl delete namespace job-funnel --ignore-not-found --wait=true --timeout=10m
log "deleting Traefik and its load balancer"
helm uninstall traefik --namespace traefik --wait --timeout 10m 2>/dev/null || true
kubectl delete namespace traefik --ignore-not-found --wait=true --timeout=5m

if [[ -n "$target" ]]; then
  log "removing $API_HOSTNAME"
  change_host_name DELETE "$target" || true
fi

log "the cluster holds nothing outside Terraform: run terraform destroy in infra/managed"
