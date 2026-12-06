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

To run Funnel, start SQL Server, migrate and seed the database, then start the API:

```sh
docker run -d --name funnel-sql -p 1433:1433 -e ACCEPT_EULA=Y -e MSSQL_PID=Express -e 'MSSQL_SA_PASSWORD=<password>' mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04
```

```sh
export ConnectionStrings__Funnel='Server=localhost;Database=Funnel;User Id=sa;Password=<password>;TrustServerCertificate=True'
```

```sh
dotnet run --project src/funnel/JobFunnel.Funnel.Api -- migrate
```

```sh
dotnet run --project src/funnel/JobFunnel.Funnel.Api
```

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
