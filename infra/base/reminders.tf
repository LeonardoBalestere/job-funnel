# The Reminders function (ADR 0012): EventBridge Scheduler invokes it on the owner's schedule; it
# signs in to the user pool with its own client (client credentials, the reminders scope), has Funnel
# process the deadlines, lists the opportunities and emails the owner through SES the ones due for a
# follow-up. Nothing here exists while var.reminders is null.

locals {
  reminders         = var.reminders == null ? {} : { function = var.reminders }
  reminders_name    = "${var.name}-reminders"
  reminders_scope   = "${aws_cognito_resource_server.job_funnel.identifier}/reminders"
  reminders_secret  = "/job-funnel/reminders/client-secret"
  reminders_senders = var.reminders == null ? toset([]) : toset([var.reminders.sender, var.reminders.recipient])
}

resource "aws_cognito_user_pool_client" "reminders" {
  for_each = local.reminders

  name         = local.reminders_name
  user_pool_id = aws_cognito_user_pool.owner.id

  # A machine client: it keeps a secret, and its tokens have no user.
  generate_secret                      = true
  allowed_oauth_flows_user_pool_client = true
  allowed_oauth_flows                  = ["client_credentials"]
  allowed_oauth_scopes                 = [local.reminders_scope]
  supported_identity_providers         = ["COGNITO"]
  explicit_auth_flows                  = ["ALLOW_REFRESH_TOKEN_AUTH"]
  prevent_user_existence_errors        = "ENABLED"

  access_token_validity = 15
  token_validity_units {
    access_token = "minutes"
  }
}

resource "aws_ssm_parameter" "reminders_client_secret" {
  for_each = local.reminders

  name  = local.reminders_secret
  type  = "SecureString"
  value = aws_cognito_user_pool_client.reminders["function"].client_secret
}

# Funnel accepts this client's tokens on the function's two calls, for the owner's tenant.
resource "aws_ssm_parameter" "funnel_reminders" {
  for_each = var.reminders == null ? {} : {
    Reminders__ClientId = aws_cognito_user_pool_client.reminders["function"].id
    Reminders__Scope    = local.reminders_scope
  }

  name  = "/job-funnel/funnel-api/${each.key}"
  type  = "String"
  value = each.value
}

# SES: the sender, and the recipient while the account is in the SES sandbox. Each address gets a
# verification email; nothing is sent from or to it until its link is followed.
resource "aws_sesv2_email_identity" "reminders" {
  for_each = local.reminders_senders

  email_identity = each.value
}

resource "aws_cloudwatch_log_group" "reminders" {
  for_each = local.reminders

  name              = "/aws/lambda/${local.reminders_name}"
  retention_in_days = 30
}

resource "aws_iam_role" "reminders" {
  for_each = local.reminders

  name = local.reminders_name
  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "lambda.amazonaws.com" }
      Action    = "sts:AssumeRole"
    }]
  })
}

resource "aws_iam_role_policy" "reminders" {
  for_each = local.reminders

  name = "log-read-its-secret-and-email-the-owner"
  role = aws_iam_role.reminders["function"].id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid      = "WriteItsLogs"
        Effect   = "Allow"
        Action   = ["logs:CreateLogStream", "logs:PutLogEvents"]
        Resource = "${aws_cloudwatch_log_group.reminders["function"].arn}:*"
      },
      {
        Sid      = "ReadItsClientSecret"
        Effect   = "Allow"
        Action   = "ssm:GetParameter"
        Resource = aws_ssm_parameter.reminders_client_secret["function"].arn
      },
      {
        Sid      = "EmailTheOwner"
        Effect   = "Allow"
        Action   = "ses:SendEmail"
        Resource = [for identity in aws_sesv2_email_identity.reminders : identity.arn]
      },
    ]
  })
}

# Lambda pulls the function's image from the registry.
resource "aws_ecr_repository_policy" "reminders" {
  repository = aws_ecr_repository.service["reminders"].name

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid       = "LambdaPullsTheImage"
      Effect    = "Allow"
      Principal = { Service = "lambda.amazonaws.com" }
      Action    = ["ecr:BatchGetImage", "ecr:GetDownloadUrlForLayer"]
      Condition = {
        StringLike = { "aws:sourceArn" = "arn:${data.aws_partition.current.partition}:lambda:${var.region}:${data.aws_caller_identity.current.account_id}:function:*" }
      }
    }]
  })
}

resource "aws_lambda_function" "reminders" {
  for_each = local.reminders

  function_name = local.reminders_name
  description   = "Emails the owner the opportunities due for a follow-up (ADR 0012)"
  role          = aws_iam_role.reminders["function"].arn
  package_type  = "Image"
  image_uri     = "${aws_ecr_repository.service["reminders"].repository_url}:${each.value.image_tag}"
  architectures = ["x86_64"]
  memory_size   = 256
  timeout       = 60

  environment {
    variables = {
      FUNNEL_API_URL          = "https://${var.api_hostname}"
      TOKEN_ENDPOINT          = "https://${aws_cognito_user_pool_domain.owner.domain}.auth.${var.region}.amazoncognito.com/oauth2/token"
      CLIENT_ID               = aws_cognito_user_pool_client.reminders["function"].id
      CLIENT_SECRET_PARAMETER = aws_ssm_parameter.reminders_client_secret["function"].name
      SCOPE                   = local.reminders_scope
      SENDER                  = each.value.sender
      RECIPIENT               = each.value.recipient
      BOARD_URL               = "${var.personal_site_origin}/funnel"
      LANGUAGE                = each.value.language
    }
  }

  logging_config {
    log_format = "Text"
    log_group  = aws_cloudwatch_log_group.reminders["function"].name
  }

  # The pipeline deploys each merge's image (deploy/README.md, Reminders).
  lifecycle {
    ignore_changes = [image_uri]
  }

  depends_on = [aws_iam_role_policy.reminders, aws_ecr_repository_policy.reminders]
}

# A failed run (Funnel or the cluster down) is tried twice more, about a minute and three minutes
# later; an older invocation is dropped rather than emailing late.
resource "aws_lambda_function_event_invoke_config" "reminders" {
  for_each = local.reminders

  function_name                = aws_lambda_function.reminders["function"].function_name
  maximum_retry_attempts       = 2
  maximum_event_age_in_seconds = 3600
}

resource "aws_iam_role" "reminders_schedule" {
  for_each = local.reminders

  name = "${local.reminders_name}-schedule"
  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "scheduler.amazonaws.com" }
      Action    = "sts:AssumeRole"
      Condition = { StringEquals = { "aws:SourceAccount" = data.aws_caller_identity.current.account_id } }
    }]
  })
}

resource "aws_iam_role_policy" "reminders_schedule" {
  for_each = local.reminders

  name = "invoke-the-reminders-function"
  role = aws_iam_role.reminders_schedule["function"].id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect   = "Allow"
      Action   = "lambda:InvokeFunction"
      Resource = aws_lambda_function.reminders["function"].arn
    }]
  })
}

resource "aws_scheduler_schedule" "reminders" {
  for_each = local.reminders

  name                         = local.reminders_name
  schedule_expression          = each.value.schedule
  schedule_expression_timezone = each.value.schedule_timezone

  flexible_time_window {
    mode = "OFF"
  }

  target {
    arn      = aws_lambda_function.reminders["function"].arn
    role_arn = aws_iam_role.reminders_schedule["function"].arn
    input    = jsonencode({ source = "schedule" })

    # The scheduler's own retries cover failing to invoke; a failed run is retried by Lambda.
    retry_policy {
      maximum_retry_attempts       = 3
      maximum_event_age_in_seconds = 3600
    }
  }
}
