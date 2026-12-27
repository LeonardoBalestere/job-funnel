# Deployment

A merge to `main` puts the Funnel API, and then Catalog's API and worker, live on the single-node k3s cluster of [ADR 0010](../docs/adr/0010-single-node-k3s-with-in-cluster-data-stores.md). There is one environment and no staging.

| Path | What it holds |
|---|---|
| [`charts/funnel-api/`](./charts/funnel-api) | The Funnel API: Deployment, Service, Ingress and the HTTP-to-HTTPS redirect |
| [`charts/platform/`](./charts/platform) | What every service shares on top of cert-manager: the Let's Encrypt `ClusterIssuer` |
| [`charts/catalog-api/`](./charts/catalog-api), [`charts/catalog-worker/`](./charts/catalog-worker) | Catalog's API, on the API host's `/v1/postings` and `/v1/duplicate-candidates`, and its worker, which publishes Catalog's outbox |
| [`charts/redis/`](./charts/redis) | Redis, Dashboard's cache, with nothing on disk |
| [`charts/dashboard-api/`](./charts/dashboard-api) | Dashboard's API, on the API host's `/v1/dashboard`, which keeps the Timelines and Term Coverage from Catalog's and Funnel's events |
| [`charts/rabbitmq/`](./charts/rabbitmq), [`charts/mongodb/`](./charts/mongodb) | RabbitMQ, the broker, and MongoDB, Catalog's data store, as a replica set of one member; each a single-pod StatefulSet on a persistent volume |
| [`charts/sql-server/`](./charts/sql-server) | SQL Server Express, Funnel's data store, as a single-pod StatefulSet on a persistent volume, and its hourly backup to S3 |
| [`environments/single-node/`](./environments/single-node) | The values of the single-node cluster, one file per release. The managed cluster (ADR 0010) gets its own directory |
| [`pipeline/deploy.sh`](./pipeline/deploy.sh) | Runs in the pipeline: sends the deployment to the node and waits for it |
| [`node/deploy.sh`](./node/deploy.sh) | Runs on the node: installs Helm, deploys cert-manager, the platform and SQL Server, copies the secrets, deploys the service |
| [`restore/restore.sh`](./restore/restore.sh), [`node/restore.sh`](./node/restore.sh) | Restore SQL Server's database from its backups; see [`backups.md`](./backups.md) |
| [`alerts/`](./alerts) | The owner's alerts in Grafana Cloud and the script that applies them; see [Alerts](#alerts) |
| [`recovery/recovery.sh`](./recovery/recovery.sh), [`node/recovery.sh`](./node/recovery.sh) | The recovery drill, which interrupts the node on purpose, and the measurement of its memory; see [`recovery.md`](./recovery.md) |

The images are built from [`src/funnel/JobFunnel.Funnel.Api/Dockerfile`](../src/funnel/JobFunnel.Funnel.Api/Dockerfile), [`src/catalog/JobFunnel.Catalog.Api/Dockerfile`](../src/catalog/JobFunnel.Catalog.Api/Dockerfile) and [`src/catalog/JobFunnel.Catalog.Worker/Dockerfile`](../src/catalog/JobFunnel.Catalog.Worker/Dockerfile): a chiseled ASP.NET runtime, with no shell, running as a non-root user.

## What happens on a merge

The `Funnel API image and deployment` job of the [CI workflow](../.github/workflows/ci.yml) runs after the build and tests, the quality gate and the deployment checks have passed:

1. Trivy scans the Dockerfile, the image is built, and Trivy scans the image. Any high or critical finding fails the job, fixed upstream or not. Pull requests stop here.
2. The job exchanges its GitHub OIDC token for the deploy role ([`infra/base/deploy.tf`](../infra/base/deploy.tf)). The role trusts only this repository's `main` branch, and no AWS keys are stored anywhere.
3. The image is pushed to `job-funnel/funnel-api` in ECR, tagged with the commit. Tags are immutable; a re-run finds the image already there and does not push it again.
4. [`pipeline/deploy.sh`](./pipeline/deploy.sh) finds the node by its tag and sends it, through Systems Manager Run Command, a script that carries this commit's charts, values and [`node/deploy.sh`](./node/deploy.sh) inline. The cluster's API is never exposed.
5. On the node, as root: Helm is installed if the instance is new (its root volume does not survive a replacement); cert-manager and the platform are deployed (a no-op when unchanged); Grafana Alloy is deployed once its Grafana Cloud parameters exist ([Observability](#observability)); SQL Server is deployed with its own Secret and waited for until it accepts connections (also a no-op when unchanged); RabbitMQ likewise, with credentials generated on the node the first time ([RabbitMQ](#rabbitmq)); MongoDB likewise, after which its bootstrap initiates the replica set and creates Catalog's user if they are missing, and Dashboard's user is created or its password set ([MongoDB](#mongodb)); Redis is deployed with its password generated the first time ([Redis](#redis)); the service's parameters are copied into its Secret; and `helm upgrade --install --atomic --wait` deploys the service.
6. Before Helm touches the service's Deployment, a Job runs the new image with `migrate`: it applies the pending EF Core migrations and seeds the demonstration tenant, then exits. The API never migrates at start-up. If the migration fails, or the new pod does not become ready within ten minutes, Helm rolls back to the running release and the command fails; a failed migration Job is kept until the next deployment, for its logs.
7. The pipeline prints the node's output and fails if the command failed. It then waits for `https://<api host>/health` to answer `Healthy` with a valid certificate, and checks that `http://` answers with a permanent redirect to it.

Rolling updates start the new pod before stopping the old one, so a deployment has no downtime. One extra pod of the API fits on the 8 GB node; SQL Server does not, so a change to its chart or its image stops it before starting the new one, and the API is not ready for the minute it takes.

The previous version of the API keeps serving while the migration runs and until the new pod is ready, and keeps running if the deployment is rolled back. A migration must therefore be one the previous version can live with: add a column or table first, and remove the old one in a later release. A rollback does not undo a migration.

## SQL Server

SQL Server 2025 Express runs as the `sql-server` StatefulSet in the `job-funnel` namespace, reachable inside the cluster as `sql-server:1433`. Its data is a `local-path` volume, which k3s keeps under its data directory on the node's data volume ([`infra/base/templates/node-start.sh.tftpl`](../infra/base/templates/node-start.sh.tftpl)), so it survives an instance replacement; the volume is retained if the release is uninstalled. It requests and is limited to 2 GiB, the minimum SQL Server starts with, and its memory manager is capped at 1.5 GB.

Every table of the `Funnel` database carries the tenant, and row-level security confines each connection to the tenant it was bound to ([Funnel ADR 0001](../src/funnel/docs/adr/0001-tenant-isolation-through-row-level-security.md)). To read the tables by hand, bind the session first, or they look empty:

```sql
EXEC sys.sp_set_session_context @key = N'TenantId', @value = '<tenant id>', @read_only = 1;
```

A CronJob backs the `Funnel` database up to S3 every hour: a full backup a day and log backups in between. [`backups.md`](./backups.md) is the runbook: how the backups work, how to see that they do, and how to restore.

## RabbitMQ

RabbitMQ 4 runs as the `rabbitmq` StatefulSet in the `job-funnel` namespace, reachable inside the cluster as `rabbitmq:5672`, from [`charts/rabbitmq`](./charts/rabbitmq). Its data, the durable queues and their messages, is a `local-path` volume of 1 GiB on the node's data volume, like SQL Server's. It requests and is limited to 512 MiB, is told that limit (`total_memory_available_override_value`), and blocks publishers once it uses 40 % of it. There is no management UI; only AMQP and the Prometheus metrics on 15692 listen. The shovel plugin is enabled too, to re-drive dead letters.

The volume's group is set only on its first start (`fsGroupChangePolicy: OnRootMismatch`): set on every start, it would open the Erlang cookie to the group, and RabbitMQ refuses to start with such a cookie ("must be accessible by owner only"); an init container puts back a cookie opened that way. The deployment does not use Helm's `--atomic` or `--wait` for RabbitMQ, since a StatefulSet does not replace a pod that is not ready, either to upgrade or to roll back. It deletes a pod that is not ready so it starts from the current template on the same volume, waits for the rollout, and on failure prints the pod's logs, rolls back, and replaces the pod again.

Every service connects as one user, `job-funnel`, whose password the deployment generates on the node the first time and keeps in the `rabbitmq-credentials` Secret: it is in no parameter, and nobody needs to know it. RabbitMQ creates that user only on its first start, so the Secret is never regenerated while it exists. To read it on the node: `kubectl -n job-funnel get secret rabbitmq-credentials -o jsonpath='{.data.RABBITMQ_DEFAULT_PASS}' | base64 -d`. If the Secret is lost and the volume is not, delete the `data-rabbitmq-0` volume claim and the pod so both start anew; nothing is lost but messages in flight, which the outboxes publish again only if they were never confirmed.

Funnel publishes every status change through its outbox (ADR 0005, ADR 0007):

- A Transition writes an `OpportunityStatusChanged` row to `funnel.Outbox` in the same transaction ([`FunnelDbContext`](../src/funnel/JobFunnel.Funnel.Infrastructure/Persistence/FunnelDbContext.cs)), with the request's trace context.
- A background publisher in the API ([`OutboxPublisher`](../src/funnel/JobFunnel.Funnel.Infrastructure/Messaging/OutboxPublisher.cs)) sends unpublished rows, oldest first, to the durable topic exchange `job-funnel.events` with routing key `funnel.opportunity-status-changed`, waits for each publisher confirm, and only then sets `PublishedAt`. Rows are never deleted. While the broker is down, rows wait and the publisher retries with a growing delay, up to 30 s.
- A message is persistent, has the event's id as its message id, and carries `traceparent`, `tracestate` and `tenant-id` headers. Its publish span is a child of the request's, so the trace in Tempo goes from the request to the broker.
- Delivery is at least once: consumers deduplicate by the event's id and order by the Opportunity's version.

Funnel consumes Catalog's `PostingCataloged` from its own durable queue, `funnel.posting-cataloged`, bound to `catalog.posting-cataloged` ([`PostingCatalogedConsumer`](../src/funnel/JobFunnel.Funnel.Infrastructure/Messaging/PostingCatalogedConsumer.cs)), in the API's process:

- One event at a time, acknowledged only once its effect is committed. In a scope bound to the event's tenant, a `funnel.ProcessedEvents` row with the event's id and the Opportunity are written in one transaction, so a redelivered event finds its row and changes nothing. A posting already in the funnel keeps its Opportunity.
- An unreadable event, or one that breaks a domain rule, goes to `funnel.posting-cataloged.dead` at once. Any other failure, such as SQL Server restarting, is retried with increasing delay, below.
- Processing is a consumer span of the publication's trace, so a trace goes from Catalog's request to the Opportunity.

### Retries and dead letters

Every consuming service's queue `q` has delay queues and a dead-letter queue, declared by the consumer as it starts ([`RetryingConsumer`](../src/shared/JobFunnel.Messaging/RetryingConsumer.cs)). A message that fails is published, with a publisher confirm, to `q.retry.1`, where it waits 5 s, then is dead-lettered back to `q`; a second failure waits 30 s in `q.retry.2`, a third 5 minutes in `q.retry.3`. After a fourth failure, or at once for a message that can never be processed, it goes to `q.dead` and an `ERROR` log line names it and the reason. The header `job-funnel-attempts` counts the failures. One queue per delay keeps a short delay from waiting behind a long one.

Each consumer counts its dead letters every 30 s as the gauge `job_funnel_dead_letter_messages{queue="q.dead"}`, and the alert **Messages were dead-lettered** fires while it is above 0.

To look at them on the node, there being no management UI:

```sh
sudo k3s kubectl -n job-funnel exec rabbitmq-0 -- rabbitmqctl list_queues name messages
sudo k3s kubectl -n job-funnel logs deploy/funnel-api | grep -i dead-lettered   # why, by message id
```

Once the cause is fixed, re-drive them: the chart enables the shovel plugin, and a shovel that deletes itself after moving what the queue holds puts them back in `q`, where they are processed again. A re-driven message keeps its count, so if it fails again it goes straight back to `q.dead`.

```sh
q=funnel.posting-cataloged
sudo k3s kubectl -n job-funnel exec rabbitmq-0 -- rabbitmqctl set_parameter shovel "redrive-$q" \
  "{\"src-uri\":\"amqp://\",\"src-queue\":\"$q.dead\",\"dest-uri\":\"amqp://\",\"dest-queue\":\"$q\",\"src-delete-after\":\"queue-length\"}"
```

To drop them instead: `rabbitmqctl purge_queue funnel.posting-cataloged.dead`. Both are checked by [`RetryTests`](../tests/funnel/JobFunnel.Funnel.ServiceTests/RetryTests.cs).

Row-level security covers the outbox too. A tenant's session sees and writes only its own events, and the publisher's session, bound to no tenant, can read and mark every tenant's events but nothing else (`TenantIsolation.AddOutbox`).

## Observability

Funnel sends its traces, metrics and logs over OTLP to Grafana Alloy, which forwards them to Grafana Cloud: traces to Tempo, logs to Loki, metrics to Prometheus (`docs/architecture.md`). In the code, it is [`Telemetry/FunnelTelemetry.cs`](../src/funnel/JobFunnel.Funnel.Api/Telemetry/FunnelTelemetry.cs):

- A request is one trace, from ASP.NET Core's span down to a child span for each SQL Server command and each outgoing HTTP call. The health checks, which the probes ask for every few seconds, and the OpenAPI document are not traced; their request metrics are still recorded.
- Every log line is Serilog's, with the trace and span of the request that wrote it. It is written to the console, as before, and sent over OTLP, so Loki has it with its `trace_id` and Grafana links it with its trace.
- The metrics are ASP.NET Core's HTTP server metrics (`http.server.request.duration`, which gives rate, latency and errors), the HTTP client's and the .NET runtime's.

The service exports only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, as [`environments/single-node/funnel-api.yaml`](./environments/single-node/funnel-api.yaml) sets it to `http://alloy:4317`; locally and in the tests, nothing leaves the process.

Alloy runs as one pod, `alloy` in the `job-funnel` namespace, from Grafana's chart with [`environments/single-node/alloy.yaml`](./environments/single-node/alloy.yaml): it listens for OTLP over gRPC on port 4317, and over HTTP on 4318 for the backup job's reports ([Alerts](#alerts)), refuses data before it reaches its 192 MiB limit, and sends everything to Grafana Cloud's OTLP gateway. It scrapes nothing and reads no logs from the node. Its Grafana Cloud endpoint and credentials are parameters under `/job-funnel/alloy/`, which become the `alloy-parameters` Secret:

| Parameter | What | Where in Grafana Cloud |
|---|---|---|
| `GRAFANA_CLOUD_OTLP_ENDPOINT` | The stack's OTLP endpoint, such as `https://otlp-gateway-prod-us-east-0.grafana.net/otlp` | The stack's **OpenTelemetry** tile, **Configure** |
| `GRAFANA_CLOUD_INSTANCE_ID` | The stack's instance ID, the user name of the basic authentication | The same page |
| `GRAFANA_CLOUD_API_TOKEN` | An access policy token with `metrics:write`, `logs:write` and `traces:write` | The same page, **Generate now**, or **Access Policies** |

```sh
aws ssm put-parameter --type String --name /job-funnel/alloy/GRAFANA_CLOUD_OTLP_ENDPOINT --value '<endpoint>'
aws ssm put-parameter --type String --name /job-funnel/alloy/GRAFANA_CLOUD_INSTANCE_ID --value '<instance id>'
aws ssm put-parameter --type SecureString --name /job-funnel/alloy/GRAFANA_CLOUD_API_TOKEN --value '<token>'
```

Until all three exist, the deployment says which are missing and does not deploy Alloy, and the service's telemetry is dropped; nothing else changes. Once they are there, the next deployment installs it: re-run the `Funnel API image and deployment` job of the last run on `main`.

To check it: call `https://<api host>/v1/opportunities`, then in Grafana Cloud's **Explore**, find the trace in Tempo with `{resource.service.name="funnel-api"}`, its log lines in Loki with `{service_name="funnel-api"}` and the trace id, and the request rate in Prometheus with `http_server_request_duration_seconds_count{service_name="funnel-api"}`. On the node, `kubectl -n job-funnel logs deployment/alloy` shows what Alloy could not send.

### Following a posting across the services

A posting has one trace from the call that brought it in to every service that consumed it. The trace starts with the search agent's MCP call or the web app's request to `catalog-api`. It continues through Catalog's outbox publish on `catalog-worker`, then the broker, then `funnel-api` and `dashboard-api` consuming it. A message's `traceparent` header carries the trace, and its retries keep it, because a retry copies the headers.

To find a posting's trace, open Grafana Cloud's **Explore** with Tempo as the source and run this TraceQL query, using the 16-character posting id from the board or from `list_posting_ids`:

```
{ span.job_funnel.posting_id = "<posting id>" }
```

Funnel's and Dashboard's consume spans carry that attribute. Open either span to see the whole trace, Catalog's request included.

Each consume span has these attributes:

| Attribute | What it says |
| --- | --- |
| `job_funnel.previous_attempts` | How many times the message was tried before this attempt |
| `job_funnel.retry` | Set when this attempt failed and the message went to that delay queue |
| `job_funnel.dead_lettered` | Set when this attempt sent the message to the dead-letter queue |
| `job_funnel.dead_letter_reason` | Why the message was dead-lettered. The exception is recorded on the span as an event. |
| `job_funnel.outcome` | What processing did, such as `Registered` or `AlreadyProcessed` |

To list the dead letters of the last day with the reason for each, run `{ span.job_funnel.dead_lettered = true } | select(span.job_funnel.dead_letter_reason)`.


## Alerts

Five alerts reach the owner by e-mail through Grafana Alerting, as code in [`alerts/rules.json`](./alerts/rules.json):

| Alert | Fires when | Resolves when |
|---|---|---|
| **Funnel API is down** | More than half of Synthetic Monitoring's probes of `https://<api host>/health` failed over 5 minutes, for 2 minutes, or the check reports nothing | The probes succeed again |
| **SQL Server backup failed** | A step of the hourly backup failed in the last 65 minutes; the alert names the step (`backup` or `upload`), the database and the exit status | An hour after the failure |
| **No SQL Server backup for over two hours** | No upload succeeded for 2 h 10 min: catches the CronJob not running and reports that never arrive | A backup succeeds |
| **Messages were dead-lettered** | A consuming service's dead-letter queue holds a message ([Retries and dead letters](#retries-and-dead-letters)); the alert names the queue | The queue is empty: re-driven or purged |
| **No ingestion by mid-morning** | From 13:00 to 22:00 UTC (10:00 to 19:00 in São Paulo), Catalog accepted no `submit_postings` batch in the 13 hours before ([The search agent's MCP server](#the-search-agents-mcp-server)). **Paused** in `rules.json` until the search routine writes to the MCP server (#53): set `isPaused` to `false` then and run `apply.sh` again | A batch arrives, or 22:00 UTC passes |

Catalog's API counts each accepted batch in `job_funnel_ingestion_batches` and its postings in `job_funnel_ingested_postings`, by `result` (`Cataloged`, `AlreadyKnown` or `Rejected`); in Prometheus they end in `_total`. A batch refused whole, over the size limit or the day's quota, is not counted.

Each run of the backup job reports its outcome through Alloy, over OTLP/HTTP on port 4318 ([`charts/sql-server/files/report.sh`](./charts/sql-server/files/report.sh)): on success, the gauge `job_funnel_backup_last_success_timestamp_seconds`; on failure, `job_funnel_backup_failed` with the step and the status, and an `ERROR` log line in Loki under `{service_name="sql-server-backup"}`. A report that cannot be sent never fails the backup. Until Alloy is deployed, nothing reports, and the staleness alert fires once the rules exist; so apply them after Alloy.

### Setting them up

Once the Grafana Cloud stack exists ([Observability](#observability)):

1. In the stack, **Testing & synthetics → Synthetics → Add new check → API endpoint (HTTP)**. Job name `funnel-api-health`, target `https://<api host>/health`, frequency 1 minute, at least three probe locations, and under **Validation**, the body must match `^Healthy$`. Leave its own alerts off: the rule above is the one that notifies.
2. **Administration → Users and access → Service accounts**: add one with the Editor role and a token for it.
3. From any machine, no AWS needed:

```sh
read -rs GRAFANA_TOKEN && export GRAFANA_TOKEN   # paste the token; it is not echoed
GRAFANA_URL=https://<stack>.grafana.net ALERT_EMAIL=<address> API_HOSTNAME=<api host> deploy/alerts/apply.sh
```

It creates the folder **Job Funnel**, the e-mail contact point **Job Funnel owner** and the rule group `job-funnel`, and updates them when run again. The rules stay editable in Grafana, but the next run puts back what `rules.json` says. Delete the service account's token afterwards if it is not needed again.

### Seeing, silencing and testing them

- **See**: **Alerting → Alert rules**, folder Job Funnel, with each rule's state and history.
- **Silence**: **Alerting → Silences → New silence**, with the matcher `service=funnel-api`, `service=sql-server-backup`, `service=messaging` or `service=catalog-api` and a duration, for planned work such as restoring the database.
- **Test the API alert**: edit the Synthetic Monitoring check's target to `https://<api host>/health-test`, which answers 404; within about 5 minutes the e-mail arrives. Put the target back, and the resolution e-mail follows.
- **Test the backup alert**: run one backup of a database that does not exist, which fails its `backup` step, without retries:

```sh
sudo k3s kubectl -n job-funnel create job --from=cronjob/sql-server-backup sql-server-backup-alert-test --dry-run=client -o json |
  python3 -c 'import json, sys
job = json.load(sys.stdin)
job["spec"]["backoffLimit"] = 0
for variable in job["spec"]["template"]["spec"]["initContainers"][0]["env"]:
    if variable["name"] == "DATABASE":
        variable["value"] = "NoSuchDatabase"
json.dump(job, sys.stdout)' |
  sudo k3s kubectl apply -f -
```

The e-mail names the `backup` step and status 1 within a few minutes. Delete the job afterwards with `sudo k3s kubectl -n job-funnel delete job sql-server-backup-alert-test`; the alert resolves an hour later.

- **Test the dead-letter alert**, and with it the retries and the re-drive: stop SQL Server, register a posting by hand in the web app, and wait. Funnel retries the event after 5 s, 30 s and 5 minutes, then dead-letters it, and the e-mail names `funnel.posting-cataloged.dead` within about a minute more. Start SQL Server again, re-drive the queue as [Retries and dead letters](#retries-and-dead-letters) says, and the posting's Opportunity appears; the alert resolves once the queue is empty.

```sh
sudo k3s kubectl -n job-funnel scale statefulset sql-server --replicas=0
# register the posting, wait about 6 minutes for the e-mail, then:
sudo k3s kubectl -n job-funnel scale statefulset sql-server --replicas=1
```

The Funnel API is unhealthy while SQL Server is stopped, so silence `service=funnel-api` for the test.

## HTTPS

k3s's bundled Traefik is the ingress controller, on the node's ports 80 and 443. cert-manager obtains the API host's certificate from Let's Encrypt with the HTTP-01 challenge and renews it; the certificate and the ACME account key are Secrets on the data volume, so they survive an instance replacement and a new instance does not request a new certificate.

Traefik gives an Ingress with TLS only an HTTPS route, so the chart adds a second Ingress for plain HTTP whose only job is a permanent redirect to HTTPS. cert-manager's challenge route for the same host has a longer path and takes precedence, so the challenge is answered over plain HTTP.

## MongoDB

MongoDB 8.0 runs as the `mongodb` StatefulSet in the `job-funnel` namespace, from [`charts/mongodb`](./charts/mongodb), as a replica set `rs0` of one member, since Catalog writes a posting and its event in one transaction (ADR 0006, ADR 0007). The member is named `mongodb-0.mongodb.job-funnel.svc.cluster.local:27017`, which every pod resolves; services connect with `mongodb://…@mongodb:27017/?replicaSet=rs0&authSource=admin`. Its data is a `local-path` volume of 2 GiB on the node's data volume. It requests and is limited to 1024 MiB, with WiredTiger's cache capped at 0.5 GB ([`recovery.md`](./recovery.md#headroom-for-phase-2)); it used 213 MiB idle in a local run with the chart's settings.

The deployment generates the `mongodb-credentials` Secret on the node the first time: the root user `root`, the replica set's key file, and Catalog's user `catalog`, which may only read and write the `catalog` database. Like RabbitMQ's, the Secret is in no parameter and is never regenerated while it exists. After each upgrade, [`node/deploy.sh`](./node/deploy.sh) runs the chart's bootstrap with `mongosh` in the pod; it reads the passwords from the pod's environment, so they appear on no command line. Catalog's processes get their connection string from Kubernetes, which puts `CATALOG_USERNAME` and `CATALOG_PASSWORD` into it. Dashboard's user `dashboard`, which may only read and write the `dashboard` database, is in a Secret of its own, `mongodb-dashboard-credentials`, also generated once: adding it to `mongodb-credentials` would change MongoDB's pod and restart it. After the bootstrap, the deployment creates the user, or sets its password to the Secret's, with a script it gives `mongosh` on standard input, so the password is on no command line. There is no backup of MongoDB yet; it is not on SQL Server's hourly schedule.

## Catalog

Catalog runs as two processes from the same projects (ADR 0002): `catalog-api`, which owns `/v1/postings` and `/v1/duplicate-candidates` on the API host (the longer path wins in Traefik, so the rest of the host still reaches the Funnel API, whose certificate it shares), and `catalog-worker`, which publishes Catalog's outbox. Each is limited to 256 MiB, like the Funnel API. The API rolls out like the Funnel API; the worker is one pod, replaced with `Recreate`, so two publishers never race for the same documents.

- Registering a posting writes it to `catalog.postings` and its `PostingCataloged` to `catalog.outbox` in one transaction, with the request's trace context; both carry the tenant, and the posting is unique per tenant by the id its link gives it, so registering a link again changes nothing and answers 200.
- The worker sends unpublished events, oldest first, to `job-funnel.events` with routing key `catalog.posting-cataloged`, with the same confirms, headers and retries as Funnel's publisher. The event carries the whole posting.
- The API's sign-in configuration is written by `infra/base` under `/job-funnel/catalog-api/`, the same values as Funnel's ([Secrets](#secrets)). Without it the API starts but refuses every token and every browser origin, so apply `infra/base` before the owner registers a posting.
- After deploying, the pipeline checks that `https://<api host>/v1/postings` reaches Catalog: it answers 405 to a `GET`, where the Funnel API would answer 404.

### The search agent's MCP server

The search agent reaches Catalog at `https://<api host>/mcp`, an MCP server over Streamable HTTP, stateless (ADR 0004). Its four tools are `list_posting_ids`, the ids and aliases of every known posting; `read_taxonomy`, the owner's canonical Terms with their Spellings and the known Channels, without Coverage or Evidence; `suggest_mapping`, which records a proposed mapping for an unknown Spelling or Channel, at most 50 at a time, for the owner to decide, and changes nothing else; and `submit_postings`, which catalogs a batch of postings of origin `AutomatedSearch` or `EmailAlert`; each new posting becomes a New Opportunity through `PostingCataloged`, a known id or alias changes nothing, and a posting that breaks a rule is rejected with its reason while the rest of the batch goes on. A batch has at most `Ingestion__BatchLimit` postings (50) and a UTC day at most `Ingestion__DailyQuota` (500), counted in `catalog.ingestion_quota`; a refused batch is an error result, with nothing cataloged.

Only the owner's tokens issued to the search agent's app client (`Ingestion__ClientId`, written by `infra/base`) with the scope `job-funnel/ingest` are accepted: the web app's token is answered 401, and a token without the scope or of anyone else 403. Without a token the answer is 401 with `WWW-Authenticate: Bearer resource_metadata="https://<api host>/.well-known/oauth-protected-resource/mcp"`, whose document names the user pool as the authorization server. Connecting it, once `infra/base` is applied and Catalog deployed:

1. `terraform -chdir=infra/base output search_agent_connector` gives the client id.
2. In Claude, Settings, Connectors, add a custom connector with the URL `https://<api host>/mcp`, and under the advanced settings enter that client id, with no secret.
3. Connect it: Claude opens the user pool's sign-in page, where the owner signs in, and it returns to `https://claude.ai/api/mcp/auth_callback`.
4. Ask Claude to call `list_posting_ids`. An answer, even an empty list, means phase 0's first question is answered yes ([roadmap](../docs/roadmap.md#phase-0-validation)).

A refresh token lasts 30 days, so the owner connects it again at most monthly.

What the search routine's prompt should ask of the agent, once it writes to this system (#53):

1. Call `list_posting_ids` and skip every posting whose id is listed.
2. Call `read_taxonomy`, and write each term and the channel in its canonical form when one of its spellings matches.
3. Submit the rest with `submit_postings`, each term as `{ "spelling": "...", "requirementLevel": "Required" | "NiceToHave" | "Mentioned" }`: Required for what the posting demands, NiceToHave for what it calls a plus, Mentioned for the rest.
4. For each spelling or channel that `read_taxonomy` did not have, call `suggest_mapping` once with the existing Term or Channel it means, by id, or a name for a new one.

The MCP server refuses a term sent as a bare string, so the routine has to send the object form. The REST API (`POST /v1/postings`) still reads a bare string as `Mentioned`, so the web app keeps working while it moves to the object form.


## Dashboard

Dashboard runs as one process, `dashboard-api`, limited to 256 MiB like the others; it is the third of the three .NET processes of the budget in [`recovery.md`](./recovery.md#headroom-for-phase-2). It consumes `catalog.posting-cataloged`, `catalog.posting-recataloged`, `catalog.taxonomy-changed` and `funnel.opportunity-status-changed` from its queue `dashboard.events`, and the producers' replays from `dashboard.replay` ([Rebuilding the Timelines](#rebuilding-the-timelines)), with the same retries and dead-lettering as Funnel's consumer, and keeps one Timeline per Opportunity and the Term Coverage in the `dashboard` database. Every write is guarded by the event's version, so a redelivered or late event changes nothing. It owns `/v1/dashboard` on the API host and serves `GET /v1/dashboard/summary?days=7..90` (30 by default): the six metrics of [`docs/domain-model.md`](../docs/domain-model.md#metrics), computed over the tenant's Timelines. Anonymous requests read the demonstration tenant, rate-limited per address like Funnel's; the owner signs in with the same Cognito tokens, from the parameters under `/job-funnel/dashboard-api` that `infra/base/identity.tf` writes (the owner's sign-in and the personal site's CORS origin, as Funnel's).

Each summary is cached in Redis per tenant and period for ten minutes. Every event that changes a tenant's data moves the tenant's generation, part of every key, so the summaries computed before are no longer found. When Redis does not answer within a second, the summary is computed from MongoDB and nothing is cached; an invalidation lost while Redis was unreachable is outlived by at most the ten minutes.

### Rebuilding the Timelines

Dashboard's database is built from events, so it can be rebuilt from the producers' outboxes, which keep every event they ever wrote ([ADR 0007](../docs/adr/0007-outbox-as-the-permanent-event-log.md)). This is how the Timelines of everything that happened before Dashboard was deployed are made, once, and how they are made again after the `dashboard` database is lost. Each producer has a `replay-outbox` command that publishes its whole outbox, in order, straight to the queue `dashboard.replay`; nothing is published to the domain events exchange, so Funnel and the live queue `dashboard.events` see none of it. Dashboard consumes `dashboard.replay` with the same writes as the live queue, guarded by each event's version, so an event already applied changes nothing and running a replay twice gives the same Timelines. Events Dashboard does not consume are passed over. Status changes written before the event carried the posting id (before PR 72) are replayed with the one their Opportunity has; the outbox itself is not changed.

With `dashboard-api` running (it declares the queue; a replay refuses to start without it), on the node:

```bash
sudo k3s kubectl -n job-funnel exec deploy/catalog-worker -- dotnet JobFunnel.Catalog.Worker.dll replay-outbox
sudo k3s kubectl -n job-funnel exec deploy/funnel-api -- dotnet JobFunnel.Funnel.Api.dll replay-outbox
sudo k3s kubectl -n job-funnel exec rabbitmq-0 -- rabbitmqctl list_queues name messages | grep dashboard.replay
```

Each command logs how many events it sent and exits. Catalog goes first so a Timeline starts from its posting, though either order gives the same result. The last line shows the queue draining to 0 and `dashboard.replay.dead` staying at 0; dead letters there are re-driven as in [Retries and dead letters](#retries-and-dead-letters). The command runs as a second process in the service's pod, about 70 MiB beside the service's 100 or so, within the pod's 256 MiB ([`recovery.md`](./recovery.md)); if the pod is killed for memory anyway, it restarts, nothing is lost, and the command can be run again. The demonstration tenant's Opportunities have no Catalog posting, so their Timelines carry status and dates but no channel, Fit Score or origin.

## Reminders

The Reminders function emails the owner the Opportunities due for a follow-up (ADR 0012). It is an AWS Lambda function, `job-funnel-reminders`, running the .NET 10 runtime from a container image. Its code is [`src/reminders`](../src/reminders/JobFunnel.Reminders) and its infrastructure is [`infra/base/reminders.tf`](../infra/base/reminders.tf). It holds no rules. On each run it:

1. Signs in to the user pool with its own app client: client credentials, scope `job-funnel/reminders`.
2. Calls `POST /v1/deadlines`, which discards the Opportunities that got no response in time.
3. Lists the Opportunities.
4. Sends one email through SES, only when Funnel marks at least one as `followUpDue`. The email lists each one's company, title and days since the last contact, with a link that opens it on the board.

Funnel accepts the function's token on those two calls only, for the owner's tenant, and refuses it everywhere else. A failed run, such as one where Funnel or the cluster is down, fails the invocation. Lambda tries it twice more, about one and three minutes later. Each run's log line is in CloudWatch, in the log group `/aws/lambda/job-funnel-reminders`, kept for 30 days.

It is off until the owner turns it on. SES is a paid service, at a few cents a month for this volume. Until the account leaves the SES sandbox, it sends only to verified addresses.

1. Merge to `main` once `infra/base` has the `reminders` registry repository: apply `infra/base`, which adds it to `service_images`. The pipeline's **Reminders function image** job then pushes the image and notes its tag (the commit).
2. In `infra/base/terraform.tfvars`, set the sender and recipient addresses and that tag. They may be the same address. The optional settings and their defaults are `language = "en"` (or `"pt"`), `schedule = "cron(0 8 * * ? *)"` and `schedule_timezone = "America/Sao_Paulo"`:

   ```hcl
   reminders = {
     sender    = "<address>"
     recipient = "<address>"
     image_tag = "<commit>"
   }
   ```
3. Apply `infra/base`. SES emails each address a verification link: follow it.
4. Redeploy the Funnel API so that it reads `Reminders__ClientId`: re-run the **Funnel API image and deployment** job of the last run on `main`.
5. Optionally, in the SES console, request production access, so the function can send to an address that is not verified.

After that, every merge to `main` updates the function to the new image.

To run it once by hand:

```sh
aws lambda invoke --function-name job-funnel-reminders --payload '{}' --cli-binary-format raw-in-base64-out /dev/stdout
```

It answers with what it did, for example `{"discarded":0,"due":2,"sent":true}`.

To change the schedule, set `reminders.schedule` (an EventBridge Scheduler expression, such as `cron(30 7 ? * MON-FRI *)` for 07:30 on weekdays) and `schedule_timezone`, then apply `infra/base`. To turn the function off, set `reminders = null` and apply. That deletes the function, the schedule, its client and the SES identities.

## The managed cluster on demand

An EKS cluster for demonstrations, running the same charts with [`environments/managed`](./environments/managed) and only the demonstration tenant. A merge never deploys to it: the **Managed cluster** workflow does, when started by hand. The cost, and the steps to bring it up and tear it down, are in [`managed/README.md`](./managed/README.md).

## Redis

Redis 8 runs as the `redis` Deployment from [`charts/redis`](./charts/redis), one pod replaced with `Recreate`, with no volume and persistence turned off: a restart or an upgrade starts with an empty cache and loses nothing else. It requests and is limited to 256 MiB, with `maxmemory` at 128 MB and `allkeys-lru` eviction ([`recovery.md`](./recovery.md#headroom-for-phase-2)). Its password is generated on the node the first time, in the Secret `redis-credentials`, as RabbitMQ's; Kubernetes passes it to `--requirepass` and into Dashboard's connection string. The probes are TCP checks, since `redis-cli` would need the password on its command line.

## Secrets

Secrets live in Parameter Store, never in the repository or the pipeline. Each parameter under `/job-funnel/<release>/` becomes an environment variable of that release, named after the last part of the parameter's name. A double underscore stands for the `:` of a .NET configuration key:

```sh
aws ssm put-parameter --type SecureString --name /job-funnel/funnel-api/ConnectionStrings__Funnel --value '<connection string>'
```

The data stores follow the same rule under their own path: SQL Server's parameters are under `/job-funnel/sql-server/` and become the `sql-server-parameters` Secret. A data store's required parameters are checked before anything is deployed; a missing one fails the deployment with its name.

The node reads them with its own role at every deployment, which may read only `/job-funnel/*` ([`infra/base/node.tf`](../infra/base/node.tf)), and writes them to the `funnel-api-parameters` Secret. The values never pass through the pipeline, the command or its output. A changed secret restarts the pods at the next deployment; a parameter removed from the store is removed from the Secret. Use the account's default `aws/ssm` key for `SecureString` parameters: its key policy already allows decryption through Parameter Store.

Not every parameter is a secret, or set by hand: `infra/base` writes the sign-in configuration as plain `String` parameters under `/job-funnel/funnel-api/` and `/job-funnel/catalog-api/` (`Authentication__Authority`, `Authentication__ClientId`, `Tenancy__OwnerSubject`, `Cors__AllowedOrigin`). Without them Funnel still serves the demonstration tenant, but refuses every token and every browser origin.

A parameter whose last name part is not a valid environment variable name (letters, digits and underscores, not starting with a digit) fails the deployment before anything changes.

## Owner setup

Once, after the base infrastructure is applied ([`infra/README.md`](../infra/README.md)):

1. Apply `infra/base` again if it was applied before this change. The node gets the ECR credential provider, which lets the kubelet pull service images with the node's role, and permission to read the parameters. The start script changes, so the auto scaling group replaces the instance; expect a few minutes of downtime.
2. Set three repository variables (Settings → Secrets and variables → Actions → Variables), from the outputs of `infra/base`:

   | Variable | Value |
   |---|---|
   | `AWS_REGION` | The region of the permanent environment |
   | `AWS_DEPLOY_ROLE_ARN` | `terraform output -raw deploy_role_arn` |
   | `API_HOSTNAME` | `terraform output -raw api_hostname` |

   None of them is secret. Without them, the job fails on `main` with a message naming them.

3. Create SQL Server's administrator password and the API's connection string, with the same password. The password must meet SQL Server's policy: at least eight characters, from three of upper case, lower case, digits and symbols.

   ```sh
   aws ssm put-parameter --type SecureString --name /job-funnel/sql-server/MSSQL_SA_PASSWORD --value '<password>'
   ```

   ```sh
   aws ssm put-parameter --type SecureString --name /job-funnel/funnel-api/ConnectionStrings__Funnel --value 'Server=sql-server,1433;Database=Funnel;User Id=sa;Password=<password>;Encrypt=True;TrustServerCertificate=True'
   ```

   `TrustServerCertificate` is needed because SQL Server presents its own self-signed certificate; the connection never leaves the node. The password is read once, when SQL Server first creates its data; changing the parameter later does not change it.

4. Once backups are in place (they need `infra/base` applied with [`backups.tf`](../infra/base/backups.tf), which creates the bucket, lets the node write to it and writes `/job-funnel/sql-server/BACKUP_BUCKET`), check a restore and record it, as [`backups.md`](./backups.md#check-a-restore) describes.

Every merge to `main` then deploys. The first deployment takes longer: it installs Helm and cert-manager, pulls and starts SQL Server, creates the database, and waits for the first certificate.

## Checks

The `Helm charts and deployment scripts` job runs on every pull request, over the nine charts: `helm lint`, the charts' [helm-unittest](https://github.com/helm-unittest/helm-unittest) suites, a schema check of the rendered manifests with kubeconform, a Trivy scan of them (findings accepted by design are in [`.trivyignore.yaml`](./.trivyignore.yaml), each with its reason), ShellCheck, and the tests of the deployment scripts, of the recovery drill and of the backup upload, which run them against stand-ins for `aws`, `kubectl` and `helm`. The backups and the restore are tested end to end against SQL Server in the `Build, style and tests` job ([`backups.md`](./backups.md#tests)). Locally, with Helm and the helm-unittest plugin:

```sh
helm unittest deploy/charts/funnel-api deploy/charts/platform deploy/charts/sql-server deploy/charts/rabbitmq \
  deploy/charts/mongodb deploy/charts/catalog-api deploy/charts/catalog-worker deploy/charts/dashboard-api deploy/charts/redis
```

```sh
deploy/node/tests/deploy_test.sh
```

```sh
deploy/pipeline/tests/deploy_test.sh
```

```sh
deploy/recovery/tests/recovery_test.sh
```

## Pinned versions

Dependabot does not track these; bump them by hand:

| What | Where |
|---|---|
| Helm | `HELM_VERSION` in [`node/deploy.sh`](./node/deploy.sh) and in the CI workflow, and the stand-ins in both scripts' tests |
| cert-manager | `CERT_MANAGER_VERSION` in [`node/deploy.sh`](./node/deploy.sh) |
| Grafana Alloy | `ALLOY_CHART_VERSION` in [`node/deploy.sh`](./node/deploy.sh), which the CI workflow reads too; the chart's version fixes Alloy's |
| SQL Server | `image.tag` in [`charts/sql-server/values.yaml`](./charts/sql-server/values.yaml), and `SqlServerImage` in the Funnel service tests, which must run the same image |
| RabbitMQ | `image.tag` in [`charts/rabbitmq/values.yaml`](./charts/rabbitmq/values.yaml), and the broker's `Image` in the Funnel service tests (`MessagingTests`), which must run the same image |
| MongoDB | `image.tag` in [`charts/mongodb/values.yaml`](./charts/mongodb/values.yaml), and `MongoDbImage` in the Catalog service tests (`CatalogService`), which must run the same image |
| AWS CLI, for the backup upload | `backup.uploadImage.tag` in [`charts/sql-server/values.yaml`](./charts/sql-server/values.yaml) |
| helm-unittest, kubeconform | The `deployment-checks` job of the CI workflow |
| ECR credential provider | `ecr_credential_provider` in [`infra/base/variables.tf`](../infra/base/variables.tf), with the SHA-256 published next to the binary |

## When a deployment fails

The job's log has the node's output, ending with the namespace's recent events. For more, open a Session Manager session on the node (see [`infra/README.md`](../infra/README.md)) and, inside it:

```sh
sudo k3s kubectl -n job-funnel get pods,ingress,certificate
```

```sh
sudo k3s kubectl -n job-funnel describe certificate funnel-api-tls
```

```sh
sudo k3s kubectl -n job-funnel logs job/funnel-api-migrations
```

```sh
sudo k3s kubectl -n job-funnel logs statefulset/sql-server
```

The Run Command history in the Systems Manager console keeps each deployment's command and output.
