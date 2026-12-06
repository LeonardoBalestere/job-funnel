# Where SQL Server's backups go, off the node, so the owner's data survives the loss of the instance
# and its data volume. The backup job in the cluster writes into the bucket with the node's role,
# which may only put objects: it cannot read, list or delete a backup. Restores read with the
# owner's own credentials (deploy/backups.md).

# Bucket names are global; the account id keeps this one unique.
# No server access logging: it would need a second bucket that is itself unlogged, and this one is
# private, TLS only, versioned and written only by the node. CloudTrail records changes to its settings.
resource "aws_s3_bucket" "backups" { # NOSONAR(terraform:S6258): no access logs, see above
  bucket = "${var.name}-backups-${data.aws_caller_identity.current.account_id}"

  lifecycle {
    prevent_destroy = true
  }
}

resource "aws_s3_bucket_ownership_controls" "backups" {
  bucket = aws_s3_bucket.backups.id

  rule {
    object_ownership = "BucketOwnerEnforced"
  }
}

resource "aws_s3_bucket_public_access_block" "backups" {
  bucket                  = aws_s3_bucket.backups.id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

# A backup written over an existing key keeps the previous one as a version, for a week.
resource "aws_s3_bucket_versioning" "backups" {
  bucket = aws_s3_bucket.backups.id

  versioning_configuration {
    status = "Enabled"
  }
}

# SSE-S3. Access to the backups is controlled by IAM; a customer-managed key would add a monthly
# charge and a key policy to maintain without narrowing who can read them.
#trivy:ignore:AVD-AWS-0132
resource "aws_s3_bucket_server_side_encryption_configuration" "backups" {
  bucket = aws_s3_bucket.backups.id

  rule {
    apply_server_side_encryption_by_default {
      sse_algorithm = "AES256"
    }
  }
}

# Every backup expires after the retention period. A full backup is taken every day, so the most
# recent ones, with the log backups after them, are always kept.
resource "aws_s3_bucket_lifecycle_configuration" "backups" {
  bucket = aws_s3_bucket.backups.id

  # The rule must apply to versions as well, so versioning has to be on first.
  depends_on = [aws_s3_bucket_versioning.backups]

  rule {
    id     = "expire-old-backups"
    status = "Enabled"

    filter {}

    expiration {
      days = var.backup_retention_days
    }

    noncurrent_version_expiration {
      noncurrent_days = 7
    }

    abort_incomplete_multipart_upload {
      days_after_initiation = 1
    }
  }
}

resource "aws_s3_bucket_policy" "backups" {
  bucket = aws_s3_bucket.backups.id

  # The public access block must exist first, or the policy could briefly be evaluated without it.
  depends_on = [aws_s3_bucket_public_access_block.backups]

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid       = "DenyInsecureTransport"
      Effect    = "Deny"
      Principal = "*"
      Action    = "s3:*"
      Resource  = [aws_s3_bucket.backups.arn, "${aws_s3_bucket.backups.arn}/*"]
      Condition = { Bool = { "aws:SecureTransport" = "false" } }
    }]
  })
}

# The deployment copies SQL Server's parameters into its Secret (deploy/README.md), so the backup
# job finds the bucket there. Not a secret.
resource "aws_ssm_parameter" "backup_bucket" {
  name  = "/job-funnel/sql-server/BACKUP_BUCKET"
  type  = "String"
  value = aws_s3_bucket.backups.bucket
}
