output "api_hostname" {
  description = "Host name of the API."
  value       = aws_route53_record.api.fqdn
}

output "public_ip" {
  description = "The node's fixed public address."
  value       = aws_eip.node.public_ip
}

output "node_autoscaling_group" {
  description = "Auto scaling group of the node; its one instance is the Session Manager target."
  value       = aws_autoscaling_group.node.name
}

output "data_volume_id" {
  description = "The persistent data volume."
  value       = aws_ebs_volume.data.id
}

output "backup_bucket" {
  description = "The bucket SQL Server's backups are uploaded to; restores read from it (deploy/backups.md)."
  value       = aws_s3_bucket.backups.bucket
}

output "repository_urls" {
  description = "ECR repository URL per service image."
  value       = { for image, repository in aws_ecr_repository.service : image => repository.repository_url }
}

output "deploy_role_arn" {
  description = "Role the pipeline assumes through GitHub OIDC."
  value       = aws_iam_role.deploy.arn
}

output "sign_in" {
  description = "What the web app in the personal site needs to sign the owner in with the authorization code flow and PKCE."
  value = {
    issuer       = local.cognito_issuer
    client_id    = aws_cognito_user_pool_client.web.id
    hosted_ui    = "https://${aws_cognito_user_pool_domain.owner.domain}.auth.${var.region}.amazoncognito.com"
    callback_url = one(aws_cognito_user_pool_client.web.callback_urls)
    sign_out_url = one(aws_cognito_user_pool_client.web.logout_urls)
  }
}

output "search_agent_connector" {
  description = "What to enter in Claude's custom connector dialog for the search agent (deploy/README.md)."
  value = {
    client_id = aws_cognito_user_pool_client.search_agent.id
    scope     = local.ingestion_scope
  }
}


output "demo_api_hostname" {
  description = "The on-demand EKS cluster's host name (infra/managed), which the deploy role may point at its load balancer."
  value       = local.demo_api_hostname
}
