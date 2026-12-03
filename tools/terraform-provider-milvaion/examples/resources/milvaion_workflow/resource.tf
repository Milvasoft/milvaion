# The same kind: Workflow YAML the milvaion CLI applies and exports.
resource "milvaion_workflow" "nightly_etl" {
  manifest = file("${path.module}/workflows/nightly-etl.yaml")

  # Steps find jobs by display name: create the jobs first.
  depends_on = [milvaion_job.extract, milvaion_job.load]
}

# An inline manifest.
resource "milvaion_workflow" "cleanup" {
  manifest = yamlencode({
    apiVersion = "milvaion/v1"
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
  value     = milvaion_workflow.cleanup.trigger_tokens["manual"]
  sensitive = true
}
