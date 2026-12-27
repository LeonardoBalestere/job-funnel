#!/bin/bash
# Tests of deploy/alerts/apply.sh against a stand-in for curl, which records each call and the
# body it sends, and answers as Grafana would. Run: deploy/alerts/tests/apply_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/apply.sh"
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

# The stand-in: "<method> <url>" per call in $root/calls, the --data body in $root/body.<n>, and
# the headers it was given, read from their files, in $root/headers. CONTACT_POINT_EXISTS makes the
# contact point exist; FOLDER_EXISTS makes the folder's creation answer 412.
make_stubs() {
  local root=$1
  mkdir -p "$root/bin"
  cat >"$root/bin/curl" <<STUB
#!/bin/bash
out="" method="" url="" data="" status=200
while [ \$# -gt 0 ]; do
  case "\$1" in
    -o) out=\$2; shift ;;
    -X) method=\$2; shift ;;
    -H) case "\$2" in @*) cat "\${2#@}" >>"$root/headers" ;; *) echo "\$2" >>"$root/headers" ;; esac; shift ;;
    --data) data=\$2; shift ;;
    -w|--proto) shift ;;
    -*) ;;
    *) url=\$1 ;;
  esac
  shift
done
echo "\$method \$url" >>"$root/calls"
n=\$(wc -l <"$root/calls")
[ -z "\$data" ] || printf '%s' "\$data" >"$root/body.\$n"
case "\$method \${url#https://stack.grafana.net}" in
  "GET /api/datasources") body='[{"type":"loki","name":"grafanacloud-stack-logs","uid":"logs1"},{"type":"prometheus","name":"grafanacloud-stack-prom","uid":"prom1"}]' ;;
  "GET /api/v1/provisioning/contact-points") if [ -n "\${CONTACT_POINT_EXISTS:-}" ]; then body='[{"uid":"job-funnel-owner"}]'; else body='[]'; fi ;;
  "POST /api/folders") body='{}'; [ -z "\${FOLDER_EXISTS:-}" ] || status=412 ;;
  *) body='{}' ;;
esac
[ -z "\${GRAFANA_FAILS:-}" ] || { status=500; body='{"message":"boom"}'; }
printf '%s' "\$body" >"\$out"
printf '%s' "\$status"
STUB
  chmod +x "$root/bin/curl"
}

run_apply() {
  local root=$1
  PATH="$root/bin:/usr/bin:/bin" GRAFANA_URL=https://stack.grafana.net GRAFANA_TOKEN=glsa_s3cret \
    ALERT_EMAIL=owner@example.com API_HOSTNAME=api.example.com "$SCRIPT" >"$root/output" 2>&1
}

json() { jq -e "$@" >/dev/null; }

rule_group_body() { grep -n 'PUT https://stack.grafana.net/api/v1/provisioning/folder/job-funnel/rule-groups/job-funnel' "$1/calls" | cut -d: -f1; }

# --- A first run -------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_apply "$root"
status=$?
check "a first run succeeds" test "$status" -eq 0
check "it creates the folder, the contact point and the rule group" \
  bash -c "grep -qx 'POST https://stack.grafana.net/api/folders' '$root/calls' && grep -qx 'POST https://stack.grafana.net/api/v1/provisioning/contact-points' '$root/calls' && grep -qx 'PUT https://stack.grafana.net/api/v1/provisioning/folder/job-funnel/rule-groups/job-funnel' '$root/calls'"
contact=$(grep -n 'POST https://stack.grafana.net/api/v1/provisioning/contact-points' "$root/calls" | cut -d: -f1)
check "the contact point e-mails the owner" \
  json '.type == "email" and .settings.addresses == "owner@example.com" and .uid == "job-funnel-owner"' "$root/body.$contact"
body="$root/body.$(rule_group_body "$root")"
check "the rule group holds the five rules" \
  json '[.rules[].uid] == ["job-funnel-api-down", "job-funnel-backup-failed", "job-funnel-backup-stale", "job-funnel-dead-letters", "job-funnel-no-ingestion"]' "$body"
check "only the ingestion alert is paused, until the search routine writes to the MCP server" \
  json '[.rules[] | select(.isPaused == true) | .uid] == ["job-funnel-no-ingestion"]' "$body"
check "every rule notifies the owner's contact point, in the folder" \
  json 'all(.rules[]; .notification_settings.receiver == "Job Funnel owner" and .folderUID == "job-funnel" and .ruleGroup == "job-funnel")' "$body"
check "every query runs on the stack's Prometheus" \
  json '[.rules[].data[] | select(.datasourceUid != "__expr__") | .datasourceUid] | unique == ["prom1"]' "$body"
check "the summary names the API host" \
  json '.rules[0].annotations.summary | startswith("https://api.example.com/health")' "$body"
check "the rules stay editable in Grafana" grep -qxF 'X-Disable-Provenance: true' "$root/headers"
check "the token is sent as a bearer token" grep -qxF 'Authorization: Bearer glsa_s3cret' "$root/headers"
check "the token is on no command line" bash -c "! grep -q 's3cret' '$root/calls'"
rm -rf "$root"

# --- A second run --------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
CONTACT_POINT_EXISTS=1 FOLDER_EXISTS=1 run_apply "$root"
status=$?
check "a second run succeeds, with the folder already there" test "$status" -eq 0
check "it updates the contact point rather than adding another" \
  bash -c "grep -qx 'PUT https://stack.grafana.net/api/v1/provisioning/contact-points/job-funnel-owner' '$root/calls' && ! grep -qx 'POST https://stack.grafana.net/api/v1/provisioning/contact-points' '$root/calls'"
rm -rf "$root"

# --- A failure -----------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
GRAFANA_FAILS=1 run_apply "$root"
check "an error from Grafana fails the run, with the answer" \
  bash -c "test $? -ne 0 && grep -q 'answered 500' '$root/output'"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
PATH="$root/bin:/usr/bin:/bin" GRAFANA_URL=https://stack.grafana.net GRAFANA_TOKEN=t API_HOSTNAME=a "$SCRIPT" >"$root/output" 2>&1
check "it refuses to run without the alert address" test "$?" -ne 0
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
