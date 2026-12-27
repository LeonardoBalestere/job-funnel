#!/usr/bin/env bash
# Runs inside LocalStack when it starts (compose.localstack.yaml) and creates the owner's user pool:
# the one of ../base/identity.tf, with what has to differ locally. The IDs are fixed, so nothing has
# to be copied into the API or the web app and nothing has to be kept between starts; the callbacks
# are on the local site; and a password flow exists to get a token from the command line. Keep the
# rest in step with that file.
set -euo pipefail

pool=us-east-1_jobfunnel
# The client and the owner's subject of appsettings.Development.json.
client=funnel-local
subject=00000000-0000-4000-8000-00000000d0e0
email=owner@example.com
site=http://localhost:4200

# LocalStack accepts any credentials, and the endpoint is the only place they go.
export AWS_ACCESS_KEY_ID=test AWS_SECRET_ACCESS_KEY=test AWS_DEFAULT_REGION=us-east-1
cognito() { aws --endpoint-url http://localhost:4566 cognito-idp "$@"; }

# LocalStack takes the pool's ID from the _custom_id_ tag, and the client's from its name.
cognito create-user-pool \
  --pool-name job-funnel \
  --user-pool-tags "_custom_id_=$pool" \
  --username-attributes email \
  --auto-verified-attributes email \
  --admin-create-user-config AllowAdminCreateUserOnly=true \
  --policies 'PasswordPolicy={MinimumLength=14,RequireLowercase=true,RequireUppercase=true,RequireNumbers=true,RequireSymbols=true,TemporaryPasswordValidityDays=3}' \
  --account-recovery-setting 'RecoveryMechanisms=[{Name=verified_email,Priority=1}]' \
  >/dev/null

cognito set-user-pool-mfa-config \
  --user-pool-id "$pool" \
  --mfa-configuration OPTIONAL \
  --software-token-mfa-configuration Enabled=true \
  >/dev/null

# The URLs go as JSON lists: the AWS CLI would fetch a value that starts with http.
cognito create-user-pool-client \
  --user-pool-id "$pool" \
  --client-name "_custom_id_:$client" \
  --no-generate-secret \
  --allowed-o-auth-flows-user-pool-client \
  --allowed-o-auth-flows code \
  --allowed-o-auth-scopes openid email \
  --supported-identity-providers COGNITO \
  --callback-urls "[\"$site/funnel/signed-in\"]" \
  --logout-urls "[\"$site/funnel\"]" \
  --explicit-auth-flows ALLOW_REFRESH_TOKEN_AUTH ALLOW_ADMIN_USER_PASSWORD_AUTH \
  --prevent-user-existence-errors ENABLED \
  --enable-token-revocation \
  --access-token-validity 60 \
  --id-token-validity 60 \
  --refresh-token-validity 7 \
  --token-validity-units AccessToken=minutes,IdToken=minutes,RefreshToken=days \
  >/dev/null

cognito admin-create-user \
  --user-pool-id "$pool" \
  --username "$email" \
  --message-action SUPPRESS \
  --user-attributes "Name=sub,Value=$subject" "Name=email,Value=$email" Name=email_verified,Value=true \
  >/dev/null

cognito admin-set-user-password \
  --user-pool-id "$pool" --username "$email" --password "$OWNER_PASSWORD" --permanent

echo "The owner's user pool $pool is ready."
