#!/bin/bash
# Tests of deploy/managed/deploy.sh against stand-ins for the AWS CLI, kubectl, Helm and the
# single-node deployment it reuses. Run: deploy/managed/tests/deploy_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/deploy.sh"
failures=0

# $1/balancer: the load balancer's host name, or empty while AWS is still creating it.
scenario() {
  local root
  root=$(mktemp -d)
  mkdir -p "$root/bin" "$root/deploy/managed" "$root/deploy/node"
  cp "$SCRIPT" "$(dirname "$SCRIPT")/common.sh" "$root/deploy/managed/"
  touch "$root/calls"
  echo "${1-lb-123.elb.amazonaws.com}" >"$root/balancer"
  cat >"$root/bin/aws" <<STUB
#!/bin/bash
echo "aws \$*" >>"$root/calls"
case "\$1 \$2" in
  "sts get-caller-identity") echo 111122223333 ;;
  "eks update-kubeconfig") ;;
  "route53 list-hosted-zones-by-name") echo /hostedzone/Z123 ;;
  "route53 change-resource-record-sets") ;;
  *) echo "unexpected: \$*" >&2; exit 1 ;;
esac
STUB
  cat >"$root/bin/kubectl" <<STUB
#!/bin/bash
echo "kubectl \$*" >>"$root/calls"
[[ "\$1" = apply ]] && cat >>"$root/applied"
[[ "\$1" = get ]] && cat "$root/balancer"
exit 0
STUB
  cat >"$root/bin/helm" <<STUB
#!/bin/bash
echo "helm \$*" >>"$root/calls"
STUB
  cat >"$root/bin/sleep" <<'STUB'
#!/bin/bash
STUB
  cat >"$root/deploy/node/deploy.sh" <<STUB
#!/bin/bash
echo "node \$RELEASE \$ENVIRONMENT \$PARAMETER_ROOT \$INSTALL_HELM \$IMAGE_REPOSITORY:\$IMAGE_TAG \$API_HOSTNAME" >>"$root/calls"
STUB
  chmod +x "$root"/bin/* "$root/deploy/node/deploy.sh" "$root/deploy/managed/deploy.sh"
  echo "$root"
}

run() {
  local root=$1
  PATH="$root/bin:$PATH" CLUSTER_NAME=job-funnel-demo IMAGE_TAG=abc API_HOSTNAME=demo.example.com \
    AWS_REGION=us-east-1 KUBECONFIG="$root/kubeconfig" \
    "$root/deploy/managed/deploy.sh" >"$root/output" 2>&1 </dev/null
}

check() {
  local name=$1 condition=$2
  if eval "$condition"; then
    echo "ok   $name"
  else
    echo "FAIL $name"
    failures=$((failures + 1))
  fi
}

root=$(scenario)
run "$root"
status=$?
check "it deploys" "[ $status = 0 ]"
check "it creates the gp3 storage class with the EBS CSI driver" "grep -q 'provisioner: ebs.csi.aws.com' '$root/applied' && grep -q 'type: gp3' '$root/applied'"
check "it deploys a pinned Traefik behind a load balancer" "grep -q 'helm upgrade --install traefik traefik .*--version 39.0.9' '$root/calls' && grep -q 'service.type=LoadBalancer' '$root/calls'"
check "it points the host name at the load balancer" "grep -q 'route53 change-resource-record-sets --hosted-zone-id Z123 .*demo.example.com.*lb-123.elb.amazonaws.com' '$root/calls'"
check "it deploys the four services with the demonstration's parameters" "[ \$(grep -c '^node .* managed /job-funnel-demo false ' '$root/calls') = 4 ]"
check "it deploys the images of the commit from infra/base's registry" "grep -q '^node funnel-api .* 111122223333.dkr.ecr.us-east-1.amazonaws.com/job-funnel/funnel-api:abc demo.example.com' '$root/calls'"
check "Traefik comes before the services" "[ \$(grep -n 'helm upgrade --install traefik' '$root/calls' | cut -d: -f1) -lt \$(grep -n '^node ' '$root/calls' | head -1 | cut -d: -f1) ]"

root=$(scenario "")
run "$root"
status=$?
check "a load balancer that never gets an address fails the deployment" "[ $status != 0 ] && ! grep -q '^node ' '$root/calls' && grep -q 'no address' '$root/output'"

if [[ "$failures" -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
