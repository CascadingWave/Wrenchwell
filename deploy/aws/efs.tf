# EFS for the Data Protection key ring, shared by every API copy, the Worker and the tools task (F1953): encrypted at rest and in
# transit, IAM-authorized through one access point owned by the containers' non-root user.
resource "aws_efs_file_system" "keys" {
  encrypted        = true
  performance_mode = "generalPurpose"
  tags             = { Name = "${var.name_prefix}-keys" }
}

resource "aws_efs_mount_target" "keys" {
  count           = 2
  file_system_id  = aws_efs_file_system.keys.id
  subnet_id       = aws_subnet.private[count.index].id
  security_groups = [aws_security_group.efs.id]
}

resource "aws_efs_access_point" "keys" {
  file_system_id = aws_efs_file_system.keys.id
  posix_user {
    uid = 1654
    gid = 1654
  }
  root_directory {
    path = "/keys"
    creation_info {
      owner_uid   = 1654
      owner_gid   = 1654
      permissions = "0700"
    }
  }
}

# Gate 4 (CSE-E-4): the file system itself refuses NFS without TLS and allows mounting only to the task role through the access point
resource "aws_efs_file_system_policy" "keys" {
  file_system_id = aws_efs_file_system.keys.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid       = "DenyWithoutTls"
        Effect    = "Deny"
        Principal = { AWS = "*" }
        Action    = "*"
        Resource  = aws_efs_file_system.keys.arn
        Condition = { Bool = { "aws:SecureTransport" = "false" } }
      },
      {
        Sid       = "TaskRoleThroughAccessPoint"
        Effect    = "Allow"
        Principal = { AWS = aws_iam_role.task.arn }
        Action    = ["elasticfilesystem:ClientMount", "elasticfilesystem:ClientWrite"]
        Resource  = aws_efs_file_system.keys.arn
        Condition = { StringEquals = { "elasticfilesystem:AccessPointArn" = aws_efs_access_point.keys.arn } }
      },
    ]
  })
}

resource "aws_efs_backup_policy" "keys" {
  file_system_id = aws_efs_file_system.keys.id
  backup_policy {
    status = "ENABLED"
  }
}
