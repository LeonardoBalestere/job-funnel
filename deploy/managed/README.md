# The managed cluster on demand

An EKS cluster that runs the same charts as the single-node cluster, for a demonstration, and is
destroyed after it (#79). It serves **only the demonstration tenant**: none of the owner's
parameters exist under `/job-funnel-demo/`, so the APIs have no Cognito issuer, every request is
anonymous, and an owner's token is refused with 401. Funnel seeds the demonstration's funnel into
its own, empty database on its first start. There is no import, no search agent, no Reminders and
no telemetry export (Alloy is not deployed without its parameters).

| Part | Where |
|---|---|
| The cluster, its network, the EBS CSI driver, the deploy role's access, the demonstration's parameters | [`infra/managed`](../../infra/managed) |
| Each chart's values on this cluster: gp3 volumes, `deployment.environment.name=managed`, no SQL Server backup | [`deploy/environments/managed`](../environments/managed) |
| The storage class, Traefik behind an AWS load balancer, the host name, the four services | [`deploy.sh`](./deploy.sh), run by the **Managed cluster** workflow |
| Removing what the cluster made outside Terraform before `terraform destroy` | [`teardown.sh`](./teardown.sh), the same workflow with `teardown` |

A merge to main never deploys here: the workflow runs only when started by hand, from main.

## Cost

While the cluster exists, about **USD 0.30 an hour** in us-east-1, at list prices as of
December 2026 (check the current ones before relying on this):

| Item | Per hour |
|---|---|
| EKS control plane, standard support | 0.10 |
| Two t3.large nodes, on demand | 0.17 |
| Classic load balancer in front of Traefik | 0.025 |
| Public IPv4 addresses (two nodes, the load balancer) | about 0.015 |
| EBS: two 20 GiB node disks and 13 GiB of data volumes, gp3 | under 0.01 |

The KMS key for Kubernetes Secrets costs USD 1 a month, prorated while it exists, and nothing once
scheduled for deletion. The control plane's logs are kept 30 days, and deleted with the cluster. A two-hour demonstration costs
under one dollar; a cluster forgotten for a month, about USD 220.

## One-time setup

`infra/base` must be applied with this change first: it gives the deploy role `eks:DescribeCluster`
on `job-funnel-demo`, read access to `/job-funnel-demo/`, and the right to write the one host name
`demo.<api hostname>` (the `demo_api_hostname` output) in the owner's zone, and nothing else.

```sh
cd infra/managed
cp ../base/backend.hcl .            # the same state bucket
cp terraform.tfvars.example terraform.tfvars   # region and personal_site_origin
terraform init -backend-config=backend.hcl
```

## Bring it up

1. Create the cluster, from the owner's machine (about 15 minutes; billing starts here):

   ```sh
   cd infra/managed
   terraform apply
   ```

2. Deploy the services: in GitHub, **Actions → Managed cluster → Run workflow** on `main`, action
   `deploy`. By default it deploys the images of main's latest commit, which the CI already pushed;
   `image_tag` picks another commit. It creates the `gp3` storage class, installs Traefik (chart
   version pinned in `deploy.sh`) with a load balancer, points `demo.<api hostname>` at it, and runs
   [`deploy/node/deploy.sh`](../node/deploy.sh) for each service with this cluster's values and
   `/job-funnel-demo/`. cert-manager then gets the host name's certificate from Let's Encrypt.

3. Check it:

   ```sh
   curl -s https://demo.<api hostname>/health/ready
   curl -s https://demo.<api hostname>/v1/opportunities | jq length   # the demonstration's funnel
   ```

   The personal site's API address must point at the demonstration host for the site to use this
   cluster; otherwise, call it directly.

## Tear it down

1. **Actions → Managed cluster → Run workflow**, action `teardown`. It deletes the services'
   namespace, which deletes the data stores' EBS volumes, uninstalls Traefik, which deletes the load
   balancer, and removes the host name. Skipping it leaves the load balancer holding the VPC, and
   `terraform destroy` then fails on the subnets.
2. From the owner's machine:

   ```sh
   cd infra/managed
   terraform destroy
   ```

   Billing stops when it finishes. The demonstration's parameters are destroyed with it; the next
   `apply` generates a new database password.

3. Confirm nothing is left: `aws eks list-clusters`, and no `kubernetes.io/cluster/job-funnel-demo`
   volumes in `aws ec2 describe-volumes --filters Name=tag-key,Values=kubernetes.io/cluster/job-funnel-demo`.

## Known limits

- Service type `LoadBalancer` is served by EKS's built-in AWS cloud provider, which creates a
  classic load balancer. The AWS Load Balancer Controller would give an NLB, at the cost of one more
  component to install and give a role to; not worth it for a cluster that lives hours.
- The Kubernetes API is public (no NAT gateway, and GitHub's runners have no fixed addresses); every
  call still needs an IAM identity with an access entry: the owner who applied it, and the deploy
  role. `api_access_cidrs` narrows it.
- Nothing here has been applied yet: the Terraform is checked with `terraform test` against a mocked
  provider, and the scripts against stand-ins.
