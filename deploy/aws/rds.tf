# Amazon RDS for PostgreSQL 18 (postgres_mode = "rds"). RDS release calendar: 18.6 released on RDS 2026-08-25 (documentation read on
# 2026-12-08, not verified by deployment). Private subnets only, encrypted, TLS forced; the administrator password is managed by RDS
# in Secrets Manager (manage_master_user_password) and never enters Terraform state. The administrator is a member of rds_superuser,
# not a superuser: the tools task runs bootstrap-managed (F1958). The product needs no extension.
resource "aws_db_subnet_group" "main" {
  name       = "${var.name_prefix}-db"
  subnet_ids = aws_subnet.private[*].id
}

resource "aws_db_parameter_group" "pg18" {
  name   = "${var.name_prefix}-pg18"
  family = "postgres18"
  parameter {
    name  = "rds.force_ssl"
    value = "1"
  }
}

resource "aws_db_instance" "main" {
  count                           = var.postgres_mode == "rds" ? 1 : 0
  identifier                      = "${var.name_prefix}-pg"
  engine                          = "postgres"
  engine_version                  = var.postgres_engine_version
  instance_class                  = var.db_instance_class
  allocated_storage               = var.db_allocated_storage_gb
  max_allocated_storage           = var.db_allocated_storage_gb * 4
  storage_type                    = "gp3"
  storage_encrypted               = true
  db_subnet_group_name            = aws_db_subnet_group.main.name
  vpc_security_group_ids          = [aws_security_group.db.id]
  parameter_group_name            = aws_db_parameter_group.pg18.name
  publicly_accessible             = false
  multi_az                        = var.db_multi_az
  username                        = var.db_admin_username
  manage_master_user_password     = true
  backup_retention_period         = var.db_backup_retention_days
  deletion_protection             = true
  copy_tags_to_snapshot           = true
  auto_minor_version_upgrade      = true
  enabled_cloudwatch_logs_exports = ["postgresql"]
  skip_final_snapshot             = false
  final_snapshot_identifier       = "${var.name_prefix}-pg-final"
  # Gate 4 (CSE-E-6): RDS applies newer 18.x minors itself (auto_minor_version_upgrade); a later plan never tries to go back
  lifecycle {
    ignore_changes = [engine_version]
  }
}
