#!/bin/bash
# Tests of deploy/pipeline/reminders.sh against stand-ins for the AWS CLI and Docker. Run:
# deploy/pipeline/tests/reminders_test.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/reminders.sh"
failures=0

# $1/ecr: "missing", "denied", "pushed" or "absent" (the repository exists without this tag).
# $1/lambda: "missing", "denied" or "exists".
make_stubs() {
  local root=$1
  mkdir -p "$root/bin"
  cat >"$root/bin/aws" <<STUB
#!/bin/bash
echo "aws \$*" >>"$root/calls"
case "\$1 \$2" in
  "sts get-caller-identity") echo 111122223333 ;;
  "ecr batch-get-image")
    case "\$(cat "$root/ecr")" in
      missing) echo "An error occurred (RepositoryNotFoundException) when calling the BatchGetImage operation" >&2; exit 254 ;;
      denied) echo "An error occurred (AccessDeniedException) when calling the BatchGetImage operation" >&2; exit 254 ;;
      pushed) echo 1 ;;
      *) echo 0 ;;
    esac ;;
  "ecr get-login-password") echo password ;;
  "lambda get-function")
    case "\$(cat "$root/lambda")" in
      missing) echo "An error occurred (ResourceNotFoundException) when calling the GetFunction operation" >&2; exit 254 ;;
      denied) echo "An error occurred (AccessDeniedException) when calling the GetFunction operation" >&2; exit 254 ;;
      *) echo job-funnel-reminders ;;
    esac ;;
  "lambda update-function-code") echo InProgress ;;
  "lambda wait") ;;
  *) echo "unexpected: \$*" >&2; exit 1 ;;
esac
STUB
  cat >"$root/bin/docker" <<STUB
#!/bin/bash
echo "docker \$*" >>"$root/calls"
[[ "\$1" = login ]] && cat >/dev/null
exit 0
STUB
  chmod +x "$root/bin/aws" "$root/bin/docker"
}

run() {
  local root=$1
  PATH="$root/bin:$PATH" LOCAL_IMAGE=reminders:abc IMAGE_TAG=abc FUNCTION=job-funnel-reminders AWS_REGION=us-east-1 \
    "$SCRIPT" >"$root/output" 2>&1 </dev/null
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

scenario() {
  local ecr=$1 lambda=$2 root
  root=$(mktemp -d)
  make_stubs "$root"
  echo "$ecr" >"$root/ecr"
  echo "$lambda" >"$root/lambda"
  touch "$root/calls"
  echo "$root"
}

for state in missing denied; do
  root=$(scenario "$state" missing)
  run "$root"
  status=$?
  check "a $state repository skips with a notice" "[ $status = 0 ] && grep -q '::notice::' '$root/output' && ! grep -q 'docker push' '$root/calls'"
done

root=$(scenario absent missing)
run "$root"
status=$?
check "the image is pushed even before the function exists" "[ $status = 0 ] && grep -q 'docker push 111122223333.dkr.ecr.us-east-1.amazonaws.com/job-funnel/reminders:abc' '$root/calls'"
check "a missing function is a notice, not a failure" "grep -q '::notice::job-funnel-reminders does not exist yet' '$root/output' && ! grep -q 'update-function-code' '$root/calls'"

root=$(scenario pushed exists)
run "$root"
status=$?
check "an image already pushed is not pushed again" "[ $status = 0 ] && ! grep -q 'docker push' '$root/calls'"
check "the function is updated to the image" "grep -q 'lambda update-function-code --function-name job-funnel-reminders --image-uri 111122223333.dkr.ecr.us-east-1.amazonaws.com/job-funnel/reminders:abc' '$root/calls'"

root=$(scenario absent denied)
run "$root"
check "a function the role may not see yet is a notice" "[ $? = 0 ] && grep -q '::notice::' '$root/output'"

[[ "$failures" = 0 ]] || { echo "$failures failed"; exit 1; }
echo "all passed"
