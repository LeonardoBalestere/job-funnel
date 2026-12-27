# The pipeline's identity: GitHub Actions exchanges its OIDC token for this role, with no stored
# AWS keys. The role can push the service images and run a command on the node, which is how
# deployments reach a cluster whose API is not exposed (ADR 0010).

locals {
  github_oidc_host = "token.actions.githubusercontent.com"

  # The immutable subject's form: repo:<owner>@<owner id>/<name>@<repository id>:ref:<ref>.
  github_owner     = split("/", var.github_repository)[0]
  github_name      = split("/", var.github_repository)[1]
  github_oidc_repo = "${local.github_owner}@${var.github_repository_ids.owner}/${local.github_name}@${var.github_repository_ids.repository}"

  # The on-demand EKS cluster's name (infra/managed's default) and the demonstration's host name.
  managed_cluster_name = "job-funnel-demo"
  demo_api_hostname    = "demo.${var.api_hostname}"
}

# One provider per account and URL. If the account already has it, import it; see infra/README.md.
# The thumbprint is not listed: AWS validates GitHub's certificate against its own trusted authorities.
resource "aws_iam_openid_connect_provider" "github" {
  url            = "https://${local.github_oidc_host}"
  client_id_list = ["sts.amazonaws.com"]
}

resource "aws_iam_role" "deploy" {
  name        = "${var.name}-deploy"
  description = "Assumed by GitHub Actions on the main branch of ${var.github_repository}"

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Federated = aws_iam_openid_connect_provider.github.arn }
      Action    = "sts:AssumeRoleWithWebIdentity"
      Condition = {
        # Exact match: pull requests, other branches, tags and environments get a different subject.
        StringEquals = {
          "${local.github_oidc_host}:aud" = "sts.amazonaws.com"
          "${local.github_oidc_host}:sub" = "repo:${local.github_oidc_repo}:ref:refs/heads/main"
        }
      }
    }]
  })
}

# The registry token, instance lookup and command results cannot be limited to a resource.
resource "aws_iam_role_policy" "deploy" {
  name = "push-images-and-deploy"
  role = aws_iam_role.deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid      = "SignInToTheRegistry"
        Effect   = "Allow"
        Action   = "ecr:GetAuthorizationToken"
        Resource = "*"
      },
      {
        Sid    = "PushServiceImages"
        Effect = "Allow"
        Action = [
          "ecr:BatchCheckLayerAvailability",
          "ecr:BatchGetImage",
          "ecr:InitiateLayerUpload",
          "ecr:UploadLayerPart",
          "ecr:CompleteLayerUpload",
          "ecr:PutImage",
        ]
        Resource = [for repository in aws_ecr_repository.service : repository.arn]
      },
      {
        Sid      = "UseTheShellDocument"
        Effect   = "Allow"
        Action   = "ssm:SendCommand"
        Resource = "arn:${data.aws_partition.current.partition}:ssm:${var.region}::document/AWS-RunShellScript"
      },
      {
        Sid       = "SendItToTheNode"
        Effect    = "Allow"
        Action    = "ssm:SendCommand"
        Resource  = "${local.ec2_arn_prefix}:instance/*"
        Condition = { StringEquals = { "ssm:resourceTag/${local.node_tag_key}" = local.node_tag_value } }
      },
      {
        # The auto scaling group replaces the instance, so the pipeline finds its current id by tag.
        Sid      = "FindTheNode"
        Effect   = "Allow"
        Action   = "ec2:DescribeInstances"
        Resource = "*"
      },
      {
        # Lets the pipeline wait for the command and fail when the deployment fails.
        Sid      = "ReadTheCommandResult"
        Effect   = "Allow"
        Action   = "ssm:GetCommandInvocation"
        Resource = "*"
      },
      {
        # The on-demand EKS cluster (#79, infra/managed), deployed only when the owner runs the
        # managed-cluster workflow: the cluster, the demonstration's parameters, its one host name.
        Sid      = "FindTheManagedCluster"
        Effect   = "Allow"
        Action   = "eks:DescribeCluster"
        Resource = "arn:${data.aws_partition.current.partition}:eks:${var.region}:${data.aws_caller_identity.current.account_id}:cluster/${local.managed_cluster_name}"
      },
      {
        Sid      = "ReadTheDemonstrationParameters"
        Effect   = "Allow"
        Action   = ["ssm:GetParametersByPath", "ssm:GetParameter"]
        Resource = "arn:${data.aws_partition.current.partition}:ssm:${var.region}:${data.aws_caller_identity.current.account_id}:parameter/${local.managed_cluster_name}/*"
      },
      {
        Sid      = "FindTheZone"
        Effect   = "Allow"
        Action   = "route53:ListHostedZonesByName"
        Resource = "*"
      },
      {
        Sid      = "PointTheDemonstrationHostName"
        Effect   = "Allow"
        Action   = "route53:ChangeResourceRecordSets"
        Resource = data.aws_route53_zone.owner.arn
        Condition = {
          "ForAllValues:StringEquals" = {
            "route53:ChangeResourceRecordSetsNormalizedRecordNames" = [local.demo_api_hostname]
            "route53:ChangeResourceRecordSetsRecordTypes"           = ["CNAME"]
          }
        }
      },
      {
        # Each merge's reminders image becomes the function's code (reminders.tf), once it exists.
        Sid      = "DeployTheRemindersFunction"
        Effect   = "Allow"
        Action   = ["lambda:GetFunction", "lambda:UpdateFunctionCode"]
        Resource = "arn:${data.aws_partition.current.partition}:lambda:${var.region}:${data.aws_caller_identity.current.account_id}:function:${local.reminders_name}"
      },
    ]
  })
}
