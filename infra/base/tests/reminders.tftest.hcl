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

run "nothing_exists_until_the_owner_turns_the_reminders_on" {
  command = plan

  assert {
    condition = alltrue([
      length(aws_lambda_function.reminders) == 0,
      length(aws_scheduler_schedule.reminders) == 0,
      length(aws_sesv2_email_identity.reminders) == 0,
      length(aws_cognito_user_pool_client.reminders) == 0,
      length(aws_ssm_parameter.funnel_reminders) == 0,
    ])
    error_message = "With var.reminders null, no function, schedule, SES identity, client or Funnel setting may exist."
  }

  assert {
    condition     = contains(keys(aws_ecr_repository.service), "reminders")
    error_message = "The function's image needs its repository before the function exists."
  }
}

run "the_function_runs_on_the_owners_schedule_and_emails_through_ses" {
  command = plan

  variables {
    reminders = {
      sender    = "funnel@example.com"
      recipient = "owner@example.com"
      image_tag = "0123abc"
    }
  }

  assert {
    condition = (
      aws_scheduler_schedule.reminders["function"].schedule_expression == "cron(0 8 * * ? *)"
      && aws_scheduler_schedule.reminders["function"].schedule_expression_timezone == "America/Sao_Paulo"
    )
    error_message = "The default schedule must be 08:00 São Paulo time, daily."
  }

  assert {
    condition     = aws_lambda_function.reminders["function"].package_type == "Image" && endswith(aws_lambda_function.reminders["function"].image_uri, ":0123abc")
    error_message = "The function must run the named image."
  }

  assert {
    condition = (
      aws_lambda_function.reminders["function"].environment[0].variables.FUNNEL_API_URL == "https://api.example.com"
      && aws_lambda_function.reminders["function"].environment[0].variables.BOARD_URL == "https://example.com/funnel"
      && aws_lambda_function.reminders["function"].environment[0].variables.SCOPE == "job-funnel/reminders"
      && aws_lambda_function.reminders["function"].environment[0].variables.LANGUAGE == "en"
    )
    error_message = "The function must be told Funnel's address, the board and its scope."
  }

  assert {
    condition     = toset(keys(aws_sesv2_email_identity.reminders)) == toset(["funnel@example.com", "owner@example.com"])
    error_message = "The sender and, in the SES sandbox, the recipient must be verified identities."
  }

  assert {
    condition = (
      aws_lambda_function_event_invoke_config.reminders["function"].maximum_retry_attempts == 2
      && aws_scheduler_schedule.reminders["function"].target[0].retry_policy[0].maximum_retry_attempts == 3
    )
    error_message = "A failed run must be retried."
  }
}

run "its_client_has_only_the_reminders_scope_and_no_user" {
  command = plan

  variables {
    reminders = {
      sender    = "owner@example.com"
      recipient = "owner@example.com"
      image_tag = "0123abc"
      language  = "pt"
    }
  }

  assert {
    condition = (
      aws_cognito_user_pool_client.reminders["function"].allowed_oauth_flows == toset(["client_credentials"])
      && aws_cognito_user_pool_client.reminders["function"].allowed_oauth_scopes == toset(["job-funnel/reminders"])
      && aws_cognito_user_pool_client.reminders["function"].generate_secret
    )
    error_message = "The function's client must use client credentials with the reminders scope only."
  }

  assert {
    condition     = aws_ssm_parameter.reminders_client_secret["function"].type == "SecureString"
    error_message = "The client's secret must be encrypted at rest."
  }

  assert {
    condition     = length(aws_sesv2_email_identity.reminders) == 1
    error_message = "One address that sends to itself is one identity."
  }

  assert {
    condition     = aws_ssm_parameter.funnel_reminders["Reminders__Scope"].value == "job-funnel/reminders"
    error_message = "Funnel must be told the function's scope."
  }
}

run "the_language_is_english_or_portuguese" {
  command = plan

  variables {
    reminders = {
      sender    = "owner@example.com"
      recipient = "owner@example.com"
      image_tag = "0123abc"
      language  = "fr"
    }
  }

  expect_failures = [var.reminders]
}
