# Private registries for the release images (pushed by the install script from the release tarball). Tags are immutable and every
# push is scanned. postgres is used only by the EC2 fallback (the script pushes postgres:18.6 there; nothing pulls from Docker Hub).
resource "aws_ecr_repository" "repo" {
  for_each             = toset(["api", "worker", "web", "postgres"])
  name                 = "${var.name_prefix}/${each.key}"
  image_tag_mutability = "IMMUTABLE"
  image_scanning_configuration {
    scan_on_push = true
  }
  encryption_configuration {
    encryption_type = "AES256"
  }
}
