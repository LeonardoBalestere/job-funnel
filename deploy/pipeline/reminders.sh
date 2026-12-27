#!/usr/bin/env bash
# Pushes the Reminders function's image and makes it the function's code (deploy/README.md,
# Reminders). Each step that needs something the owner has not applied yet (the registry's
# reminders repository, the function) is skipped with a note rather than failing the pipeline.
set -euo pipefail

: "${LOCAL_IMAGE:?}" "${IMAGE_TAG:?}" "${FUNCTION:?}" "${AWS_REGION:?}"

account=$(aws sts get-caller-identity --query Account --output text)
registry="$account.dkr.ecr.$AWS_REGION.amazonaws.com"
repository="job-funnel/reminders"
image="$registry/$repository:$IMAGE_TAG"
errors=$(mktemp)
trap 'rm -f "$errors"' EXIT

if ! pushed=$(aws ecr batch-get-image --repository-name "$repository" --image-ids "imageTag=$IMAGE_TAG" \
  --query 'length(images)' --output text 2>"$errors"); then
  # Before infra/base is applied, the repository is missing, or the deploy role may not read it yet.
  if grep -qE 'RepositoryNotFoundException|AccessDeniedException' "$errors"; then
    echo "::notice::$repository is not there for the pipeline yet: apply infra/base (deploy/README.md, Reminders)."
    exit 0
  fi
  cat "$errors" >&2
  exit 1
fi

if [[ "$pushed" = 0 ]]; then
  aws ecr get-login-password | docker login --username AWS --password-stdin "$registry"
  docker tag "$LOCAL_IMAGE" "$image"
  docker push "$image"
else
  echo "$image is already in the registry"
fi

if ! aws lambda get-function --function-name "$FUNCTION" --query 'Configuration.FunctionName' --output text >/dev/null 2>"$errors"; then
  # Missing while var.reminders is null; before infra/base is applied, the role may not look yet.
  if grep -qE 'ResourceNotFoundException|AccessDeniedException' "$errors"; then
    echo "::notice::$FUNCTION does not exist yet; $image is ready for it. Set var.reminders with image_tag = \"$IMAGE_TAG\" and apply infra/base."
    exit 0
  fi
  cat "$errors" >&2
  exit 1
fi

aws lambda update-function-code --function-name "$FUNCTION" --image-uri "$image" --query 'LastUpdateStatus' --output text
aws lambda wait function-updated-v2 --function-name "$FUNCTION"
echo "$FUNCTION runs $image"
