# The same kind: Workflow YAML the fulow CLI applies and exports.
resource "fulow_workflow" "nightly_etl" {
  manifest = file("${path.module}/workflows/nightly-etl.yaml")

  # Steps find jobs by display name: create the jobs first.
  depends_on = [fulow_job.extract, fulow_job.load]
}

# An inline manifest.
resource "fulow_workflow" "cleanup" {
  manifest = yamlencode({
    apiVersion = "fulow/v1"
    kind       = "Workflow"
    metadata   = { name = "weekly-cleanup" }
    spec = {
      schedule = { cron = "0 0 3 * * 0" }
      steps = [
        { key = "purge", job = "purge-old-files" },
        { key = "report", job = "send-cleanup-report" },
      ]
      edges    = [{ from = "purge", to = "report" }]
      triggers = [{ name = "manual" }]
    }
  })
}

output "cleanup_hook_token" {
  value     = fulow_workflow.cleanup.trigger_tokens["manual"]
  sensitive = true
}
