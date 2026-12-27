#!/bin/bash
# Creates or updates the owner's alerts in Grafana Cloud (deploy/README.md, Alerts): the folder
# "Job Funnel", the e-mail contact point "Job Funnel owner", and the rule group job-funnel of
# rules.json, whose rules notify that contact point. Running it again changes nothing that is
# already as described. Runs anywhere with bash, curl and jq; it needs no AWS access.
#
# Inputs, from the environment:
#   GRAFANA_URL      the stack's Grafana, such as https://<stack>.grafana.net
#   GRAFANA_TOKEN    a service account token with the Editor role; read from the environment only,
#                    never passed on a command line
#   ALERT_EMAIL      where the alerts go; several addresses are separated by ";"
#   API_HOSTNAME     the API's public host name, as in the repository variable
#   PROMETHEUS_DATASOURCE_UID
#                    optional: the stack's Prometheus data source; by default the one whose name
#                    ends in -prom, as Grafana Cloud names it
set -euo pipefail

: "${GRAFANA_URL:?}" "${GRAFANA_TOKEN:?}" "${ALERT_EMAIL:?}" "${API_HOSTNAME:?}"

RULES="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/rules.json"
FOLDER_UID=job-funnel
CONTACT_POINT_UID=job-funnel-owner
CONTACT_POINT_NAME="Job Funnel owner"

log() { echo "$(date -u +%FT%TZ) $*"; }

# Calls the Grafana API: method, path, then curl's other arguments. Prints the body and fails on an
# HTTP error, unless the status is one of ALLOWED_STATUSES. The token goes in a header read from a
# file descriptor, so it is on no command line.
grafana() {
  local method=$1 path=$2 response status
  response=$(mktemp)
  status=$(curl -sS --proto =https -o "$response" -w '%{http_code}' -X "$method" \
    -H @<(printf 'Authorization: Bearer %s\n' "$GRAFANA_TOKEN") \
    -H 'Content-Type: application/json' -H 'X-Disable-Provenance: true' \
    "${GRAFANA_URL%/}$path" "${@:3}")
  if [[ "$status" != 2* && " ${ALLOWED_STATUSES:-} " != *" $status "* ]]; then
    log "$method $path answered $status: $(cat "$response")" >&2
    rm -f "$response"
    return 1
  fi
  cat "$response"
  rm -f "$response"
}

prometheus_uid() {
  if [[ -n "${PROMETHEUS_DATASOURCE_UID:-}" ]]; then
    echo "$PROMETHEUS_DATASOURCE_UID"
    return
  fi
  local uid
  uid=$(grafana GET /api/datasources | jq -r '[.[] | select(.type == "prometheus" and (.name | endswith("-prom")))][0].uid // empty')
  if [[ -z "$uid" ]]; then
    log "no Prometheus data source named *-prom; set PROMETHEUS_DATASOURCE_UID" >&2
    return 1
  fi
  echo "$uid"
}

# The folder exists already when Grafana answers 409 or 412.
log "ensuring the folder Job Funnel"
ALLOWED_STATUSES="409 412" grafana POST /api/folders \
  --data "$(jq -n --arg uid "$FOLDER_UID" '{uid: $uid, title: "Job Funnel"}')" >/dev/null

log "ensuring the contact point $CONTACT_POINT_NAME"
contact_point=$(jq -n --arg uid "$CONTACT_POINT_UID" --arg name "$CONTACT_POINT_NAME" --arg to "$ALERT_EMAIL" \
  '{uid: $uid, name: $name, type: "email", settings: {addresses: $to, singleEmail: false}, disableResolveMessage: false}')
if grafana GET /api/v1/provisioning/contact-points | jq -e --arg uid "$CONTACT_POINT_UID" 'any(.[]; .uid == $uid)' >/dev/null; then
  grafana PUT "/api/v1/provisioning/contact-points/$CONTACT_POINT_UID" --data "$contact_point" >/dev/null
else
  grafana POST /api/v1/provisioning/contact-points --data "$contact_point" >/dev/null
fi

log "applying the rule group job-funnel"
group=$(jq --arg folder "$FOLDER_UID" --arg prometheus "$(prometheus_uid)" --arg receiver "$CONTACT_POINT_NAME" --arg host "$API_HOSTNAME" '
  .rules |= map(
    .folderUID = $folder
    | .ruleGroup = "job-funnel"
    | .notification_settings = {receiver: $receiver}
    | .annotations.summary |= sub("API_HOSTNAME"; $host)
    | .data |= map(if .datasourceUid == "PROMETHEUS_UID" then .datasourceUid = $prometheus else . end))
' "$RULES")
grafana PUT "/api/v1/provisioning/folder/$FOLDER_UID/rule-groups/job-funnel" --data "$group" >/dev/null
log "the alerts are in Grafana: ${GRAFANA_URL%/}/alerting/list"
