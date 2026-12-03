# frozen_string_literal: true

# Sample Milvaion worker on the http transport (PostgreSQL-only mode): it talks to the API's worker
# gateway with an API key and needs no RabbitMQ, Kafka or Redis.
#
#   MILVAION_BASE_URL=https://milvaion.example.com \
#   MILVAION_API_KEY=<api key with WorkerGateway.Connect> \
#   MILVAION_WORKER_ID=rb-http-worker \
#   bundle exec ruby examples/http_worker.rb

require "milvaion-worker"

worker = Milvaion::Worker.new(Milvaion::WorkerOptions.from_env(
  worker_id: ENV.fetch("MILVAION_WORKER_ID", "rb-http-worker"),
  transport: "http"
))

worker.job("SdkHttpJob") do |ctx|
  ctx.log("SdkHttpJob ran on the Ruby SDK over HTTP (occurrence #{ctx.occurrence_id}).")

  { ok: true, language: "ruby" }
end

worker.run # blocks; SIGINT/SIGTERM shut down gracefully
