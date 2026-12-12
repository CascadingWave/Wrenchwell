# Secrets Manager entries WITHOUT values: the install script generates the passwords and puts each value with put-secret-value from a
# file readable only by the user (F2000), so no password is ever in a Terraform variable, plan or state. The RDS administrator password
# is a separate secret managed by RDS itself. rds-ca holds the public RDS certificate bundle of the region (for TLS VerifyFull).
resource "aws_secretsmanager_secret" "app" {
  for_each                = toset(["ww-owner-password", "ww-app-password", "ww-operator-password", "rds-ca-bundle"])
  name                    = "${var.name_prefix}/${each.key}"
  recovery_window_in_days = 30
}

resource "aws_secretsmanager_secret" "pg_admin" {
  count                   = var.postgres_mode == "ec2" ? 1 : 0
  name                    = "${var.name_prefix}/pg-admin-password"
  recovery_window_in_days = 30
}
