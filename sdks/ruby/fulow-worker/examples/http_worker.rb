# frozen_string_literal: true

# Sample Fulow worker on the http transport (PostgreSQL-only mode): it talks to the API's worker
# gateway with an API key and needs no RabbitMQ, Kafka or Redis.
#
#   FULOW_BASE_URL=https://fulow.example.com \
#   FULOW_API_KEY=<api key with WorkerGateway.Connect> \
#   FULOW_WORKER_ID=rb-http-worker \
#   bundle exec ruby examples/http_worker.rb

require "fulow-worker"

worker = Fulow::Worker.new(Fulow::WorkerOptions.from_env(
  worker_id: ENV.fetch("FULOW_WORKER_ID", "rb-http-worker"),
  transport: "http"
))

worker.job("SdkHttpJob") do |ctx|
  ctx.log("SdkHttpJob ran on the Ruby SDK over HTTP (occurrence #{ctx.occurrence_id}).")

  { ok: true, language: "ruby" }
end

worker.run # blocks; SIGINT/SIGTERM shut down gracefully
