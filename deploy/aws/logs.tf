resource "aws_cloudwatch_log_group" "app" {
  for_each          = toset(["api", "worker", "web", "tools"])
  name              = "/${var.name_prefix}/${each.key}"
  retention_in_days = var.log_retention_days
}
