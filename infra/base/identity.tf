# The owner signs in through Cognito (ADR 0009). The pool has one user, the owner, created here;
# nobody can sign up. The web app in the personal site is a public client: it has no secret and
# uses the authorization code flow with PKCE.

resource "aws_cognito_user_pool" "owner" {
  name                = var.name
  deletion_protection = "ACTIVE"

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

# The hosted sign-in pages. A Cognito domain prefix is global across all accounts, so it carries the
# account ID.
resource "aws_cognito_user_pool_domain" "owner" {
  domain       = "${var.name}-${data.aws_caller_identity.current.account_id}"
  user_pool_id = aws_cognito_user_pool.owner.id
}

resource "aws_cognito_user_pool_client" "web" {
  name         = "${var.name}-web"
  user_pool_id = aws_cognito_user_pool.owner.id

  # A browser cannot keep a secret; PKCE protects the code instead.
  generate_secret                      = false
  allowed_oauth_flows_user_pool_client = true
  allowed_oauth_flows                  = ["code"]
  allowed_oauth_scopes                 = ["openid", "email"]
  supported_identity_providers         = ["COGNITO"]
  callback_urls                        = ["${var.personal_site_origin}${var.sign_in_callback_path}"]
  logout_urls                          = ["${var.personal_site_origin}${var.sign_out_path}"]

  # Only the hosted sign-in and refresh; no password sent to the API directly.
  explicit_auth_flows           = ["ALLOW_REFRESH_TOKEN_AUTH"]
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

resource "aws_cognito_user" "owner" {
  user_pool_id             = aws_cognito_user_pool.owner.id
  username                 = var.owner_email
  desired_delivery_mediums = ["EMAIL"]

  attributes = {
    email          = var.owner_email
    email_verified = true
  }

  # The owner's tenant has the id of this user's subject; replacing the user would orphan the data.
  lifecycle {
    prevent_destroy = true
    ignore_changes  = [attributes]
  }
}

locals {
  cognito_issuer = "https://cognito-idp.${var.region}.amazonaws.com/${aws_cognito_user_pool.owner.id}"

  # The configuration for sign-in of every API that the owner signs in to, written where the
  # deployment reads each service's parameters (deploy/README.md). None is secret.
  funnel_identity_parameters = {
    Authentication__Authority = local.cognito_issuer
    Authentication__ClientId  = aws_cognito_user_pool_client.web.id
    Tenancy__OwnerSubject     = aws_cognito_user.owner.sub
    Cors__AllowedOrigin       = var.personal_site_origin
  }
}

resource "aws_ssm_parameter" "funnel_identity" {
  for_each = local.funnel_identity_parameters

  name  = "/job-funnel/funnel-api/${each.key}"
  type  = "String"
  value = each.value
}

# Catalog's API checks the same tokens, of the same owner, as Funnel's.
resource "aws_ssm_parameter" "catalog_identity" {
  for_each = local.funnel_identity_parameters

  name  = "/job-funnel/catalog-api/${each.key}"
  type  = "String"
  value = each.value
}
