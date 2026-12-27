#!/bin/bash
# Tests of deploy/recovery/recovery.sh and of deploy/node/recovery.sh, which it sends to the node,
# against a stand-in for the AWS CLI that plays EC2, the auto scaling group and the node: it runs
# the command it is sent, with stand-ins for what the node has. Run:
# deploy/recovery/tests/recovery_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/recovery.sh"
OWNER_TENANT=11111111-2222-4333-8444-555555555555
DEMONSTRATION_TENANT=d3e0f1a2-5b6c-4d7e-8f90-a1b2c3d4e5f6
failures=0
# The tests set their own.
unset TENANTS DATABASE

# The world the stand-ins answer from, as files under $1:
#   running            the id of the running node; terminating it puts the replacement there
#   describe-<id>      the zone, address, type and launch time of an instance
#   volumes-<id>       the data volumes attached to an instance
#   fingerprint        what SQL Server prints for the data; fingerprint-after, when present,
#                      replaces it at the interruption
#   cluster            the cluster's node and its uid; cluster-after replaces it likewise
#   unhealthy          when present, the API is not healthy before the interruption
make_stubs() {
  local root=$1
  mkdir -p "$root/bin" "$root/node-bin"
  echo i-old >"$root/running"
  echo "us-east-1a 203.0.113.7 m7i-flex.large 2026-12-01T10:00:00+00:00" >"$root/describe-i-old"
  echo "us-east-1a 203.0.113.7 m7i-flex.large 2026-12-08T10:00:00+00:00" >"$root/describe-i-new"
  echo vol-data >"$root/volumes-i-old"
  echo vol-data >"$root/volumes-i-new"
  echo "fingerprint: cluster Node job-funnel uid node-uid-1" >"$root/cluster"
  cat >"$root/fingerprint" <<FINGERPRINT
fingerprint: funnel.Opportunities tenant $OWNER_TENANT rows 16 sha256 AAAA
fingerprint: funnel.Opportunities tenant $DEMONSTRATION_TENANT rows 3 sha256 BBBB
fingerprint: dbo.__EFMigrationsHistory rows 1 sha256 CCCC
FINGERPRINT

  cat >"$root/bin/aws" <<STUB
#!/bin/bash
echo "aws \$*" >>"$root/calls"
instance_of() { sed -E 's/.*(i-[a-z]+).*/\1/' <<<"\$*"; }
case "\$1 \$2" in
  "ec2 describe-instances")
    case "\$*" in
      *--instance-ids*) cat "$root/describe-\$(instance_of "\$*")" ;;
      *) cat "$root/running" ;;
    esac ;;
  "ec2 describe-volumes") cat "$root/volumes-\$(instance_of "\$*")" ;;
  "ec2 terminate-instances")
    echo i-new >"$root/running"
    touch "$root/interrupted"
    [ -e "$root/fingerprint-after" ] && cp "$root/fingerprint-after" "$root/fingerprint"
    [ -e "$root/cluster-after" ] && cp "$root/cluster-after" "$root/cluster"
    exit 0 ;;
  "ssm get-parameter") echo "$OWNER_TENANT" ;;
  "ssm send-command")
    for arg in "\$@"; do case "\$arg" in file://*) cp "\${arg#file://}" "$root/parameters.json" ;; esac; done
    # Runs the command as the node would, and keeps its result for get-command-invocation.
    jq -r '.commands[0]' "$root/parameters.json" >"$root/command.sh"
    if PATH="$root/node-bin:/usr/bin:/bin" sh "$root/command.sh" >"$root/node-output" 2>&1; then
      echo Success >"$root/status"
    else
      echo Failed >"$root/status"
    fi
    echo command-1 ;;
  "ssm get-command-invocation")
    case "\$*" in
      *"--query Status"*) cat "$root/status" ;;
      *) cat "$root/node-output" ;;
    esac ;;
esac
STUB

  # The API: healthy, then gone at the interruption for one request, then healthy again.
  cat >"$root/bin/curl" <<STUB
#!/bin/bash
echo "curl \$*" >>"$root/calls"
[ -e "$root/unhealthy" ] && exit 7
if [ -e "$root/interrupted" ] && [ ! -e "$root/seen-down" ]; then
  touch "$root/seen-down"
  exit 7
fi
echo Healthy
STUB

  # On the node: the cluster, SQL Server's pod and the node's own memory.
  cat >"$root/node-bin/kubectl" <<STUB
#!/bin/bash
echo "kubectl \$*" >>"$root/node-calls"
case "\$*" in
  "top pods"*)
    echo "job-funnel    funnel-api-5d8f7c9b6-abcde    2m    118Mi"
    echo "job-funnel    sql-server-0                  9m    1480Mi"
    # A pod using less than a MiB, as svclb-traefik does, is reported at 0.
    echo "kube-system   svclb-traefik-x1y2z           0m    0Mi" ;;
  exec*) cat >"$root/sql"; cat "$root/fingerprint" ;;
  "get job"*) echo Complete ;;
  "get nodes,persistentvolumes"*) cat "$root/cluster" ;;
  "get nodes"*) echo "job-funnel   Ready   control-plane   9d" ;;
esac
STUB
  # Used memory is total less available: 3000 MiB, then 3400, then 3000 again.
  cat >"$root/node-bin/free" <<STUB
#!/bin/bash
echo x >>"$root/free-calls"
available=4700
[ "\$(wc -l <"$root/free-calls")" -eq 2 ] && available=4300
echo "               total        used        free      shared  buff/cache   available"
echo "Mem:            7700        2800         900          10        4000        \$available"
echo "Swap:              0           0           0"
STUB
  printf '#!/bin/bash\necho "204800 mssql"; echo "102400 k3s-server"; echo "102400 k3s-server"\n' >"$root/node-bin/ps"
  printf '#!/bin/bash\necho "2026-12-08 10:01:00"\n' >"$root/node-bin/uptime"
  printf '#!/bin/bash\nexit 0\n' >"$root/bin/sleep"
  cp "$root/bin/sleep" "$root/node-bin/sleep"
  chmod +x "$root/bin/"* "$root/node-bin/"*
}

run_recovery() {
  local root=$1
  shift
  PATH="$root/bin:/usr/bin:/bin" AWS_REGION=us-east-1 API_HOSTNAME=api.example.com \
    "$SCRIPT" "$@" >"$root/output" 2>&1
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

line_of() { grep -nF -- "$2" "$1" | head -n 1 | cut -d: -f1; }

# --- A measurement ------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_recovery "$root" measure
status=$?
check "a measurement succeeds" test "$status" -eq 0
check "it runs on the running node, as a shell script" \
  grep -qF "ssm send-command --instance-ids i-old --document-name AWS-RunShellScript" "$root/calls"
check "the node's memory in use is its total less what is available" \
  grep -qE "node, of 7700: used +3000 +3000" "$root/output"
check "with what is left of it" grep -qE "node: left +4700 +4700" "$root/output"
check "each pod's memory is listed" grep -qE "job-funnel/sql-server-0 +1480 +1480" "$root/output"
check "and the pods' total" grep -qE "all pods +1598 +1598" "$root/output"
check "a pod using 0 MiB is listed at 0" grep -qE "kube-system/svclb-traefik-x1y2z +0 +0" "$root/output"
check "and the summary goes on to the requests and limits" grep -qF "What each pod asks for" "$root/output"
check "the node's processes are added up by name" grep -qE "^ +200 k3s-server" "$root/output"
check "one sample is taken unless asked for more" test "$(wc -l <"$root/free-calls")" -eq 1
rm -rf "$root"

# --- A measurement over time --------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_recovery "$root" measure --for 2
status=$?
check "a measurement over time succeeds" test "$status" -eq 0
check "it reports the lowest and the highest memory in use" \
  grep -qE "node, of 7700: used +3000 +3400" "$root/output"
check "and the least and the most left" grep -qE "node: left +4300 +4700" "$root/output"
rm -rf "$root"

# --- The state of the node ----------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_recovery "$root" state
status=$?
check "reading the state succeeds" test "$status" -eq 0
check "it shows the cluster's node" grep -qF "job-funnel   Ready" "$root/output"
check "and the data's fingerprint" grep -qF "funnel.Opportunities tenant $OWNER_TENANT rows 16" "$root/output"
check "the fingerprint covers the owner's tenant and the demonstration's" \
  grep -qF "Tenants=$DEMONSTRATION_TENANT,$OWNER_TENANT" "$root/node-calls"
check "and reads the database, changing nothing" \
  bash -c "! grep -qiE '^\s*(INSERT INTO \[|UPDATE|DELETE|ALTER|DROP|CREATE)' '$root/sql'"
rm -rf "$root"

root=$(mktemp -d)
make_stubs "$root"
TENANTS="not-a-tenant" run_recovery "$root" state
status=$?
check "a tenant that is not an id fails" test "$status" -ne 0
check "before it reaches SQL Server" bash -c "! grep -q '^kubectl exec' '$root/node-calls'"
rm -rf "$root"

# --- An interruption the system recovers from ---------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_recovery "$root" interrupt
status=$?
check "an interruption the system recovers from succeeds" test "$status" -eq 0
check "it terminates the node's instance" grep -qF "ec2 terminate-instances --instance-ids i-old" "$root/calls"
check "after taking a backup" grep -qF "kubectl create job" "$root/node-calls"
check "and only once the backup and the fingerprint are in hand" \
  test "$(grep -c 'ssm send-command' <(sed -n "1,$(line_of "$root/calls" 'ec2 terminate-instances')p" "$root/calls"))" -eq 2
check "it reports the replacement" grep -qE "^Replacement i-new \(m7i-flex.large\) launched after " "$root/output"
check "and how long the API was away" \
  grep -qE "^The API stopped answering after [0-9]+ s and was healthy again after [0-9]+ s" "$root/output"
check "the zone is as before" grep -qF "Availability zone: us-east-1a, as before" "$root/output"
check "the fixed address is as before" grep -qF "Fixed address: 203.0.113.7, as before" "$root/output"
check "the data volume is as before" grep -qF "Data volume: vol-data, as before" "$root/output"
check "the cluster and the data are as before" \
  grep -qF "Cluster and data: 4 fingerprints of the cluster and of Funnel, each as before" "$root/output"
check "the fingerprint after comes from the replacement" \
  grep -qF "ssm send-command --instance-ids i-new" "$root/calls"
rm -rf "$root"

# --- Data that did not survive ------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
sed 's/rows 16 sha256 AAAA/rows 15 sha256 DDDD/' "$root/fingerprint" >"$root/fingerprint-after"
run_recovery "$root" interrupt
status=$?
check "data that changed over the interruption fails the drill" test "$status" -ne 0
check "and the drill says so" grep -qF "ERROR: Cluster and data: the fingerprint of the cluster or of Funnel changed" "$root/output"
check "with the rows that differ" grep -qF "rows 15 sha256 DDDD" "$root/output"
rm -rf "$root"

# --- A node that joined as a new one ------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo "fingerprint: cluster Node job-funnel uid node-uid-2" >"$root/cluster-after"
run_recovery "$root" interrupt
status=$?
check "a replacement that did not take over the cluster's node fails the drill" test "$status" -ne 0
check "with the node that differs" grep -qF "uid node-uid-2" "$root/output"
rm -rf "$root"

# --- A replacement elsewhere, without the address or the volume ---------------------------------
root=$(mktemp -d)
make_stubs "$root"
echo "us-east-1b 198.51.100.9 m7i-flex.large 2026-12-08T10:00:00+00:00" >"$root/describe-i-new"
: >"$root/volumes-i-new"
run_recovery "$root" interrupt
status=$?
check "a replacement that is not where the node was fails the drill" test "$status" -ne 0
check "for its zone" grep -qF "ERROR: Availability zone: us-east-1b, was us-east-1a" "$root/output"
check "for its address" grep -qF "ERROR: Fixed address: 198.51.100.9, was 203.0.113.7" "$root/output"
check "and for its data volume" grep -qF "ERROR: Data volume: none, was vol-data" "$root/output"
rm -rf "$root"

# --- A system that is not healthy to begin with -------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
touch "$root/unhealthy"
run_recovery "$root" interrupt
status=$?
check "a system that is not healthy is not interrupted" test "$status" -ne 0
check "nothing is terminated" bash -c "! grep -q 'terminate-instances' '$root/calls'"
rm -rf "$root"

# --- A backup that fails ------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
sed -i 's/"get job"\*) echo Complete ;;/"get job"*) echo Failed ;;/' "$root/node-bin/kubectl"
run_recovery "$root" interrupt
status=$?
check "without a backup the node is not interrupted" test "$status" -ne 0
check "nothing is terminated then either" bash -c "! grep -q 'terminate-instances' '$root/calls'"
rm -rf "$root"

# --- An owner's tenant that cannot be read ------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
sed -i 's/"ssm get-parameter") echo .* ;;/"ssm get-parameter") exit 254 ;;/' "$root/bin/aws"
run_recovery "$root" state
status=$?
check "without the owner's tenant there is no fingerprint" test "$status" -ne 0
check "and nothing is sent to the node" bash -c "! grep -q 'send-command' '$root/calls'"
rm -rf "$root"

# --- Usage --------------------------------------------------------------------------------------
root=$(mktemp -d)
make_stubs "$root"
run_recovery "$root" measure --for soon
status=$?
check "a duration that is not a number of seconds is refused" test "$status" -eq 2
check "and nothing is sent" test ! -e "$root/calls"
run_recovery "$root" measure --for 08
status=$?
check "nor is one with a leading zero" test "$status" -eq 2
rm -rf "$root"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
