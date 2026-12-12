# The ACM certificate for the public host name, DNS-validated: the install script prints the CNAME to add (phase 1); phase 2 waits for
# the validation before the HTTPS listener is created.
resource "aws_acm_certificate" "public" {
  domain_name       = var.public_hostname
  validation_method = "DNS"
  lifecycle {
    create_before_destroy = true
  }
}

resource "aws_acm_certificate_validation" "public" {
  count           = var.enable_apps ? 1 : 0
  certificate_arn = aws_acm_certificate.public.arn
}
