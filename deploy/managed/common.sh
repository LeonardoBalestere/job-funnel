#!/bin/bash
# What deploy.sh and teardown.sh share; sourced, never run.
# shellcheck disable=SC2034

log() { echo "$(date -u +%FT%TZ) $*"; }

# The Route 53 zone the host name is in: the longest of its parent domains that is a zone.
find_zone() {
  local domain=${API_HOSTNAME#*.} found
  while [[ "$domain" = *.* ]]; do
    found=$(aws route53 list-hosted-zones-by-name --dns-name "$domain" --max-items 1 \
      --query "HostedZones[?Name=='$domain.' && Config.PrivateZone==\`false\`].Id | [0]" --output text)
    if [[ -n "$found" && "$found" != None ]]; then
      echo "${found##*/}"
      return 0
    fi
    domain=${domain#*.}
  done
  log "no public Route 53 zone holds $API_HOSTNAME" >&2
  return 1
}

# The host name of the load balancer AWS made for Traefik, empty until it exists.
load_balancer() {
  kubectl get service traefik --namespace traefik --output jsonpath='{.status.loadBalancer.ingress[0].hostname}'
}

# Writes, or with DELETE removes, the CNAME from API_HOSTNAME to the load balancer.
change_host_name() {
  local action=$1 target=$2 zone
  zone=$(find_zone)
  aws route53 change-resource-record-sets --hosted-zone-id "$zone" --change-batch "$(jq -cn \
    --arg action "$action" --arg name "$API_HOSTNAME" --arg target "$target" \
    '{Changes: [{Action: $action, ResourceRecordSet: {Name: $name, Type: "CNAME", TTL: 60, ResourceRecords: [{Value: $target}]}}]}')" >/dev/null
}
