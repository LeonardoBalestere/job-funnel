# The demonstration's own parameters, under /job-funnel-demo, which deploy/node/deploy.sh copies into
# the services' Secrets as it does /job-funnel's on the single-node cluster. Only the database's
# password and the site's origin: no owner, no sign-in, no Reminders, so the APIs serve the
# demonstration tenant alone and refuse every token.

# Generated once; a later plan generates another, which is ignored.
data "aws_secretsmanager_random_password" "sql_server" {
  password_length     = 32
  exclude_punctuation = true
}

locals {
  sql_server_password = data.aws_secretsmanager_random_password.sql_server.random_password

  demo_parameters = {
    "sql-server/MSSQL_SA_PASSWORD"         = { secure = true, value = local.sql_server_password }
    "funnel-api/ConnectionStrings__Funnel" = { secure = true, value = "Server=sql-server,1433;Database=Funnel;User Id=sa;Password=${local.sql_server_password};Encrypt=True;TrustServerCertificate=True" }
    "funnel-api/Cors__AllowedOrigin"       = { secure = false, value = var.personal_site_origin }
    "catalog-api/Cors__AllowedOrigin"      = { secure = false, value = var.personal_site_origin }
    "dashboard-api/Cors__AllowedOrigin"    = { secure = false, value = var.personal_site_origin }
  }
}

resource "aws_ssm_parameter" "demo" {
  for_each = local.demo_parameters

  name  = "/job-funnel-demo/${each.key}"
  type  = each.value.secure ? "SecureString" : "String"
  value = each.value.value

  lifecycle {
    ignore_changes = [value]
  }
}
