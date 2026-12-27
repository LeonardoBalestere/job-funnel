# Backups and restore

Runbook for SQL Server's backups: how they are taken, how to see that they work, and how to restore from them. The owner's data must survive the loss of the instance and of its data volume ([ADR 0010](../docs/adr/0010-single-node-k3s-with-in-cluster-data-stores.md)), so the backups live off the node, in S3.

| Path | What it holds |
|---|---|
| [`infra/base/backups.tf`](../infra/base/backups.tf) | The backup bucket, and the parameter that names it |
| [`charts/sql-server/templates/backup-cronjob.yaml`](./charts/sql-server/templates/backup-cronjob.yaml) | The hourly backup job |
| [`charts/sql-server/files/backup.sh`](./charts/sql-server/files/backup.sh), [`upload.sh`](./charts/sql-server/files/upload.sh) | Its two steps: take the backup, upload it |
| [`restore/restore.sh`](./restore/restore.sh) | The restore, run from the owner's machine |
| [`node/restore.sh`](./node/restore.sh) | What the restore runs on the node |

## What is backed up

The `Funnel` database, by the `sql-server-backup` CronJob in the `job-funnel` namespace, at minute 5 of every hour (UTC):

- The first run of each UTC day takes a **full backup**; every other run takes a **log backup**, so at most an hour of changes is at risk. A full backup is also taken whenever the log chain has not started (a new database) or the database was restored since its last full backup.
- Each run first makes sure the database uses the **full recovery model**, without which there are no log backups. A database in another model is switched and gets a full backup.
- Every backup is written with checksums and read back (`RESTORE VERIFYONLY`) before it is uploaded. Until then its file ends in `.unverified`, which the upload does not take, so a backup that failed verification or was cut short never reaches the bucket. The next run removes it and takes a full backup, since the log backups after a discarded one could not be restored.

The bucket is `job-funnel-backups-<account id>` (`terraform output -raw backup_bucket` in `infra/base`). Keys are `Funnel/full/<UTC time>.bak` and `Funnel/log/<UTC time>.trn`, such as `Funnel/log/20261206T140500Z.trn`. The bucket blocks all public access, refuses requests without TLS, is encrypted with S3-managed keys and versioned. Backups expire after `backup_retention_days` (35 by default); a version overwritten or expired is removed a week later.

The node's role may only **put** objects into the bucket: it cannot read, list or delete a backup, so a compromised node cannot destroy them. Restores therefore read with the owner's credentials.

### How a run works

The job's pod has two steps, so each runs from an image that has its tool:

1. `backup`, from SQL Server's image: connects to `sql-server:1433` as `sa` and writes the backup to `backup/` on SQL Server's own volume, which it mounts, and names it `Funnel.<full|log>.<UTC time>.<bak|trn>` once it is verified.
2. `upload`, from the AWS CLI's image: mounts that directory, uploads every backup in it, oldest first, and removes each once uploaded. A backup whose upload failed stays there and goes with the next run.

Pods cannot reach the instance's metadata, where the node's role is: its hop limit is one. The job's pod runs in the node's network instead, which is what gives the upload the role's credentials. It is the only pod that does; Trivy's finding on it is accepted in [`.trivyignore.yaml`](./.trivyignore.yaml).

The bucket's name reaches the job as the `BACKUP_BUCKET` key of `sql-server-parameters`, from the `/job-funnel/sql-server/BACKUP_BUCKET` parameter that `infra/base` writes; the region comes from the deployment.

## Checking the backups

In a Session Manager session on the node ([`infra/README.md`](../infra/README.md#4-verify)):

```sh
sudo k3s kubectl -n job-funnel get cronjob sql-server-backup
```

```sh
sudo k3s kubectl -n job-funnel get jobs --selector app.kubernetes.io/component=backup
```

A **failed backup** shows as a job with `0/1` completions and a `Failed` condition; the last three failed jobs are kept with their pods. Its log says why, and ends with a line that starts with `ERROR:`, such as `ERROR: the backup of Funnel failed` or `ERROR: the upload of the backups failed`:

```sh
sudo k3s kubectl -n job-funnel logs job/<job name> --all-containers
```

A failed run, and two hours without a successful one, also alert the owner by e-mail through Grafana Cloud: each run reports its outcome through Alloy ([`README.md`](./README.md#alerts), which says how to see, silence and test the alerts).

To take a backup now:

```sh
sudo k3s kubectl -n job-funnel create job --from=cronjob/sql-server-backup sql-server-backup-now
```

## Restoring

[`restore/restore.sh`](./restore/restore.sh) runs on the owner's machine, with the owner's AWS credentials, the AWS CLI and `jq`. It lists the backups, presigns the ones it needs for an hour, and sends the node a Systems Manager command that downloads them into SQL Server's pod and restores them: the latest full backup, then every log backup after it, in order, and only then brings the database online. A gap in the log chain fails the restore before that, so a restore never leaves a database online with data missing in the middle.

The presigned URLs are part of the command's parameters, which the Run Command history keeps; they expire after an hour.

```sh
export AWS_REGION=<region> BACKUP_BUCKET=$(cd infra/base && terraform output -raw backup_bucket)
```

### Check a restore

```sh
deploy/restore/restore.sh check
```

Takes a backup now, restores the latest full backup and the log backups after it into a separate database, `Funnel_RestoreCheck`, and compares it with `Funnel` table by table, every row of every column. Row-level security hides every row from a session bound to no tenant, so the comparison reads `Funnel` one tenant at a time, for each tenant in the copy, and checks that `Funnel`'s total row counts, which row-level security does not filter, match the copy's. The copy is dropped once it matches. Any difference fails the command and keeps the copy for a look. The output ends like this:

```text
dbo.__EFMigrationsHistory: 1 rows in Funnel, 1 restored, 0 differ
funnel.Opportunities: 19 rows in Funnel, 19 restored, 0 differ
funnel.Transitions: 27 rows in Funnel, 27 restored, 0 differ
The restored copy matches the source.
```

A change made through the API between the backup and the comparison shows as a difference; run it again.

Run it after the first deployment with backups, after any change to them, and every few months. Record each run below.

### Restore Funnel after losing it

When SQL Server's data is lost with the instance and its volume:

1. Bring the node and SQL Server back: apply `infra/base` and re-run the last deployment. SQL Server starts empty and the migrations create an empty `Funnel`.
2. Note the time of the loss, in UTC, as `20261206T140000Z`. The backup job keeps running, and backs up the new, empty database too; `--until` keeps the restore to the backups taken before the loss.
3. In a session on the node, stop the API, so nothing holds the database:

   ```sh
   sudo k3s kubectl -n job-funnel scale deployment funnel-api --replicas=0
   ```

4. Restore, from the owner's machine:

   ```sh
   deploy/restore/restore.sh replace --until <time of the loss>
   ```

5. Start the API again, and check its health:

   ```sh
   sudo k3s kubectl -n job-funnel scale deployment funnel-api --replicas=1
   ```

The next backup is a full one, since the database was restored since its last full backup, and starts a new log chain. To restore `Funnel` to an earlier time for any other reason, the same steps apply, from step 3.

## Tests

The `Build, style and tests` job runs [`restore/tests/backup_restore_test.sh`](./restore/tests/backup_restore_test.sh): SQL Server in Docker, with the schema and demonstration data of the API's own migrations and an owner tenant's opportunities added between backups. It runs the backup job's two scripts as the CronJob does, then `restore.sh check` and `restore.sh replace --until`, with stand-ins only for AWS (the bucket is a directory) and Kubernetes (the pod is the container). It covers the full and log backups, the switch to the full recovery model, a failed backup, a copy that matches and one that does not, a restore to a point in time, a backup that fails to download, and a broken log chain. Locally, with Docker and the API built in Release:

```sh
dotnet build --configuration Release
deploy/restore/tests/backup_restore_test.sh
```

The chart's tests cover the CronJob, and [`backup_test.sh`](./charts/sql-server/files/tests/backup_test.sh) and [`upload_test.sh`](./charts/sql-server/files/tests/upload_test.sh), in `charts/sql-server/files/tests/`, cover the two steps against stand-ins, a backup that fails verification included.

## Restore checks

| Date | Where | Restored | Result |
|---|---|---|---|
| 2026-12-06 | SQL Server 2025 Express in Docker, the backup and restore test | A full backup and 2 log backups, with the owner's and the demonstration's tenants | `funnel.Opportunities` 19 rows and `funnel.Transitions` 27 rows, 0 differ: matches |
| 2026-12-08 | The permanent environment, `restore.sh check` | A full backup taken by the check, with no log backup after it yet | `funnel.Opportunities` 16 rows and `funnel.Transitions` 24 rows, 0 differ: matches |
