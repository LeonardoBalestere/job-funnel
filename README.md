# Job Funnel

A system for running a job search: postings found by a daily automated search or added by hand, the progress on each one, the skills those postings ask for, and how the search is performing.

It has one real user and a public, read-only demonstration mode with fictitious data.

## Documentation

- [Architecture](./docs/architecture.md): services, events, infrastructure and technology
- [Domain model](./docs/domain-model.md): fields, rules and scenarios
- [Context map](./CONTEXT-MAP.md): the vocabulary of each service
- [Decisions](./docs/adr/): why the system is built this way
- [Roadmap](./docs/roadmap.md): the order in which it is built
- [Quality gate](./docs/quality-gate.md): the checks a pull request must pass, and their setup
- [Infrastructure](./infra/README.md): the Terraform for the permanent environment, and how to apply it
- [Deployment](./deploy/README.md): how a merge to `main` reaches the cluster, and its setup

## Running locally

Requires the .NET 10 SDK, and Docker for the service-boundary tests, which start SQL Server with Testcontainers.

```sh
dotnet build
dotnet test
```

To run Funnel, in the Development environment and without AWS, put a SQL Server password of your choice in a `.env` file at the root (git ignores it), then start everything:

```sh
echo 'MSSQL_SA_PASSWORD=<password>' > .env
docker compose up --build
```

It starts SQL Server, runs `migrate` (schema and demonstration seed) and serves the API on `http://localhost:5024`. To run the API from the IDE or with `dotnet run` instead, start only the database with `docker compose up -d sql`, store its connection string once in the API's user secrets, then:

```sh
dotnet user-secrets --project src/funnel/JobFunnel.Funnel.Api set ConnectionStrings:Funnel 'Server=localhost,1433;Database=Funnel;User Id=sa;Password=<password>;TrustServerCertificate=True'
dotnet run --project src/funnel/JobFunnel.Funnel.Api -- migrate
dotnet run --project src/funnel/JobFunnel.Funnel.Api
```

`ASPNETCORE_ENVIRONMENT` picks the settings. `Development` reads `appsettings.Development.json`, which holds no secrets: the personal site at `http://localhost:4200` as the allowed origin and a fixed owner. The database password lives only in `.env` and the user secrets. With no Cognito pool configured (`Authentication:Authority` empty) it stands in for one: `POST /dev/token` returns an owner access token, valid for eight hours or until the API restarts (its signing key is made at start-up), that the write operations accept:

```sh
token=$(curl -s -X POST http://localhost:5024/dev/token | jq -r .access_token)
curl -s -H "Authorization: Bearer $token" http://localhost:5024/v1/opportunities
```

To sign in through an emulated Cognito pool instead, with its sign-in pages and PKCE, see [Local sign-in with LocalStack](./infra/local/README.md).

To use the real pool locally, set `Authentication__Authority`, `Authentication__ClientId` and `Tenancy__OwnerSubject` from `terraform output`; the local sign-in then turns off. Per-machine values go in `dotnet user-secrets --project src/funnel/JobFunnel.Funnel.Api set <key> <value>`, outside the repository, never in a committed file. Any other environment, `Production` by default, reads only `appsettings.json` and the environment variables the deployment sets, and never offers `/dev/token`.

Funnel answers `/health/live` and `/health/ready` for the Kubernetes probes, and `/health` with the result of every check; readiness includes SQL Server. `GET /v1/opportunities` lists the demonstration tenant's opportunities, and `/openapi/v1.json` is the API's contract. With the owner's token, `POST /v1/opportunities` registers a posting by hand, under the id derived from its normalized link ([Link normalization](./docs/domain-model.md#link-normalization)), and `GET` and `PUT /v1/opportunities/{id}/notes` read and replace an opportunity's notes. `POST /v1/opportunities/{id}/transitions` moves an opportunity to a later status, discards it with a reason, moves it back to an earlier status as a correction that voids the transitions it undoes, or reopens a discarded one to the status it had before, naming the `version` the list showed so that a change made meanwhile answers 409, and `GET /v1/opportunities/{id}/transitions` returns its history in order. The registration endpoint is provisional: phase 2 removes it and manual entry moves to Catalog ([ADR 0002](./docs/adr/0002-catalog-is-the-single-entry-point-for-postings.md)). The contract marks it `x-provisional`, which exempts it from the backward compatibility of `/v1` ([ADR 0011](./docs/adr/0011-web-app-lives-in-the-personal-site.md)). A schema change is a new EF Core migration:

```sh
dotnet tool restore
```

```sh
dotnet ef migrations add <Name> --project src/funnel/JobFunnel.Funnel.Infrastructure --output-dir Persistence/Migrations
```

A migration that creates a table adds it to the tenant isolation policy ([Funnel ADR 0001](./src/funnel/docs/adr/0001-tenant-isolation-through-row-level-security.md)).

To build and run its image:

```sh
docker build -f src/funnel/JobFunnel.Funnel.Api/Dockerfile -t funnel-api .
docker run --rm -p 8080:8080 funnel-api
```

## Status

Phase 1 is under way: Funnel is deployed by the pipeline, serves the demonstration tenant's opportunities from SQL Server, and lets the signed-in owner add postings by hand, keep notes on them, move them forward, discard them, correct a wrong change and reopen them. See the [roadmap](./docs/roadmap.md).
