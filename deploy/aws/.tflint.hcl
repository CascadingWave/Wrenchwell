# tflint configuration of the Wrenchwell AWS kit (Run 18 R4): the bundled terraform ruleset (recommended preset); the AWS ruleset
# plugin is not used (installing it needs a GitHub download at init time; the recommended terraform rules run offline).
config {
  call_module_type = "local"
}

plugin "terraform" {
  enabled = true
  preset  = "recommended"
}
