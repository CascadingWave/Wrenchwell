# Wrenchwell on AWS (Run 18 R4, roadmap E1). ECS Fargate (API, Worker, web, tools task), RDS for PostgreSQL 18 (or the EC2 fallback),
# Secrets Manager, S3 (files and backups), EFS (the shared Data Protection key ring), ECR, an Application Load Balancer with an ACM
# certificate. Proven by terraform fmt, validate (-backend=false), tflint and dry runs only (docs/install/kit-verification.md).
# State: local by default (deploy/aws/terraform.tfstate, git-ignored); it holds resource ids and ARNs but no password (passwords are
# put into Secrets Manager by the install script and the RDS administrator password is managed by RDS). docs/install/aws.md explains
# moving the state to an S3 backend.
terraform {
  required_version = ">= 1.6.0"
  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
  }
}

provider "aws" {
  region = var.region
  default_tags {
    tags = merge(var.tags, { product = "wrenchwell", name_prefix = var.name_prefix })
  }
}
