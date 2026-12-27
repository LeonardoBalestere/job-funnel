mock_provider "aws" {
  source          = "./tests/mocks"
  override_during = plan
}

variables {
  region               = "us-east-1"
  personal_site_origin = "https://example.com"
}

run "the_cluster_spans_two_zones_with_public_nodes_and_no_nat_gateway" {
  command = plan

  assert {
    condition     = length(aws_subnet.public) == 2 && alltrue([for s in aws_subnet.public : s.map_public_ip_on_launch])
    error_message = "EKS needs two zones; without a NAT gateway the nodes need public addresses."
  }

  assert {
    condition     = alltrue([for s in aws_subnet.public : s.tags["kubernetes.io/role/elb"] == "1"])
    error_message = "Traefik's load balancer must find the subnets."
  }
}

run "the_cluster_encrypts_its_secrets_logs_its_api_and_stays_in_standard_support" {
  command = plan

  assert {
    condition     = one(aws_eks_cluster.main.encryption_config).resources == toset(["secrets"])
    error_message = "Kubernetes Secrets must be encrypted with the cluster's key."
  }

  assert {
    condition     = contains(aws_eks_cluster.main.enabled_cluster_log_types, "audit")
    error_message = "The API's audit log must be kept."
  }

  assert {
    condition     = one(aws_eks_cluster.main.upgrade_policy).support_type == "STANDARD"
    error_message = "Extended support costs six times as much."
  }

  assert {
    condition     = one(aws_eks_cluster.main.access_config).authentication_mode == "API"
    error_message = "Access is granted by access entries, not the aws-auth ConfigMap."
  }
}

run "the_nodes_are_a_fixed_small_group" {
  command = plan

  assert {
    condition = (
      one(aws_eks_node_group.main.scaling_config).desired_size == 2
      && one(aws_eks_node_group.main.scaling_config).max_size == 2
      && aws_eks_node_group.main.instance_types == tolist(["t3.large"])
    )
    error_message = "Two t3.large nodes, never more, so the cost per hour is known."
  }
}

run "the_pipeline_deploys_with_infra_bases_role" {
  command = plan

  assert {
    condition     = aws_eks_access_entry.deploy.principal_arn == "arn:aws:iam::111122223333:role/job-funnel-deploy"
    error_message = "The deploy role must have an access entry."
  }

  assert {
    condition     = one(aws_eks_access_policy_association.deploy.access_scope).type == "cluster"
    error_message = "The deploy role administers the whole cluster, as it does the single-node one."
  }
}

run "only_the_demonstration_has_parameters" {
  command = plan

  assert {
    condition     = alltrue([for name in keys(aws_ssm_parameter.demo) : !strcontains(name, "Authentication") && !strcontains(name, "Tenancy") && !strcontains(name, "Reminders") && !strcontains(name, "Ingestion")])
    error_message = "No owner sign-in, tenant, Reminders or ingestion setting may exist: the cluster serves the demonstration alone."
  }

  assert {
    condition     = alltrue([for p in aws_ssm_parameter.demo : startswith(p.name, "/job-funnel-demo/")])
    error_message = "The demonstration's parameters must stay apart from the owner's."
  }

  assert {
    condition     = aws_ssm_parameter.demo["sql-server/MSSQL_SA_PASSWORD"].type == "SecureString" && aws_ssm_parameter.demo["funnel-api/ConnectionStrings__Funnel"].type == "SecureString"
    error_message = "The database's password must be encrypted at rest."
  }
}

run "more_than_four_nodes_is_refused" {
  command = plan

  variables {
    node_count = 5
  }

  expect_failures = [var.node_count]
}
