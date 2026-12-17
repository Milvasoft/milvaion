# Look a job up by its display name (it must be unique) or by id.
data "fulow_job" "cleanup" {
  name = "cleanup-temp-files"
}

output "cleanup_schedule" {
  value = data.fulow_job.cleanup.cron_expression
}
