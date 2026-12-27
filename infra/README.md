# Infrastructure

The permanent environment of [ADR 0010](../docs/adr/0010-single-node-k3s-with-in-cluster-data-stores.md), in Terraform.

| Stack | What it creates | State |
|---|---|---|
| [`bootstrap/`](./bootstrap) | The S3 bucket that holds the state of the other stacks: versioned, encrypted, private, TLS only | Local, run once |
| [`base/`](./base) | Network, the k3s node, its data volume and fixed address, ECR repositories, the API's DNS record, the pipeline's OIDC deploy role, and the bucket for SQL Server's backups | In the bucket, locked with an S3 lock file |
| [`managed/`](../deploy/managed/README.md) | The on-demand EKS cluster for demonstrations (#79): its network, the cluster and two nodes, the EBS CSI driver, the deploy role's access, and the demonstration's parameters under `/job-funnel-demo/`. Created and destroyed by hand | In the same bucket, under `managed/` |
| [`local/`](./local/README.md) | Not a stack: the sign-in of `base`, emulated in LocalStack on a developer's machine | None |

The identity provider (Cognito, [ADR 0009](../docs/adr/0009-amazon-cognito-as-identity-provider.md)) is not here yet; it arrives with the sign-in work.

## What `base` builds

- **Network.** A VPC with one public subnet in one availability zone and an internet gateway. No NAT gateway. The node's security group opens only TCP 80 and 443; the VPC's default security group is emptied.
- **Node.** An auto scaling group of one spot instance, x86 only, from a list of 8 GB instance types, in the same zone. Ubuntu 24.04, resolved from Canonical's public parameter at every launch. IMDSv2 required, with a hop limit of one so pods cannot reach instance metadata. No SSH key and no SSH port: access is through Session Manager.
- **Persistence.** An encrypted gp3 data volume and an elastic IP, both protected from `terraform destroy`. The start script ([`templates/node-start.sh.tftpl`](./base/templates/node-start.sh.tftpl)) of every new instance associates the address, waits for the volume to be released by the previous instance, attaches and mounts it at `/data`, and installs k3s with `--data-dir /data/k3s`. `/etc/rancher` is also kept on the volume, and the node always registers under the same name, so a replacement instance takes over the existing cluster rather than joining it as a new node. The script also installs the Kubernetes ECR credential provider, checked against a pinned SHA-256, so the kubelet pulls service images with the node's role and no stored registry password. The node's role may also read the parameters under `/job-funnel/`, which deployments copy into the services' Secrets ([`deploy/README.md`](../deploy/README.md#secrets)).
- **Backups.** The bucket SQL Server's backups go to, `<name>-backups-<account id>` ([`backups.tf`](./base/backups.tf)): versioned, encrypted, private and TLS only, with backups expiring after `backup_retention_days` (35 by default). The node's role may only put objects into it, not read, list or delete them; restores read with the owner's credentials. Terraform writes its name to `/job-funnel/sql-server/BACKUP_BUCKET`, where the deployment finds it. The bucket is protected from `terraform destroy`. The runbook is [`deploy/backups.md`](../deploy/backups.md).
- **Registry.** One ECR repository per service image (`job-funnel/<image>`), immutable tags, scan on push, and a lifecycle policy that expires untagged images after a day and keeps the 20 most recent.
- **DNS.** An `A` record for the API host in the owner's existing hosted zone, pointing at the elastic IP.
- **Identity.** A Cognito user pool whose one user is the owner (`owner_email`), created by Terraform; nobody can sign up, and the owner receives a temporary password by e-mail. A public app client for the web app in the personal site: the authorization code flow only, no secret, so the app must send a PKCE challenge, with the callback and sign-out URLs on `personal_site_origin`. The hosted sign-in domain is `<name>-<account id>.auth.<region>.amazoncognito.com`; the `sign_in` output has everything the web app needs. Terraform also writes the sign-in configuration of Funnel's and Catalog's APIs under `/job-funnel/funnel-api/` and `/job-funnel/catalog-api/`: the pool's issuer, the app client, the owner's subject, whose id is also the owner's tenant id, and the allowed origin ([`identity.tf`](./base/identity.tf)). The user is protected from `terraform destroy`: a new user would have a new subject, and so a new, empty tenant. For the search agent, a resource server `job-funnel` with the one scope `ingest`, and a second public app client, `<name>-search-agent`, which may ask only for `openid` and `job-funnel/ingest` and returns only to Claude's connector callback (`search_agent_callback_urls`); its id and the scope go to `/job-funnel/catalog-api/Ingestion__ClientId` and `Ingestion__Scope`, and the `search_agent_connector` output has what Claude's connector dialog asks for ([`deploy/README.md`](../deploy/README.md#the-search-agents-mcp-server)).
- **Deploy role.** A GitHub OIDC identity provider and a role whose trust requires, by exact match, the audience `sts.amazonaws.com` and the subject `repo:LeonardoBalestere@60142335/job-funnel@1460321707:ref:refs/heads/main`. The repository uses GitHub's immutable OIDC subjects, which carry the owner's and the repository's numeric IDs (`github_repository_ids`). The role can push to the service repositories find the instance tagged `JobFunnelRole=node`, send it `AWS-RunShellScript`, and read that command's result. Nothing else.

A change to the launch template, such as the start script or the k3s channel, replaces the instance through an instance refresh. With one node this means a few minutes of downtime, the same as a spot interruption.

## Tests and checks

Both stacks have `terraform test` suites that plan against a mocked AWS provider, so they need no credentials:

```sh
cd infra/base
terraform init -backend=false
terraform test
```

The `Infrastructure` workflow runs `terraform fmt -check`, `validate` and `test` for both stacks, and Trivy over `infra/`, failing on any high or critical finding. A finding accepted by design is ignored with a `#trivy:ignore:<id>` comment next to the resource, together with the reason.

## Owner setup

Needs the AWS CLI, Terraform 1.11 or later, credentials for the AWS account with administrator rights, and a domain with a public hosted zone in Route 53. If the domain is registered elsewhere, create the hosted zone in Route 53 first and point the registrar's name servers at it.

### 1. Bootstrap the state bucket (once)

```sh
cd infra/bootstrap
terraform init
terraform apply -var region=us-east-1
```

Note the `state_bucket` output. This stack keeps its state in `infra/bootstrap/terraform.tfstate`, which git ignores. Keep that file somewhere safe; if it is lost, the bucket is not affected, and the state can be rebuilt with `terraform import aws_s3_bucket.state <bucket>` and the same for the bucket's other settings.

### 2. Configure `base`

```sh
cd infra/base
cp backend.hcl.example backend.hcl
cp terraform.tfvars.example terraform.tfvars
```

Fill in the bucket and region in `backend.hcl`, and the region, availability zone, hosted zone, API host name, personal site's origin and owner's e-mail in `terraform.tfvars`. The sign-in callback and sign-out routes default to `/funnel/signed-in` and `/funnel` on the personal site; set `sign_in_callback_path` and `sign_out_path` if its routes differ. Both files are ignored by git.

An account on the AWS Free plan launches only Free Tier eligible instance types, and none of the default `instance_types` is one: the auto scaling group fails with "The specified instance type is not eligible for Free Tier". `aws freetier get-account-plan-state` shows the plan. On the Free plan, set the one eligible x86 type with 8 GB in `terraform.tfvars`:

```hcl
instance_types = ["m7i-flex.large"]
```

AWS closes a Free plan account when its credits run out or the plan expires, unless the owner upgrades it to a paid plan first, so the environment lasts only until then without the upgrade.

The account can have only one OIDC provider for `token.actions.githubusercontent.com`. If it already has one, import it before applying:

```sh
terraform import aws_iam_openid_connect_provider.github arn:aws:iam::<account-id>:oidc-provider/token.actions.githubusercontent.com
```

### 3. Apply

```sh
terraform init -backend-config=backend.hcl
terraform apply
```

The outputs give the API host, the fixed address, the repository URLs and the deploy role's ARN.

### 4. Verify

The instance takes a few minutes to start k3s. Find it and open a Session Manager session (needs the [Session Manager plugin](https://docs.aws.amazon.com/systems-manager/latest/userguide/session-manager-working-with-install-plugin.html) for the AWS CLI):

```sh
aws ec2 describe-instances --filters Name=tag:JobFunnelRole,Values=node Name=instance-state-name,Values=running --query 'Reservations[].Instances[].InstanceId' --output text
```

```sh
aws ssm start-session --target <instance-id>
```

Inside the session:

```sh
sudo k3s kubectl get nodes
```

The node `job-funnel` must be `Ready`. If it is not, the start script's log is in `/var/log/job-funnel-node-start.log`.

Then check that the API host resolves to the fixed address:

```sh
dig +short api.example.com
```

```sh
terraform output public_ip
```

To check recovery, interrupt the instance on purpose with the drill in [`deploy/recovery.md`](../deploy/recovery.md): the auto scaling group starts a replacement, which re-attaches the volume and the address, and the drill checks that the same node, the API and its data are back.

### 5. Sign in as the owner

Cognito e-mails the owner a temporary password when the user is created. The web app signs in through the hosted pages with the authorization code flow and PKCE, using the values in `terraform output sign_in`; on first sign-in Cognito asks for a new password. To check a token without the web app, make a PKCE pair for this check only:

```bash
verifier=$(openssl rand -base64 48 | tr '+/' '-_' | tr -d '=[:space:]')
challenge=$(printf '%s' "$verifier" | openssl dgst -sha256 -binary | openssl base64 -A | tr '+/' '-_' | tr -d '=')
echo "$challenge"
```

Open in a browser, with the challenge just printed:

```text
<hosted_ui>/oauth2/authorize?response_type=code&client_id=<client_id>&redirect_uri=<callback_url>&scope=openid+email&code_challenge_method=S256&code_challenge=<challenge>
```

Sign in, take the `code` from the address the browser is sent to, and exchange it in the same shell, which still holds the verifier. The code is valid for five minutes and only once; a verifier that does not match the challenge also uses it up, with `invalid_request`.

```bash
curl -s -X POST '<hosted_ui>/oauth2/token' -d grant_type=authorization_code -d client_id='<client_id>' -d redirect_uri='<callback_url>' -d code='<code>' -d code_verifier="$verifier"
```

Then call Funnel with the `access_token` from the answer; it lists the owner's opportunities, not the demonstration's:

```bash
curl -s -H 'Authorization: Bearer <access_token>' https://<api host>/v1/opportunities
```

Funnel reads its sign-in configuration at start, so deploy it once after the first apply.
