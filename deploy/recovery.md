# Recovery from an interruption, and the node's memory

Runbook for the two things the single node of [ADR 0010](../docs/adr/0010-single-node-k3s-with-in-cluster-data-stores.md) must be shown to do: come back by itself, with its data, after its spot instance is interrupted; and fit what runs on it in 8 GB. Both are checked with [`recovery/recovery.sh`](./recovery/recovery.sh), and each run is recorded at the end of this file.

| Path | What it holds |
|---|---|
| [`recovery/recovery.sh`](./recovery/recovery.sh) | The drill and the measurement, run from the owner's machine |
| [`node/recovery.sh`](./node/recovery.sh) | What they run on the node: it only reads |
| [`infra/base/node.tf`](../infra/base/node.tf), [`templates/node-start.sh.tftpl`](../infra/base/templates/node-start.sh.tftpl) | What makes the node recover: the auto scaling group, and the start script of every new instance |

## What happens when the instance is interrupted

Nothing here is done by hand.

1. EC2 reclaims the spot instance, or it is terminated. The API stops answering at once. The data volume and the fixed address are released; neither is deleted with the instance.
2. The auto scaling group, of exactly one instance in one subnet, notices and launches a replacement in the same availability zone, where the volume is.
3. The replacement's start script associates the fixed address, attaches the data volume once the old instance has let go of it, mounts it at `/data`, and installs k3s with `--data-dir /data/k3s`.
4. k3s finds its state on the volume and registers under the same node name, so the cluster is the one that was there: the same pods are started again, the `local-path` volumes still belong to the node, and the certificate and every Secret are still there. No deployment runs.
5. SQL Server starts on its volume and recovers its databases from their logs, as after any crash. The API's pod starts, and `https://<api host>/health` answers `Healthy` once it reaches SQL Server.

What does not survive is the instance's root volume: Helm, installed there, is installed again by the next deployment.

If the volume itself is lost, this is not enough: restore from the backups, as [`backups.md`](./backups.md#restore-funnel-after-losing-it) describes.

## The drill

Run from the owner's machine, with the owner's AWS credentials, the AWS CLI, `curl` and `jq`:

```sh
export AWS_REGION=<region> API_HOSTNAME=$(cd infra/base && terraform output -raw api_hostname)
```

```sh
deploy/recovery/recovery.sh interrupt
```

**The API is down while it runs**, for as long as a real interruption takes. The drill:

1. Refuses to start unless the API is healthy.
2. Takes a backup, with the hourly backup job. If the backup fails, nothing is interrupted.
3. Takes a fingerprint of the cluster and of the `Funnel` database: the uid of the cluster's node and of each persistent volume, which a node or a volume created anew would not keep, and, for every table and tenant, the number of rows and a SHA-256 of all of them, every column.
4. Terminates the instance with `ec2 terminate-instances`. Like a spot interruption, this does not go through the auto scaling group, which has to notice by itself.
5. Asks `https://<api host>/health` every five seconds until the API has gone away and come back `Healthy` from a new instance.
6. Checks that the replacement is in the same availability zone, has the same public address and the same data volume attached, and that the fingerprint is the same, line by line: the same node and volumes, holding the same data.

It ends like this, and fails if any of the four is not as before:

```text
Interrupted i-0fa080de4a97edcf2 at 2026-12-08T19:10:49Z
Replacement i-02f755243b4f77eee (m7i-flex.large) launched after 122 s
The API stopped answering after 1 s and was healthy again after 294 s
Availability zone: us-east-1a, as before
Fixed address: 184.193.182.183, as before
Data volume: vol-0290e3e226d9c9388, as before
Cluster and data: 7 fingerprints of the cluster and of Funnel, each as before
```

The times are counted from the call that terminates the instance, and are good to about ten seconds: the API is asked every five, and an answer may take five more. "launched" is the replacement's own launch time. Before that summary, the drill prints the node, the pods and the fingerprint, before and after: the node keeps its name and its age, and the pods theirs, with the restart counted.

A change made through the API between the two fingerprints, such as a visitor moving an Opportunity of the demonstration tenant, shows as a difference. `recovery.sh state` prints the fingerprint again without interrupting anything.

Row-level security hides every row from a session bound to no tenant, so the fingerprint reads one tenant at a time: the demonstration's and the owner's, whose id it reads from `/job-funnel/funnel-api/Tenancy__OwnerSubject`. It fails if a table holds more rows than those tenants account for; set `TENANTS`, separated by commas, when there are others.

### When the system does not come back

The drill gives up after an hour and a quarter. Find the replacement and open a session on it ([`infra/README.md`](../infra/README.md#4-verify)):

- **No replacement.** The auto scaling group's activity says why, such as no spot capacity for the instance types:

  ```sh
  aws autoscaling describe-scaling-activities --auto-scaling-group-name job-funnel-node --max-items 5
  ```

- **A replacement, but the node is not `Ready`.** The start script's log is `/var/log/job-funnel-node-start.log`. It waits up to an hour for the volume, and says which instance still holds it.
- **The node is `Ready`, but the API is not healthy.** Look at the pods and at SQL Server's log, as in [When a deployment fails](./README.md#when-a-deployment-fails).
- **The data is gone or damaged.** Restore from the backups: [`backups.md`](./backups.md#restore-funnel-after-losing-it). The drill took one right before the interruption.

Run the drill after a change to the launch template, the start script or the way a data store keeps its data, and when a data store is added. Record each run below.

## Measuring memory

```sh
deploy/recovery/recovery.sh measure --for 120
```

Samples the node every five seconds for that long and prints the lowest and the highest of each figure, in MiB; without `--for`, one sample.

- **node: used** is the node's total memory less what the kernel reports as available, so the page cache, which it gives back under pressure, is not counted. **node: left** is the rest.
- **Each pod** is its working set, from the cluster's metrics server, which is what the kubelet compares with the pod's limit. The metrics server answers every 15 seconds or so and has nothing for a pod in its first seconds, so a pod that lives for seconds, such as the migrations job, shows only in the node's figure.
- Then come what each pod requests and is limited to, and the largest processes on the node by resident memory, pods' processes included: what is not a pod is mostly `k3s-server` and `containerd`.

To measure a deployment, start a measurement long enough to cover it, and deploy while it runs: re-run the `Funnel API image and deployment` job of the last run on `main`, which runs the migrations job again, and restart the API's pods in a session on the node, which starts the new pod before stopping the old one as a new version does:

```sh
sudo k3s kubectl -n job-funnel rollout restart deployment/funnel-api
```

Measure again when a service or a data store is added, and record it below.

## Results

### Recovery drills

| Date | Interrupted | Replacement | Healthy again after | Result |
|---|---|---|---|---|
| 2026-12-08 | `i-0fa080de4a97edcf2`, `m7i-flex.large` spot in `us-east-1a`, terminated at 19:10:49 UTC | `i-02f755243b4f77eee`, launched after 122 s | **294 s** (4 min 54 s) | Same zone, address and data volume. The node `job-funnel` was `Ready` again under its name, 9 days old as before, with the same persistent volume bound and every pod restarted in place. `funnel.Opportunities` 16 rows and `funnel.Transitions` 24 rows, all of the demonstration tenant, with the same hashes: intact. No manual step |

The owner's tenant held no Opportunity yet on 2026-12-08, so the rows that survived are the demonstration's; the fingerprint covered both tenants and every row of both tables. That drill compared the data's fingerprint and showed the node and its volume for reading; the comparison of their uids was added to the drill right after it, and has run only against the recovered node.

Where the 294 seconds of 2026-12-08 went, from the auto scaling group's activity, the start script's log and the pods:

| After | What happened |
|---|---|
| 0 s | The instance is terminated; the API answers `Bad Gateway`, then nothing |
| 119 s | The auto scaling group takes the instance out of service, its EC2 health check having found it terminated |
| 122 s | The replacement is launched |
| 139 s | Its start script begins, and associates the fixed address 3 s later |
| 147 s | The data volume, already released, is attached |
| 219 s | The volume's device is there and mounted; the ECR credential provider is installed |
| 244 s | k3s is installed and started, on the state it finds on the volume |
| 260 s | SQL Server's and the API's containers start |
| 278 s | SQL Server has recovered its databases and accepts connections |
| 294 s | `/health` answers `Healthy` |

Two fifths of it is the auto scaling group noticing: an instance terminated outside the group is found by its periodic health check. Whether the group is any quicker to replace an instance that EC2 reclaims is not something this drill can show. The next largest wait, 72 s, is for the attached volume's device to appear, which the start script checks every 10 s.

### Memory

All on 2026-12-08, on an `m7i-flex.large`, whose 8 GiB are 7776 MiB to the kernel, running k3s v1.37.3, cert-manager, SQL Server 2025 Express and the Funnel API. In MiB:

| | At rest, 120 s | During a deployment, 480 s | After the recovery, 60 s |
|---|---|---|---|
| Node: used, lowest to highest | 2209 to 2228 | 2101 to 2331 | 1762 to 1808 |
| Node: least left | 5548 | 5445 | 5968 |
| All pods | 1156 to 1157 | 1074 to 1158 | 897 to 903 |
| `sql-server-0` (limit 2048) | 570 to 571 | 570 to 573 | 364 to 366 |
| `funnel-api` (limit 256) | 83 | 83 to 84, and 52 to 70 for the new pod beside it | 146 to 149 |
| `traefik` | 126 | 126 to 127 | 128 |
| cert-manager, its three pods | 187 to 188 | 187 to 188 | 159 to 163 |
| `coredns`, `metrics-server`, `local-path-provisioner`, `svclb-traefik` | 190 | 190 | 98 to 100 |

"At rest" was 7 hours after the instance started and 90 minutes after SQL Server did. The pods' figures come from the metrics server, which missed the seconds with both of the API's pods at once: the highest "all pods" of the deployment has only one of them, and the lowest has neither. The node's own figures, taken every five seconds, did not miss them. "During a deployment" covers a re-run of the deployment job at 19:01 UTC, with its migrations job, and a restart of the API's pods at 19:03, with two of them running side by side. "After the recovery" started 40 s after the API was healthy again.

Outside the pods, the largest processes by resident memory at rest were `k3s-server` with 915 MiB, and `containerd` and its shims with 359 MiB. `sqlservr` had 850 MiB resident, of which the 570 above are its working set.

A deployment costs about 100 MiB at its peak, 2331 against 2228. The node never had less than **5445 MiB left, 70% of its memory**.

### Headroom for phase 2

What was measured is far below what the pods are allowed: the database is small and SQL Server had run for 90 minutes. The budget counts every pod that has a limit at its limit, all at once, at the peak of a deployment:

| | MiB |
|---|---|
| The node | 7776 |
| Used at the peak of a deployment, as measured | 2331 |
| SQL Server growing from 573 to its limit of 2048 | 1475 |
| The API's two pods of a rollout growing from 154 to 256 each | 358 |
| cert-manager's three pods growing from 188 to their limits, 320 together | 132 |
| The hourly backup's pod, at its limit while it runs | 256 |
| **Left for what phase 2 and later add** | **3224** |

`traefik`, `coredns` and the other pods of k3s itself have no limit and are counted as measured.

What phase 2 and later add has not been built, so these are not measurements but the limits to give each pod, in the way SQL Server's memory is capped today:

| | Limit, MiB | |
|---|---|---|
| Three more .NET processes | 768 | 256 each, as the Funnel API, which uses 83 to 149. Catalog's API and worker and Dashboard's API are the three |
| MongoDB | 1024 | Deployed with Catalog, with `--wiredTigerCacheSizeGB 0.5`. By default the cache takes half of the memory above 1 GB that the container sees; it used 213 MiB idle in a local run |
| RabbitMQ | 512 | Deployed with the outbox. Its memory high watermark is set from the limit, at 40 %; it used 92 MiB idle in a local run |
| Redis | 256 | With `maxmemory` at 128 MB and `allkeys-lru`; deployed with Dashboard's metrics, with no volume |
| Grafana Alloy | 192 | Deployed for observability. Its pipeline refuses data above 130 MiB and `GOMEMLIMIT` is 150 MiB; it used 44 MiB receiving Funnel's telemetry in a local run |
| **Total** | **2752** | |

That leaves **472 MiB** in the worst case, with every pod at its limit at the same moment, and about 200 while a second pod of one of the new services runs during its rollout. Each pod added also costs the node itself a few tens of MiB, in `k3s-server` and a `containerd` shim, which this margin has to cover. Against what the pods use today rather than their limits, the same additions leave about 2850 MiB.

**Phase 2 fits in 8 GB**, provided each new data store gets a memory limit and its own cache is capped below it, as the table says. The worst case is tight, so the limits above are a budget to keep, not a starting point to raise. Neither fallback of [`docs/roadmap.md`](../docs/roadmap.md), a larger instance or MongoDB on a managed free tier, is needed now. Measure again when the first of them is deployed.

### Memory with phase 2's services

On 2026-12-27, after Catalog's API and worker, MongoDB and RabbitMQ were deployed (PRs 56 and 57), `recovery.sh measure --for 120` took 25 samples while a rollout of `catalog-api`, `catalog-worker` and `funnel-api` ran. In MiB:

| | During a rollout, 120 s |
|---|---|
| Node: used, lowest to highest | 2663 to 2820 |
| Node: least left | 4956 |
| All pods | 1250 to 1334 |
| `sql-server-0` (limit 2048) | 667 |
| `mongodb-0` (limit 1024) | 146 |
| `traefik` | 107 |
| `funnel-api` (limit 256) | 99 |
| `rabbitmq-0` (limit 512) | 89 |
| `catalog-worker` (limit 256) | 87 |
| `catalog-api` (limit 256) | 62 |

The largest processes by resident memory were `k3s-server` with 968 MiB, `sqlservr` with 894, `dotnet` with 462 and `mongod` with 208. Every pod was running with no restart and no OOM kill; `sql-server-0`'s last restart was days before.

The new services and stores add about 490 MiB at the peak of a rollout, 2820 against 2331, close to the 2850 MiB left against use that the budget above expected. The node never had less than **4956 MiB left, 64 % of its memory**, and the budget's limits hold. Grafana Alloy and Redis are not deployed yet. Measure again once they are.

### Memory with phase 3's services

On 2026-12-27, after Dashboard and Redis were deployed (PRs 72 and 73), `recovery.sh measure --for 120` took 25 samples with no rollout running. The run is partial: the script stopped while printing a pod that used 0 MiB (fixed in PR 74), so the requests, limits and processes sections were not printed. In MiB:

| | At rest, 120 s |
|---|---|
| Node: used, lowest to highest | 2773 to 2844 |
| Node: least left | 4932 |
| All pods | 1456 to 1487 |
| `sql-server-0` (limit 2048) | 730 |
| `mongodb-0` (limit 1024) | 147 |
| `traefik` | 106 |
| `funnel-api` (limit 256) | 101 to 104 |
| `rabbitmq-0` (limit 512) | 83 |
| `catalog-api` (limit 256) | 70 to 79 |
| `catalog-worker` (limit 256) | 63 to 75 |
| `dashboard-api` (limit 256) | 54 to 62 |
| `redis` (limit 256) | 6 |

Every pod was running with no restart and no OOM kill. Dashboard and Redis add under 70 MiB at rest; the node never had less than **4932 MiB left, 63 % of its memory**, and the budget's limits hold. Grafana Alloy is not deployed yet.

From Windows, in Git Bash, the script needs `AWS_REGION`, `API_HOSTNAME`, and a `TMPDIR` that Windows can see.
