output "load_balancer_dns_name" {
  description = "Point your host name at this (CNAME, or an alias record in Route 53)."
  value       = aws_lb.main.dns_name
}

output "certificate_validation_records" {
  description = "Add these CNAME records so ACM can issue the certificate (before phase 2)."
  value       = [for o in aws_acm_certificate.public.domain_validation_options : { name = o.resource_record_name, type = o.resource_record_type, value = o.resource_record_value }]
}

output "ecr_repositories" {
  value = local.repo
}

output "secret_ids" {
  description = "Secrets Manager entries the install script fills (names only; no value is ever an output)."
  value       = merge({ for k, s in aws_secretsmanager_secret.app : k => s.arn }, { for s in aws_secretsmanager_secret.pg_admin : "pg-admin-password" => s.arn })
}

output "cluster_name" {
  value = aws_ecs_cluster.main.name
}

output "tools_task_definition" {
  value = var.enable_apps ? aws_ecs_task_definition.app["tools"].arn : ""
}

output "private_subnet_ids" {
  value = aws_subnet.private[*].id
}

output "app_security_group_id" {
  value = aws_security_group.app.id
}

output "tools_command_prefix" {
  description = "The tools task command up to the verb: run-task overrides the command with this list followed by the verb and its arguments."
  value       = var.enable_apps ? ["${local.wrapper} dotnet /app/tools/Wrenchwell.Tools.dll \"$@\"", "tools"] : []
}
