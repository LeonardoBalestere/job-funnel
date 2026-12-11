# Funnel's sign-in on a developer's machine: the user pool of ../base/identity.tf in LocalStack,
# so the authorization code flow with PKCE and the token checks run as they do in AWS (ADR 0009).
# Keep the pool and the client in step with that file. What differs is local by intent: fixed IDs,
# so nothing has to be copied after an apply, and callbacks on the local site.
#
# Nothing here can reach AWS: the credentials are fake and the only endpoints are LocalStack's.

terraform {
  required_version = ">= 1.11"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
  }
}

provider "aws" {
  region     = "us-east-1"
  access_key = "test"
  secret_key = "test"

  skip_credentials_validation = true
  skip_metadata_api_check     = true
  skip_requesting_account_id  = true

  endpoints {
    cognitoidp = local.endpoint
    sts        = local.endpoint
  }
}

locals {
  pool_id      = "us-east-1_jobfunnel"
  client_id    = "funnel-local"
  site_origins = ["http://localhost:4200"]

  # The owner and, above, the client of appsettings.Development.json, so both local sign-ins share
  # them and the API only needs the issuer.
  owner_subject = "00000000-0000-4000-8000-00000000d0e0"
  owner_email   = "owner@example.com"

  endpoint   = "http://localhost.localstack.cloud:4566"
  cli_target = "--endpoint-url ${local.endpoint} --user-pool-id ${aws_cognito_user_pool.owner.id} --username ${local.owner_email}"
}

resource "aws_cognito_user_pool" "owner" {
  name = "job-funnel"

  # LocalStack takes the pool's ID from this tag.
  tags = { _custom_id_ = local.pool_id }

  username_attributes      = ["email"]
  auto_verified_attributes = ["email"]

  admin_create_user_config {
    allow_admin_create_user_only = true
  }

  password_policy {
    minimum_length                   = 14
    require_lowercase                = true
    require_uppercase                = true
    require_numbers                  = true
    require_symbols                  = true
    temporary_password_validity_days = 3
  }

  mfa_configuration = "OPTIONAL"

  software_token_mfa_configuration {
    enabled = true
  }

  account_recovery_setting {
    recovery_mechanism {
      name     = "verified_email"
      priority = 1
    }
  }
}

resource "aws_cognito_user_pool_domain" "owner" {
  domain       = "job-funnel"
  user_pool_id = aws_cognito_user_pool.owner.id
}

resource "aws_cognito_user_pool_client" "web" {
  # LocalStack takes the client's ID from what follows the prefix.
  name         = "_custom_id_:${local.client_id}"
  user_pool_id = aws_cognito_user_pool.owner.id

  generate_secret                      = false
  allowed_oauth_flows_user_pool_client = true
  allowed_oauth_flows                  = ["code"]
  allowed_oauth_scopes                 = ["openid", "email"]
  supported_identity_providers         = ["COGNITO"]
  callback_urls                        = [for origin in local.site_origins : "${origin}/funnel/signed-in"]
  logout_urls                          = [for origin in local.site_origins : "${origin}/funnel"]

  # The password flow exists only here, to get a token from the command line (README.md).
  explicit_auth_flows           = ["ALLOW_REFRESH_TOKEN_AUTH", "ALLOW_ADMIN_USER_PASSWORD_AUTH"]
  prevent_user_existence_errors = "ENABLED"
  enable_token_revocation       = true

  access_token_validity  = 60
  id_token_validity      = 60
  refresh_token_validity = 7

  token_validity_units {
    access_token  = "minutes"
    id_token      = "minutes"
    refresh_token = "days"
  }
}

# The AWS provider ignores a chosen sub, so the AWS CLI creates the user. The creation date replaces
# the user whenever the pool is new, such as after `lstk reset`.
resource "terraform_data" "owner" {
  triggers_replace = [aws_cognito_user_pool.owner.creation_date, local.owner_subject]

  provisioner "local-exec" {
    command = "aws cognito-idp admin-create-user ${local.cli_target} --message-action SUPPRESS --user-attributes Name=sub,Value=${local.owner_subject} Name=email,Value=${local.owner_email} Name=email_verified,Value=true"

    # Fake credentials here too, so the CLI never picks up a real profile.
    environment = {
      AWS_ACCESS_KEY_ID     = "test"
      AWS_SECRET_ACCESS_KEY = "test"
      AWS_REGION            = "us-east-1"
      AWS_PAGER             = ""
    }
  }
}

resource "terraform_data" "owner_password" {
  triggers_replace = [terraform_data.owner.id, sha256(var.owner_password)]

  provisioner "local-exec" {
    command = "aws cognito-idp admin-set-user-password ${local.cli_target} --password ${var.owner_password} --permanent"

    environment = {
      AWS_ACCESS_KEY_ID     = "test"
      AWS_SECRET_ACCESS_KEY = "test"
      AWS_REGION            = "us-east-1"
      AWS_PAGER             = ""
    }
  }
}

variable "owner_password" {
  description = "The local owner's password, chosen per machine in terraform.tfvars, which git ignores."
  type        = string
  sensitive   = true

  # The pool's policy, and only characters every shell passes through unchanged.
  validation {
    condition = (
      can(regex("^[A-Za-z0-9._+=-]{14,}$", var.owner_password)) &&
      can(regex("[a-z]", var.owner_password)) && can(regex("[A-Z]", var.owner_password)) &&
      can(regex("[0-9]", var.owner_password)) && can(regex("[._+=-]", var.owner_password))
    )
    error_message = "At least 14 characters, with lower case, upper case, a digit and one of . _ + = - and nothing else."
  }
}

output "sign_in" {
  description = "What the API and the web app need to use this pool."
  value = {
    issuer        = "${local.endpoint}/${aws_cognito_user_pool.owner.id}"
    client_id     = aws_cognito_user_pool_client.web.id
    owner_subject = local.owner_subject
    hosted_ui     = "${local.endpoint}/_aws/cognito-idp"
    username      = local.owner_email
  }
}
