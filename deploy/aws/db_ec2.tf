# FALLBACK (postgres_mode = "ec2"): PostgreSQL 18.6 in a container on a private Amazon Linux 2023 instance, for a region or account where
# RDS does not offer 18.6 or later (E1d). No public IP, no SSH key: maintenance through Systems Manager Session Manager. The instance
# reads its PostgreSQL password from Secrets Manager with its own role at boot (never in user data) and pulls postgres:18.6 from the
# kit's own ECR repository (pushed by the install script). You run its patches, PostgreSQL minor upgrades and backups (docs/install/aws.md).
data "aws_ssm_parameter" "al2023" {
  count = var.postgres_mode == "ec2" ? 1 : 0
  name  = "/aws/service/ami-amazon-linux-latest/al2023-ami-kernel-default-arm64"
}

resource "aws_iam_role" "db_ec2" {
  count              = var.postgres_mode == "ec2" ? 1 : 0
  name               = "${var.name_prefix}-db-ec2"
  assume_role_policy = jsonencode({ Version = "2012-10-17", Statement = [{ Effect = "Allow", Principal = { Service = "ec2.amazonaws.com" }, Action = "sts:AssumeRole" }] })
}

resource "aws_iam_role_policy_attachment" "db_ec2_ssm" {
  count      = var.postgres_mode == "ec2" ? 1 : 0
  role       = aws_iam_role.db_ec2[0].name
  policy_arn = "arn:aws:iam::aws:policy/AmazonSSMManagedInstanceCore"
}

resource "aws_iam_role_policy" "db_ec2" {
  count = var.postgres_mode == "ec2" ? 1 : 0
  name  = "pg-secret-and-image"
  role  = aws_iam_role.db_ec2[0].id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Effect = "Allow", Action = ["secretsmanager:GetSecretValue"], Resource = [aws_secretsmanager_secret.pg_admin[0].arn] },
      { Effect = "Allow", Action = ["ecr:GetAuthorizationToken"], Resource = "*" },
      { Effect = "Allow", Action = ["ecr:BatchGetImage", "ecr:GetDownloadUrlForLayer"], Resource = [aws_ecr_repository.repo["postgres"].arn] },
    ]
  })
}

resource "aws_iam_instance_profile" "db_ec2" {
  count = var.postgres_mode == "ec2" ? 1 : 0
  name  = "${var.name_prefix}-db-ec2"
  role  = aws_iam_role.db_ec2[0].name
}

# phase 2 only: its password and image are put by the install script after phase 1
resource "aws_instance" "db" {
  count                  = var.postgres_mode == "ec2" && var.enable_apps ? 1 : 0
  ami                    = data.aws_ssm_parameter.al2023[0].value
  instance_type          = var.ec2_instance_type
  subnet_id              = aws_subnet.private[0].id
  vpc_security_group_ids = [aws_security_group.db.id]
  iam_instance_profile   = aws_iam_instance_profile.db_ec2[0].name
  metadata_options {
    http_tokens = "required"
  }
  root_block_device {
    encrypted   = true
    volume_size = 20
  }
  user_data = templatefile("${path.module}/db_ec2_user_data.sh", {
    region     = var.region
    secret_arn = aws_secretsmanager_secret.pg_admin[0].arn
    registry   = split("/", aws_ecr_repository.repo["postgres"].repository_url)[0]
    image      = "${aws_ecr_repository.repo["postgres"].repository_url}:18.6"
    # code review (CR2-1): the boot script waits for this volume (attached after the instance runs)
    volume_id        = aws_ebs_volume.db[0].id
    volume_id_nodash = replace(aws_ebs_volume.db[0].id, "-", "")
  })
  # Gate 4 (CSE-E-1): a newer AMI or boot script never replaces the instance on a rerun, and it cannot be terminated by API
  disable_api_termination = true
  lifecycle {
    ignore_changes  = [ami, user_data]
    prevent_destroy = true
  }
  tags = { Name = "${var.name_prefix}-pg-ec2" }
}

# The database volume is its own resource: it survives the instance and Terraform refuses to destroy it (Gate 4, CSE-E-1)
resource "aws_ebs_volume" "db" {
  count             = var.postgres_mode == "ec2" && var.enable_apps ? 1 : 0
  availability_zone = aws_subnet.private[0].availability_zone
  size              = var.db_allocated_storage_gb
  type              = "gp3"
  encrypted         = true
  tags              = { Name = "${var.name_prefix}-pg-data" }
  lifecycle {
    prevent_destroy = true
  }
}

resource "aws_volume_attachment" "db" {
  count       = var.postgres_mode == "ec2" && var.enable_apps ? 1 : 0
  device_name = "/dev/sdf"
  volume_id   = aws_ebs_volume.db[0].id
  instance_id = aws_instance.db[0].id
}
