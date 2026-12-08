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

run "the_backup_bucket_is_private_encrypted_and_versioned" {
  command = plan

  assert {
    condition     = aws_s3_bucket.backups.bucket == "job-funnel-backups-111122223333"
    error_message = "The bucket name must carry the account id, so it is unique."
  }

  assert {
    condition = alltrue([
      aws_s3_bucket_public_access_block.backups.block_public_acls,
      aws_s3_bucket_public_access_block.backups.block_public_policy,
      aws_s3_bucket_public_access_block.backups.ignore_public_acls,
      aws_s3_bucket_public_access_block.backups.restrict_public_buckets,
    ])
    error_message = "Every kind of public access must be blocked."
  }

  assert {
    condition     = one(aws_s3_bucket_ownership_controls.backups.rule).object_ownership == "BucketOwnerEnforced"
    error_message = "ACLs must be disabled."
  }

  assert {
    condition     = one(aws_s3_bucket_versioning.backups.versioning_configuration).status == "Enabled"
    error_message = "The bucket must be versioned, so an overwritten backup can be recovered."
  }

  assert {
    condition     = one(one(aws_s3_bucket_server_side_encryption_configuration.backups.rule).apply_server_side_encryption_by_default).sse_algorithm == "AES256"
    error_message = "Backups must be encrypted at rest."
  }

  assert {
    condition = anytrue([
      for s in jsondecode(aws_s3_bucket_policy.backups.policy).Statement :
      s.Effect == "Deny" && s.Condition.Bool["aws:SecureTransport"] == "false"
    ])
    error_message = "The bucket must refuse requests without TLS."
  }
}

run "backups_expire_after_the_retention_period" {
  command = plan

  variables {
    backup_retention_days = 45
  }

  assert {
    condition     = one(aws_s3_bucket_lifecycle_configuration.backups.rule).status == "Enabled"
    error_message = "The lifecycle rule must be enabled."
  }

  assert {
    condition     = one(one(aws_s3_bucket_lifecycle_configuration.backups.rule).expiration).days == 45
    error_message = "Backups must expire after the retention period."
  }

  assert {
    condition     = one(one(aws_s3_bucket_lifecycle_configuration.backups.rule).noncurrent_version_expiration).noncurrent_days == 7
    error_message = "Overwritten or expired versions must be removed a week later."
  }

  assert {
    condition     = one(one(aws_s3_bucket_lifecycle_configuration.backups.rule).abort_incomplete_multipart_upload).days_after_initiation == 1
    error_message = "Incomplete uploads must be cleaned up."
  }
}

run "the_retention_period_keeps_more_than_a_day" {
  command = plan

  variables {
    backup_retention_days = 1
  }

  expect_failures = [var.backup_retention_days]
}

run "the_node_may_only_write_backups_into_the_bucket" {
  command = plan

  assert {
    condition = [
      for s in jsondecode(aws_iam_role_policy.node.policy).Statement : s
      if anytrue([for a in flatten([s.Action]) : startswith(a, "s3:")])
      ] == [{
        Sid      = "WriteTheBackups"
        Effect   = "Allow"
        Action   = "s3:PutObject"
        Resource = "arn:aws:s3:::job-funnel-backups-111122223333/*"
    }]
    error_message = "The node's only S3 permission must be to put objects into the backup bucket: no read, list or delete."
  }
}

run "the_deployment_learns_the_bucket_from_parameter_store" {
  command = plan

  assert {
    condition     = aws_ssm_parameter.backup_bucket.name == "/job-funnel/sql-server/BACKUP_BUCKET" && aws_ssm_parameter.backup_bucket.type == "String"
    error_message = "The bucket's name must be a plain parameter under SQL Server's path."
  }

  assert {
    condition     = aws_ssm_parameter.backup_bucket.value == "job-funnel-backups-111122223333"
    error_message = "The parameter must hold the bucket's name."
  }
}
