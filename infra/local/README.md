# Local sign-in with LocalStack

The owner's user pool of [`base/identity.tf`](../base/identity.tf), emulated on a developer's machine, so the sign-in pages, the authorization code flow with PKCE and the API's token checks run without AWS. It replaces `/dev/token` when the sign-in itself is what is being worked on; for everything else [`compose.yaml`](../../compose.yaml) alone is enough.

[`compose.localstack.yaml`](../../compose.localstack.yaml) adds LocalStack to the local environment and points the API at it. [`owner-pool.sh`](./owner-pool.sh) creates the pool each time LocalStack starts; nothing is kept between starts, so sign in again after one. If only LocalStack was restarted, the API refuses the first new token while it fetches the new keys.

## Setup

It needs a LocalStack plan that includes Cognito. In the `.env` at the root, which git ignores, next to `MSSQL_SA_PASSWORD` ([README](../../README.md#running-locally)):

| Variable | Value |
|---|---|
| `LOCALSTACK_AUTH_TOKEN` | Your token, from the [LocalStack console](https://app.localstack.cloud) |
| `OWNER_PASSWORD` | A password of your choice for the local owner: at least 14 characters, with lower case, upper case, a digit and a symbol. Without `$`, which compose would expand |

## Running

```sh
docker compose -f compose.yaml -f compose.localstack.yaml up --build
```

An emulator started by `lstk` uses the same port; stop it first with `lstk stop`.

To run the API outside its container, start only what it needs and use the `localstack` launch profile:

```sh
docker compose -f compose.yaml -f compose.localstack.yaml up -d --wait sql localstack
dotnet run --project src/funnel/JobFunnel.Funnel.Api --launch-profile localstack
```

The owner's subject is the one `/dev/token` uses, so both local sign-ins act for the same tenant.

| | |
|---|---|
| User | `owner@example.com`, with your `OWNER_PASSWORD` |
| Hosted UI, for the web app | `http://localhost.localstack.cloud:4566/_aws/cognito-idp` |
| App client | `funnel-local` |
| Callback | `http://localhost:4200/funnel/signed-in` |
