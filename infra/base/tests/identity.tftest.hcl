mock_provider "aws" {
  source          = "./tests/mocks"
  override_during = plan
}

variables {
  region               = "us-east-1"
  availability_zone    = "us-east-1a"
  hosted_zone_name     = "example.com"
  api_hostname         = "api.example.com"
  personal_site_origin = "https://example.com"
  owner_email          = "owner@example.com"
}

run "only_the_owner_exists_and_nobody_signs_up" {
  command = plan

  assert {
    condition     = aws_cognito_user_pool.owner.admin_create_user_config[0].allow_admin_create_user_only
    error_message = "Self sign-up must be off."
  }

  assert {
    condition     = aws_cognito_user.owner.username == "owner@example.com"
    error_message = "The owner must be the pool's user."
  }
}

run "the_web_app_uses_the_code_flow_as_a_public_client" {
  command = plan

  assert {
    condition     = aws_cognito_user_pool_client.web.allowed_oauth_flows == toset(["code"])
    error_message = "Only the authorization code flow is allowed."
  }

  assert {
    condition     = aws_cognito_user_pool_client.web.generate_secret == false
    error_message = "A browser client has no secret; it uses PKCE."
  }

  assert {
    condition     = aws_cognito_user_pool_client.web.explicit_auth_flows == toset(["ALLOW_REFRESH_TOKEN_AUTH"])
    error_message = "Only the hosted sign-in and refresh are allowed."
  }
}

run "sign_in_and_sign_out_return_to_the_personal_site" {
  command = plan

  assert {
    condition     = aws_cognito_user_pool_client.web.callback_urls == toset(["https://example.com/funnel/signed-in"])
    error_message = "The callback must be the personal site's route."
  }

  assert {
    condition     = aws_cognito_user_pool_client.web.logout_urls == toset(["https://example.com/funnel"])
    error_message = "Sign-out must return to the personal site."
  }
}

run "funnel_trusts_the_pool_and_the_personal_site" {
  command = plan

  assert {
    condition     = aws_ssm_parameter.funnel_identity["Authentication__Authority"].value == "https://cognito-idp.us-east-1.amazonaws.com/us-east-1_EXAMPLE"
    error_message = "Funnel must validate the pool's issuer."
  }

  assert {
    condition     = aws_ssm_parameter.funnel_identity["Authentication__ClientId"].value == "1example23456789client"
    error_message = "Funnel must accept only the web app's tokens."
  }

  assert {
    condition     = aws_ssm_parameter.funnel_identity["Tenancy__OwnerSubject"].value == "0f1e2d3c-4b5a-4968-8776-a5b4c3d2e1f0"
    error_message = "Funnel must know the owner's subject."
  }

  assert {
    condition     = aws_ssm_parameter.funnel_identity["Cors__AllowedOrigin"].value == "https://example.com"
    error_message = "Funnel must allow only the personal site's origin."
  }

  assert {
    condition     = alltrue([for p in aws_ssm_parameter.funnel_identity : startswith(p.name, "/job-funnel/funnel-api/")])
    error_message = "The parameters must be where the deployment reads Funnel's."
  }
}

run "catalog_trusts_the_same_pool_and_owner_as_funnel" {
  command = plan

  assert {
    condition     = { for k, p in aws_ssm_parameter.catalog_identity : k => p.value } == { for k, p in aws_ssm_parameter.funnel_identity : k => p.value }
    error_message = "Catalog must check the same tokens, of the same owner, as Funnel."
  }

  assert {
    condition     = alltrue([for p in aws_ssm_parameter.catalog_identity : startswith(p.name, "/job-funnel/catalog-api/")])
    error_message = "The parameters must be where the deployment reads Catalog's API's."
  }
}

run "dashboard_trusts_the_same_pool_and_owner_as_funnel" {
  command = plan

  assert {
    condition     = { for k, p in aws_ssm_parameter.dashboard_identity : k => p.value } == { for k, p in aws_ssm_parameter.funnel_identity : k => p.value }
    error_message = "Dashboard must check the same tokens, of the same owner, as Funnel."
  }

  assert {
    condition     = alltrue([for p in aws_ssm_parameter.dashboard_identity : startswith(p.name, "/job-funnel/dashboard-api/")])
    error_message = "The parameters must be where the deployment reads Dashboard's API's."
  }
}

run "the_personal_site_is_an_https_origin" {
  command = plan

  variables {
    personal_site_origin = "https://example.com/"
  }

  expect_failures = [var.personal_site_origin]
}

run "the_search_agent_gets_only_the_ingestion_scope" {
  command = plan

  assert {
    condition     = aws_cognito_user_pool_client.search_agent.allowed_oauth_scopes == toset(["openid", "job-funnel/ingest"])
    error_message = "The search agent's client may ask only for the ingestion scope."
  }

  assert {
    condition     = aws_cognito_user_pool_client.search_agent.allowed_oauth_flows == toset(["code"]) && !aws_cognito_user_pool_client.search_agent.generate_secret
    error_message = "The connector signs in with the authorization code flow, as a public client."
  }

  assert {
    condition     = aws_cognito_user_pool_client.search_agent.callback_urls == toset(["https://claude.ai/api/mcp/auth_callback"])
    error_message = "The connector returns to Claude's callback."
  }

  assert {
    condition     = aws_ssm_parameter.catalog_ingestion["Ingestion__Scope"].value == "job-funnel/ingest" && aws_ssm_parameter.catalog_ingestion["Ingestion__Scope"].name == "/job-funnel/catalog-api/Ingestion__Scope"
    error_message = "Catalog must require the ingestion scope."
  }
}
