# ECS on Fargate: the API (behind the load balancer, 1 to api_max_count copies), the Worker (exactly one), the web proxy (Caddy edge
# mode) and the tools task definition (run on demand by the install script: bootstrap-managed, migrate, bootstrap-verify, ...).
# Fargate gives secrets only as environment values, but the product reads passwords only from FILES (D35): each container starts through
# a small wrapper that writes every WWFILE__<name> variable to /run/ww/<name> (mode 0400, a task-local volume), unsets it and then
# starts the product (F1969). No password is ever an "environment" value of a task definition.
locals {
  rds          = var.postgres_mode == "rds"
  db_host      = local.rds ? aws_db_instance.main[0].address : try(aws_instance.db[0].private_ip, "")
  repo         = { for k, r in aws_ecr_repository.repo : k => r.repository_url }
  auth_copy    = ceil(var.auth_requests_total / var.api_max_count)
  anon_copy    = ceil(var.anonymous_requests_total / var.api_max_count)
  wrapper      = "umask 0277; for v in $(env | sed -n 's/^WWFILE__\\([A-Za-z0-9_]*\\)=.*/\\1/p'); do eval \"printf '%s' \\\"\\$WWFILE__$v\\\"\" > /run/ww/$v; unset WWFILE__$v; done; exec"
  admin_user   = local.rds ? var.db_admin_username : "postgres"
  admin_secret = local.rds ? "${aws_db_instance.main[0].master_user_secret[0].secret_arn}:password::" : aws_secretsmanager_secret.pg_admin[0].arn
  common_env = [
    { name = "WW_Db__Host", value = local.db_host },
    { name = "WW_Db__Port", value = "5432" },
    { name = "WW_Db__Name", value = var.db_name },
    { name = "WW_Db__AppPasswordFile", value = "/run/ww/ww_app_pw" },
    { name = "WW_Db__OperatorPasswordFile", value = "/run/ww/ww_operator_pw" },
    # RDS: TLS verified against the region's RDS certificate bundle (F1961); the EC2 fallback stays inside the VPC
    { name = "WW_Db__SslMode", value = local.rds ? "VerifyFull" : "Prefer" },
    { name = "WW_Db__RootCertificateFile", value = local.rds ? "/run/ww/rds_ca_pem" : "" },
    { name = "WW_DataProtection__KeyPath", value = "/data/keys" },
    { name = "WW_Storage__Provider", value = "S3" },
    { name = "WW_Storage__S3__Bucket", value = aws_s3_bucket.store["files"].id },
    { name = "WW_Storage__S3__BackupBucket", value = aws_s3_bucket.store["backups"].id },
    { name = "WW_Storage__S3__Region", value = var.region },
    { name = "WW_Identity__DefaultOrganization", value = var.default_organization },
    { name = "WW_Notifications__PublicBaseUrl", value = "https://${var.public_hostname}" },
    { name = "Logging__Console__FormatterName", value = "json" },
  ]
  app_secrets = [
    { name = "WWFILE__ww_app_pw", valueFrom = aws_secretsmanager_secret.app["ww-app-password"].arn },
    { name = "WWFILE__ww_operator_pw", valueFrom = aws_secretsmanager_secret.app["ww-operator-password"].arn },
    { name = "WWFILE__rds_ca_pem", valueFrom = aws_secretsmanager_secret.app["rds-ca-bundle"].arn },
  ]
  volumes_mounts = [
    { sourceVolume = "keys", containerPath = "/data/keys", readOnly = false },
    { sourceVolume = "ww", containerPath = "/run/ww", readOnly = false },
    { sourceVolume = "tmp", containerPath = "/tmp", readOnly = false },
  ]
}

resource "aws_ecs_cluster" "main" {
  name = "${var.name_prefix}-cluster"
  setting {
    name  = "containerInsights"
    value = "enabled"
  }
}

resource "aws_ecs_task_definition" "app" {
  for_each                 = var.enable_apps ? toset(["api", "worker", "tools"]) : toset([])
  family                   = "${var.name_prefix}-${each.key}"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = each.key == "worker" ? 512 : 1024
  memory                   = each.key == "worker" ? 1024 : 2048
  execution_role_arn       = aws_iam_role.execution.arn
  task_role_arn            = aws_iam_role.task.arn
  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }
  volume {
    name = "keys"
    efs_volume_configuration {
      file_system_id     = aws_efs_file_system.keys.id
      transit_encryption = "ENABLED"
      authorization_config {
        access_point_id = aws_efs_access_point.keys.id
        iam             = "ENABLED"
      }
    }
  }
  volume {
    name = "ww"
  }
  volume {
    name = "tmp"
  }
  container_definitions = jsonencode([{
    name                   = each.key
    image                  = "${local.repo[each.key == "tools" ? "api" : each.key]}:${var.image_tag}"
    essential              = true
    readonlyRootFilesystem = true
    entryPoint             = ["sh", "-c"]
    command                = [each.key == "api" ? "${local.wrapper} dotnet /app/api/Wrenchwell.Api.dll" : each.key == "worker" ? "${local.wrapper} dotnet /app/worker/Wrenchwell.Worker.dll" : "${local.wrapper} dotnet /app/tools/Wrenchwell.Tools.dll \"$@\"", "tools"]
    portMappings           = each.key == "api" ? [{ containerPort = 5400, protocol = "tcp" }] : []
    environment = concat(local.common_env, each.key == "api" ? [
      { name = "WW_Web__SecureCookies", value = "true" },
      # the client address: X-Forwarded-For trusted only from the VPC (the load balancer), one hop (F1997)
      { name = "WW_Web__TrustedProxies", value = var.vpc_cidr },
      { name = "WW_Web__ForwardLimit", value = "1" },
      # request limits are per API copy (docs/install/scaling.md 3.3): the intended totals / var.api_max_count, rounded up
      { name = "WW_Web__AuthRequestsPerWindow", value = tostring(local.auth_copy) },
      { name = "WW_Web__AnonymousRequestsPerWindow", value = tostring(local.anon_copy) },
      { name = "WW_Operator__Enabled", value = "false" },
      ] : each.key == "tools" ? [
      { name = "WW_Db__OwnerPasswordFile", value = "/run/ww/ww_owner_pw" },
      { name = "WW_Db__AdminUser", value = local.admin_user },
      { name = "WW_Db__AdminPasswordFile", value = "/run/ww/pg_admin_pw" },
    ] : [{ name = "WW_Jobs__IntervalSeconds", value = "30" }])
    secrets = concat(local.app_secrets, each.key == "tools" ? [
      { name = "WWFILE__ww_owner_pw", valueFrom = aws_secretsmanager_secret.app["ww-owner-password"].arn },
      { name = "WWFILE__pg_admin_pw", valueFrom = local.admin_secret },
    ] : [])
    mountPoints = local.volumes_mounts
    logConfiguration = {
      logDriver = "awslogs"
      options   = { "awslogs-group" = aws_cloudwatch_log_group.app[each.key].name, "awslogs-region" = var.region, "awslogs-stream-prefix" = each.key }
    }
  }])
}

resource "aws_ecs_task_definition" "web" {
  count                    = var.enable_apps ? 1 : 0
  family                   = "${var.name_prefix}-web"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = 512
  memory                   = 1024
  execution_role_arn       = aws_iam_role.execution.arn
  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }
  container_definitions = jsonencode([{
    name         = "web"
    image        = "${local.repo["web"]}:${var.image_tag}"
    essential    = true
    portMappings = [{ containerPort = 8080, protocol = "tcp" }]
    environment = [
      { name = "WW_TLS_MODE", value = "edge" },
      { name = "WW_PUBLIC_HOSTNAME", value = var.public_hostname },
      { name = "WW_PUBLIC_URL", value = "https://${var.public_hostname}" },
      # the load balancer sends /api/* to the API itself; the web proxy serves the web build
      { name = "WW_EDGE_FDID", value = "" },
    ]
    logConfiguration = {
      logDriver = "awslogs"
      options   = { "awslogs-group" = aws_cloudwatch_log_group.app["web"].name, "awslogs-region" = var.region, "awslogs-stream-prefix" = "web" }
    }
  }])
}

resource "aws_ecs_service" "api" {
  count                  = var.enable_apps ? 1 : 0
  name                   = "${var.name_prefix}-api"
  cluster                = aws_ecs_cluster.main.id
  task_definition        = aws_ecs_task_definition.app["api"].arn
  desired_count          = var.api_min_count
  launch_type            = "FARGATE"
  enable_execute_command = false
  network_configuration {
    subnets         = aws_subnet.private[*].id
    security_groups = [aws_security_group.app.id]
  }
  load_balancer {
    target_group_arn = aws_lb_target_group.api.arn
    container_name   = "api"
    container_port   = 5400
  }
  lifecycle {
    ignore_changes = [desired_count]
  }
  depends_on = [aws_lb_listener_rule.api]
}

resource "aws_ecs_service" "worker" {
  count           = var.enable_apps ? 1 : 0
  name            = "${var.name_prefix}-worker"
  cluster         = aws_ecs_cluster.main.id
  task_definition = aws_ecs_task_definition.app["worker"].arn
  # exactly one Worker (docs/install/scaling.md 1)
  desired_count = 1
  launch_type   = "FARGATE"
  network_configuration {
    subnets         = aws_subnet.private[*].id
    security_groups = [aws_security_group.app.id]
  }
}

resource "aws_ecs_service" "web" {
  count           = var.enable_apps ? 1 : 0
  name            = "${var.name_prefix}-web"
  cluster         = aws_ecs_cluster.main.id
  task_definition = aws_ecs_task_definition.web[0].arn
  desired_count   = 2
  launch_type     = "FARGATE"
  network_configuration {
    subnets         = aws_subnet.private[*].id
    security_groups = [aws_security_group.app.id]
  }
  load_balancer {
    target_group_arn = aws_lb_target_group.web.arn
    container_name   = "web"
    container_port   = 8080
  }
  depends_on = [aws_lb_listener.https]
}

resource "aws_appautoscaling_target" "api" {
  count              = var.enable_apps ? 1 : 0
  service_namespace  = "ecs"
  resource_id        = "service/${aws_ecs_cluster.main.name}/${aws_ecs_service.api[0].name}"
  scalable_dimension = "ecs:service:DesiredCount"
  min_capacity       = var.api_min_count
  max_capacity       = var.api_max_count
}

resource "aws_appautoscaling_policy" "api_cpu" {
  count              = var.enable_apps ? 1 : 0
  name               = "${var.name_prefix}-api-cpu"
  policy_type        = "TargetTrackingScaling"
  service_namespace  = aws_appautoscaling_target.api[0].service_namespace
  resource_id        = aws_appautoscaling_target.api[0].resource_id
  scalable_dimension = aws_appautoscaling_target.api[0].scalable_dimension
  target_tracking_scaling_policy_configuration {
    target_value = 60
    predefined_metric_specification {
      predefined_metric_type = "ECSServiceAverageCPUUtilization"
    }
  }
}
