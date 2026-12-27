#!/bin/bash
# Reports the outcome of a backup run to Grafana Cloud through Alloy, which alerts on it
# (deploy/alerts): sourced by backup.sh and upload.sh. Speaks OTLP over HTTP with bash's /dev/tcp,
# since neither SQL Server's image nor the AWS CLI's has curl. A report that cannot be sent is
# logged and otherwise ignored: the backup's own outcome is what fails the job.
#
# Inputs, from the environment:
#   TELEMETRY_ENDPOINT  Alloy's OTLP/HTTP receiver as host:port. Empty: nothing is reported.
#   DATABASE            the database backed up, such as Funnel; a label of every report

# The resource every report comes from: in Grafana Cloud, job="job-funnel/sql-server-backup".
report_resource() {
  printf '{"attributes":[{"key":"service.name","value":{"stringValue":"sql-server-backup"}},{"key":"service.namespace","value":{"stringValue":"job-funnel"}}]}'
}

# Posts the JSON body $2 to the path $1 of the endpoint. Gives up after ten seconds.
report_post() {
  local path=$1 body=$2 host port
  [[ -n "${TELEMETRY_ENDPOINT:-}" ]] || return 0
  host=${TELEMETRY_ENDPOINT%:*}
  port=${TELEMETRY_ENDPOINT##*:}
  # shellcheck disable=SC2016 # The inner script's variables are its own arguments.
  if ! timeout 10 bash -c '
    exec 3<>"/dev/tcp/$1/$2" || exit 1
    printf "POST %s HTTP/1.1\r\nHost: %s\r\nContent-Type: application/json\r\nContent-Length: %s\r\nConnection: close\r\n\r\n%s" \
      "$3" "$1" "${#4}" "$4" >&3
    read -r _ status _ <&3
    [[ "$status" == 2* ]]
  ' report "$host" "$port" "$path" "$body" 2>/dev/null; then
    echo "$(date -u +%FT%TZ) could not report to $TELEMETRY_ENDPOINT$path" >&2
  fi
  return 0
}

# One gauge data point: name, value, then attributes as key=value.
report_gauge() {
  local name=$1 value=$2 now attributes="" pair
  now=$(date +%s)
  for pair in "${@:3}"; do
    attributes+="${attributes:+,}{\"key\":\"${pair%%=*}\",\"value\":{\"stringValue\":\"${pair#*=}\"}}"
  done
  report_post /v1/metrics "{\"resourceMetrics\":[{\"resource\":$(report_resource),\"scopeMetrics\":[{\"scope\":{\"name\":\"job-funnel.backup\"},\"metrics\":[{\"name\":\"$name\",\"gauge\":{\"dataPoints\":[{\"asDouble\":$value,\"timeUnixNano\":\"${now}000000000\",\"attributes\":[$attributes]}]}}]}]}]}"
}

# One log record at ERROR, with the step that failed.
report_log() {
  local step=$1 message=$2 now
  now=$(date +%s)
  report_post /v1/logs "{\"resourceLogs\":[{\"resource\":$(report_resource),\"scopeLogs\":[{\"scope\":{\"name\":\"job-funnel.backup\"},\"logRecords\":[{\"timeUnixNano\":\"${now}000000000\",\"severityNumber\":17,\"severityText\":\"ERROR\",\"body\":{\"stringValue\":\"$message\"},\"attributes\":[{\"key\":\"step\",\"value\":{\"stringValue\":\"$step\"}},{\"key\":\"database\",\"value\":{\"stringValue\":\"${DATABASE:-}\"}}]}]}]}]}"
}

# The run backed up and uploaded everything: the time of the last success, which the staleness
# alert compares with now.
report_success() {
  report_gauge job_funnel_backup_last_success_timestamp_seconds "$(date +%s)" "database=${DATABASE:-}"
}

# A step failed, with the exit status: the failure alert names the step and the status.
report_failure() {
  local step=$1 status=$2
  report_gauge job_funnel_backup_failed 1 "database=${DATABASE:-}" "step=$step" "status=$status"
  report_log "$step" "the $step step of the backup of ${DATABASE:-the database} failed with status $status; kubectl -n job-funnel logs job/<the failed job> --all-containers"
}
