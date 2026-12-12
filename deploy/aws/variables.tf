variable "name_prefix" {
  description = "Short lower-case prefix of every resource name (3 to 12 letters, digits or hyphens, starting with a letter)."
  type        = string
  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{2,11}$", var.name_prefix))
    error_message = "name_prefix must be 3 to 12 lower-case letters, digits or hyphens, starting with a letter."
  }
}

variable "region" {
  description = "AWS region, for example us-east-1."
  type        = string
}

variable "public_hostname" {
  description = "Host name users type (for example cmms.example.com); you add its DNS records during the install."
  type        = string
}

variable "image_tag" {
  description = "Release tag of the Wrenchwell images (WW_VERSION); never latest."
  type        = string
  validation {
    condition     = !can(regex("^(?i)latest$", var.image_tag)) && can(regex("^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$", var.image_tag))
    error_message = "image_tag must be the release tag (never latest)."
  }
}

variable "enable_apps" {
  description = "false: infrastructure only (phase 1); true: also the ECS services, the HTTPS listener and the tools task (phase 2)."
  type        = bool
  default     = false
}

variable "postgres_mode" {
  description = "rds = Amazon RDS for PostgreSQL (default); ec2 = PostgreSQL 18.6 in a container on a private EC2 instance, the fallback when RDS does not offer 18.6 or later to you (E1d)."
  type        = string
  default     = "rds"
  validation {
    condition     = contains(["rds", "ec2"], var.postgres_mode)
    error_message = "postgres_mode must be rds or ec2."
  }
}

variable "postgres_engine_version" {
  description = "RDS engine version (18.6 or a later 18.x)."
  type        = string
  default     = "18.6"
  validation {
    condition     = startswith(var.postgres_engine_version, "18.")
    error_message = "postgres_engine_version must be a PostgreSQL 18 version (18.6 or later)."
  }
}

variable "db_instance_class" {
  type    = string
  default = "db.m7g.large"
}

variable "db_allocated_storage_gb" {
  type    = number
  default = 64
}

variable "db_backup_retention_days" {
  type    = number
  default = 14
  validation {
    condition     = var.db_backup_retention_days >= 7 && var.db_backup_retention_days <= 35
    error_message = "db_backup_retention_days must be 7 to 35."
  }
}

variable "db_multi_az" {
  type    = bool
  default = false
}

variable "db_name" {
  type    = string
  default = "wrenchwell"
}

variable "db_admin_username" {
  description = "RDS administrator login (member of rds_superuser, not a superuser; the tools task runs bootstrap-managed)."
  type        = string
  default     = "wwadmin"
}

variable "ec2_instance_type" {
  description = "EC2 fallback only: instance type of the PostgreSQL host."
  type        = string
  default     = "m7g.large"
}

variable "api_min_count" {
  type    = number
  default = 1
}

variable "api_max_count" {
  type    = number
  default = 3
  validation {
    condition     = var.api_max_count >= 1 && var.api_max_count <= 10
    error_message = "api_max_count must be 1 to 10."
  }
}

variable "auth_requests_total" {
  description = "Intended total per-address limit on the credential routes; each API copy gets total / api_max_count, rounded up (F1954)."
  type        = number
  default     = 20
}

variable "anonymous_requests_total" {
  type    = number
  default = 1200
}

variable "default_organization" {
  type    = string
  default = ""
}

variable "vpc_cidr" {
  type    = string
  default = "10.30.0.0/16"
}

variable "log_retention_days" {
  type    = number
  default = 30
}

variable "tags" {
  type    = map(string)
  default = {}
}
