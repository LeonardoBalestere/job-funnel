#!/bin/bash
# Tests of deploy/charts/sql-server/files/report.sh against a stand-in for Alloy's OTLP/HTTP
# receiver, which keeps each request's path and body. Run: deploy/charts/sql-server/files/tests/report_test.sh
set -uo pipefail

REPORT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/report.sh"
failures=0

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

# Starts the stand-in on a free port; answers $2 (200 by default) and appends "<path> <body>" to $1/requests.
start_receiver() {
  local root=$1 status=${2:-200}
  python3 -c '
import http.server, sys
root, status = sys.argv[1], int(sys.argv[2])
class Receiver(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"])).decode()
        with open(f"{root}/requests", "a") as file:
            file.write(f"{self.path} {body}\n")
        self.send_response(status)
        self.end_headers()
    def log_message(self, *args):
        pass
server = http.server.HTTPServer(("127.0.0.1", 0), Receiver)
with open(f"{root}/port", "w") as file:
    file.write(str(server.server_port))
server.serve_forever()
' "$root" "$status" &
  receiver=$!
  for _ in $(seq 50); do [[ -s "$root/port" ]] && break; sleep 0.1; done
}

report() {
  local root=$1
  shift
  # shellcheck disable=SC1090
  (source "$REPORT"; "$@") 2>"$root/errors"
}

valid_json_bodies() { python3 -c '
import json, sys
for line in open(sys.argv[1]):
    json.loads(line.split(" ", 1)[1])
' "$1/requests"; }

# --- A success ---------------------------------------------------------------------------------
root=$(mktemp -d)
start_receiver "$root"
TELEMETRY_ENDPOINT="127.0.0.1:$(cat "$root/port")" DATABASE=Funnel report "$root" report_success
check "a success is one metrics request" test "$(grep -c '^/v1/metrics ' "$root/requests")" -eq 1
check "it is the time of the last success, for the database" \
  grep -qE '"name":"job_funnel_backup_last_success_timestamp_seconds".*"asDouble":[0-9]{10},.*"key":"database","value":\{"stringValue":"Funnel"\}' "$root/requests"
check "it comes from the backup's service in the job-funnel namespace" \
  grep -qF '{"key":"service.name","value":{"stringValue":"sql-server-backup"}},{"key":"service.namespace","value":{"stringValue":"job-funnel"}}' "$root/requests"
check "its body is JSON" valid_json_bodies "$root"
kill "$receiver"
rm -rf "$root"

# --- A failure ---------------------------------------------------------------------------------
root=$(mktemp -d)
start_receiver "$root"
TELEMETRY_ENDPOINT="127.0.0.1:$(cat "$root/port")" DATABASE=Funnel report "$root" report_failure upload 1
check "a failure is a metric and a log record" \
  bash -c "grep -q '^/v1/metrics ' '$root/requests' && grep -q '^/v1/logs ' '$root/requests'"
check "the metric names the step and the status" \
  grep -qF '"key":"step","value":{"stringValue":"upload"}},{"key":"status","value":{"stringValue":"1"}}' "$root/requests"
check "the log record is an error naming the step" \
  grep -qE '"severityText":"ERROR","body":\{"stringValue":"the upload step of the backup of Funnel failed with status 1' "$root/requests"
check "its bodies are JSON" valid_json_bodies "$root"
kill "$receiver"
rm -rf "$root"

# --- When it cannot report ---------------------------------------------------------------------
root=$(mktemp -d)
start_receiver "$root" 500
TELEMETRY_ENDPOINT="127.0.0.1:$(cat "$root/port")" report "$root" report_success
status=$?
check "a refused report does not fail the run" test "$status" -eq 0
check "it is logged" grep -qF "could not report to 127.0.0.1:" "$root/errors"
kill "$receiver"
port=$(cat "$root/port")
TELEMETRY_ENDPOINT="127.0.0.1:$port" report "$root" report_failure backup 2
check "an unreachable receiver does not fail the run either" test "$?" -eq 0
rm -rf "$root"

root=$(mktemp -d)
report "$root" report_success
check "without an endpoint, nothing is reported or logged" test ! -s "$root/errors"
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
