# Local sign-in with LocalStack

The owner's user pool of [`base/identity.tf`](../base/identity.tf), emulated on a developer's machine, so the sign-in pages, the authorization code flow with PKCE and the API's token checks run without AWS. It replaces `/dev/token` when the sign-in itself is what is being worked on; for everything else `/dev/token` is enough.

Needs Docker, Terraform 1.11 or later, the AWS CLI and [`lstk`](https://docs.localstack.cloud/aws/developer-tools/running-localstack/lstk/) signed in (`lstk login`) with a LocalStack plan that includes Cognito.

## Once per machine

In the file `lstk config path` names, set `env = ["job-funnel"]` in the `[[containers]]` block and add at the end:

```toml
[env.job-funnel]
# Keep the pool, its keys and its user between restarts.
PERSISTENCE = "1"
# The web app exchanges its code for a token from this origin.
EXTRA_CORS_ALLOWED_ORIGINS = "http://localhost:4200"
# Load Cognito at startup: until it loads, its sign-in pages and keys answer 404. The other
# services still load on first use.
SERVICES = "cognito-idp"
EAGER_SERVICE_LOADING = "1"
STRICT_SERVICE_LOADING = "0"
```

Choose the local owner's password in `infra/local/terraform.tfvars`, which git ignores; `terraform.tfvars.example` shows its shape. Then start LocalStack and create the pool:

```sh
cp infra/local/terraform.tfvars.example infra/local/terraform.tfvars
lstk start
terraform -chdir=infra/local init
terraform -chdir=infra/local apply
```

The provider has fake credentials and only LocalStack's endpoints, so this stack cannot reach an AWS account. Its state is local and ignored by git. Run `apply` again after `lstk reset`.

## Every time

With `MSSQL_SA_PASSWORD` set as for any local run ([README](../../README.md#running-locally)):

```sh
lstk start
docker compose -f compose.yaml -f compose.localstack.yaml up --build
```

To run or debug the API from the IDE or with `dotnet run` instead, use the `localstack` launch profile, with LocalStack and the database started first:

```sh
lstk start
docker compose up -d --wait sql
dotnet run --project src/funnel/JobFunnel.Funnel.Api --launch-profile localstack
```

`lstk start` does nothing when LocalStack is already running and returns when it is ready, so it can be a step the IDE runs before launching. The app client and the owner's subject are the ones `appsettings.Development.json` already has, so both local sign-ins act for the same tenant.

| | |
|---|---|
| User | `owner@example.com` |
| Password | the `owner_password` you chose |
| Hosted UI, for the web app | `http://localhost.localstack.cloud:4566/_aws/cognito-idp` |
| App client | `funnel-local` |
| Callback | `http://localhost:4200/funnel/signed-in` |

For a token without a browser:

```sh
aws --profile localstack cognito-idp admin-initiate-auth \
  --user-pool-id us-east-1_jobfunnel --client-id funnel-local \
  --auth-flow ADMIN_USER_PASSWORD_AUTH \
  --auth-parameters USERNAME=owner@example.com,PASSWORD=<password> \
  --query AuthenticationResult.AccessToken --output text
```

`lstk setup aws` creates that profile.
