# frozen_string_literal: true

require "securerandom"
require "socket"
require "stringio"

# An in-process stand-in for the API's worker gateway on a local TCPServer (WEBrick is not bundled
# with Ruby 3.x and is not in the Gemfile). It speaks just enough HTTP/1.1 for Net::HTTP: keep-alive
# connections and Content-Length bodies. Long polls wait at most a second.
class FakeGateway
  Request = Struct.new(:method, :path, :query, :headers, :body, keyword_init: true)

  # renew_lost: message ids a renewal reports as lost (taken over by another instance) when it names them.
  attr_accessor :lease_seconds, :renew_status, :renew_lost

  def initialize
    @server = TCPServer.new("127.0.0.1", 0)
    @mutex = Mutex.new
    @changed = ConditionVariable.new
    @requests = []
    @jobs = []
    @handed_out = []
    @cancel = []
    @settle_answers = []
    @next_id = 0
    @lease_seconds = 60
    @renew_status = 200
    @renew_lost = []
    @threads = []
    @acceptor = Thread.new { accept_loop }
  end

  def url
    "http://127.0.0.1:#{@server.addr[1]}"
  end

  # Queues a job for the next lease and returns its occurrence id.
  def enqueue(job_name, data: nil, retry_count: 0, redelivered: false)
    occurrence_id = SecureRandom.uuid
    body = { "id" => SecureRandom.uuid, "displayName" => job_name, "jobNameInWorker" => job_name, "jobData" => data, "executeAt" => Milvaion.utc_now }

    @mutex.synchronize do
      @next_id += 1
      @jobs << { "id" => @next_id, "leaseId" => SecureRandom.uuid, "occurrenceId" => occurrence_id, "retryCount" => retry_count,
                 "redelivered" => redelivered, "body" => JSON.generate(body) }
      @changed.broadcast
    end

    occurrence_id
  end

  # Hands a job that was handed out already to the next lease again, with a new lease id, as the API does once its
  # lease has expired. Returns the new lease id.
  def redeliver(id)
    @mutex.synchronize do
      job = @handed_out.reverse.find { |j| j["id"] == id }.merge("leaseId" => SecureRandom.uuid, "redelivered" => true)
      @jobs << job
      @changed.broadcast
      job["leaseId"]
    end
  end

  # Jobs handed out by lease answers, in order.
  def handed_out
    @mutex.synchronize { @handed_out.dup }
  end

  # Reports the occurrence as cancelled to the next request for cancellations that names it.
  def cancel(occurrence_id)
    @mutex.synchronize do
      @cancel << occurrence_id.downcase
      @changed.broadcast
    end
  end

  # Answers the next settle requests with these statuses (then 200).
  def answer_settles_with(*statuses)
    @mutex.synchronize { @settle_answers.concat(statuses) }
  end

  def requests
    @mutex.synchronize { @requests.dup }
  end

  def requests_to(path)
    requests.select { |r| r.path == path }
  end

  def settles
    requests_to("settle").map(&:body)
  end

  def statuses(occurrence_id)
    requests_to("status").map(&:body).select { |b| b["occurrenceId"] == occurrence_id }.map { |b| b["status"] }
  end

  def logs
    requests_to("logs").flat_map { |r| r.body["logs"] }
  end

  def close
    @server.close
    @acceptor.join(1)
    @mutex.synchronize { @threads.dup }.each(&:kill)
  rescue IOError
    nil
  end

  private

  def accept_loop
    loop do
      socket = @server.accept
      thread = Thread.new { serve(socket) }
      @mutex.synchronize { @threads << thread }
    end
  rescue IOError, SystemCallError
    nil
  end

  def serve(socket)
    loop do
      line = socket.gets("\r\n")
      break if line.nil?

      method, target = line.split(" ")
      headers = {}

      while (header = socket.gets("\r\n")) && header != "\r\n"
        name, value = header.split(":", 2)
        headers[name.strip.downcase] = value.to_s.strip
      end

      raw = headers.key?("content-length") ? socket.read(headers["content-length"].to_i).to_s : ""
      path, query = target.split("?", 2)
      body = raw.empty? ? nil : JSON.parse(raw.dup.force_encoding(Encoding::UTF_8))
      request = Request.new(method: method, path: path.sub(%r{\A/api/v1/worker-gateway/}, ""), query: query.to_s, headers: headers, body: body)

      @mutex.synchronize { @requests << request }
      status, payload = answer(request)
      text = JSON.generate(payload)
      socket.write("HTTP/1.1 #{status} Answer\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: #{text.bytesize}\r\n\r\n#{text}")
    end
  rescue IOError, SystemCallError
    nil
  ensure
    begin
      socket.close
    rescue IOError
      nil
    end
  end

  def answer(request)
    body = request.body || {}

    case request.path
    when "lease"
      jobs = wait_for(body["waitSeconds"]) { @jobs.shift([body["maxJobs"].to_i, 1].max) unless @jobs.empty? } || []
      @mutex.synchronize { @handed_out.concat(jobs) }
      [200, { "leaseSeconds" => lease_seconds, "jobs" => jobs }]
    when "renew"
      return [409, { "message" => "The lease is not held." }] if renew_status == 409

      ids = Array(body["leases"]).map { |l| l["id"] }
      lost = ids & renew_lost
      [renew_status, { "renewed" => ids.size - lost.size, "lost" => lost }]
    when "settle"
      status = @mutex.synchronize { @settle_answers.shift } || 200
      return [status, { "message" => "The lease is not held. The job has been or will be delivered again." }] if status == 409

      [status, { "accepted" => 1 }]
    when "cancellations"
      asked = Array(body["occurrenceIds"]).map(&:downcase)
      found = wait_for(body["waitSeconds"]) do
        hits = @cancel & asked
        @cancel -= hits
        hits.empty? ? nil : hits
      end
      [200, { "occurrenceIds" => found || [] }]
    else
      [200, { "accepted" => 1 }]
    end
  end

  # Waits up to a second (or wait_seconds) for the block to return something.
  def wait_for(wait_seconds)
    deadline = Process.clock_gettime(Process::CLOCK_MONOTONIC) + [wait_seconds.to_f, 1.0].min

    @mutex.synchronize do
      loop do
        value = yield
        return value if value

        remaining = deadline - Process.clock_gettime(Process::CLOCK_MONOTONIC)
        return nil if remaining <= 0

        @changed.wait(@mutex, remaining)
      end
    end
  end
end

RSpec.describe Milvaion::HttpTransport do
  s = Milvaion::Status
  api_key = "test-key-0123456789"

  let(:gateway) { FakeGateway.new }

  after do
    @worker&.stop
    gateway.close
  end

  def http_worker(api_key, logger: test_logger, http: {}, **options)
    defaults = {
      worker_id: "rb-http",
      instance_id: "rb-http-abcd1234",
      transport: "http",
      http: { base_url: "#{gateway.url}/", api_key: api_key, lease_wait: 1 }.merge(http),
      max_parallel_jobs: 2,
      heartbeat_interval: 1,
      job_heartbeat_interval: 0,
      shutdown_timeout: 2,
      startup_timeout: 5,
      logger: logger
    }

    @worker = Milvaion::Worker.new(**defaults.merge(options))
  end

  it "registers, leases a job, runs it and acks it" do
    worker = http_worker(api_key)
    worker.job("SdkHttpJob") do |ctx|
      ctx.log("hello from ruby")
      { ok: true, language: "ruby" }
    end

    occurrence_id = gateway.enqueue("SdkHttpJob")
    worker.start

    settle = wait_until { gateway.settles.first }
    leased = gateway.requests_to("lease").first.body

    expect(settle.values_at("workerId", "settlement", "id")).to eq(["rb-http", Milvaion::Gateway::SETTLE_ACK, 1])
    expect(settle["leaseId"]).to match(/\A\h{8}-/)
    expect(leased).to include("workerId" => "rb-http", "instanceId" => "rb-http-abcd1234", "maxJobs" => 2, "waitSeconds" => 1, "excludedJobTypes" => [])
    expect(gateway.requests.first.path).to eq("register")
    expect(gateway.requests_to("register").first.body).to include("workerId" => "rb-http", "instanceId" => "rb-http-abcd1234", "jobTypes" => ["SdkHttpJob"])
    expect(gateway.requests_to("heartbeat")).not_to be_empty

    expect(gateway.statuses(occurrence_id)).to eq([s::RUNNING, s::COMPLETED])
    completed = gateway.requests_to("status").map(&:body).find { |b| b["status"] == s::COMPLETED }
    expect(completed.values_at("workerId", "instanceId", "result")).to eq(["rb-http", "rb-http-abcd1234", '{"ok":true,"language":"ruby"}'])

    log = gateway.logs.find { |entry| entry["log"]["message"] == "hello from ruby" }
    expect(log).to include("occurrenceId" => occurrence_id)
    expect(gateway.requests_to("logs").map(&:query).uniq).to eq(["workerId=rb-http"])
  end

  it "sends the API key on every request and never logs it" do
    output = StringIO.new
    logger = Logger.new(output, level: Logger::DEBUG)
    worker = http_worker(api_key, logger: logger)
    worker.job("SdkHttpJob") { |ctx| ctx.log("x") }

    gateway.enqueue("SdkHttpJob")
    worker.start
    wait_until { gateway.settles.first }
    worker.stop

    expect(gateway.requests.size).to be > 3
    expect(gateway.requests.map { |r| r.headers["x-apikey"] }.uniq).to eq([api_key])
    expect(gateway.requests.map { |r| r.headers["content-type"] }.compact.uniq).to eq(["application/json; charset=utf-8"])
    expect(output.string).not_to include(api_key)
    expect(worker.options.inspect).not_to include(api_key)
  end

  it "settles a failing job as a retry with the backoff delay and the retry counts" do
    worker = http_worker(api_key)
    worker.job("FailJob", max_retries: 3, base_retry_delay: 5) { |_ctx| raise "boom" }

    occurrence_id = gateway.enqueue("FailJob", retry_count: 1)
    worker.start

    settle = wait_until { gateway.settles.first }

    expect(settle.values_at("settlement", "retryCount", "maxRetries", "delaySeconds")).to eq([Milvaion::Gateway::SETTLE_RETRY, 2, 3, 10])
    expect(gateway.statuses(occurrence_id)).to eq([s::RUNNING])
    expect(gateway.logs.map { |entry| entry["log"]["message"] }).to include(a_string_including("attempt 2/3"))
  end

  it "dead-letters a job after its last retry" do
    worker = http_worker(api_key)
    worker.job("FailJob", max_retries: 3) { |_ctx| raise "still broken" }

    occurrence_id = gateway.enqueue("FailJob", retry_count: 3)
    worker.start

    settle = wait_until { gateway.settles.first }

    expect(settle.values_at("settlement", "retryCount", "maxRetries", "status")).to eq([Milvaion::Gateway::SETTLE_DEAD_LETTER, 3, 3, s::FAILED])
    expect(settle["exception"]).to start_with("Max retries (3) exceeded. Original exception: Type: RuntimeError")
    expect(gateway.statuses(occurrence_id)).to eq([s::RUNNING, s::FAILED])
    expect(gateway.settles.size).to eq(1)
  end

  it "dead-letters a permanent error without retrying" do
    worker = http_worker(api_key)
    worker.job("BadInputJob") { |_ctx| raise Milvaion::PermanentJobError, "bad input" }

    gateway.enqueue("BadInputJob")
    worker.start

    settle = wait_until { gateway.settles.first }

    expect(settle.values_at("settlement", "retryCount", "maxRetries", "status")).to eq([Milvaion::Gateway::SETTLE_DEAD_LETTER, 0, 0, s::FAILED])
    expect(settle["exception"]).to start_with("[PERMANENT FAILURE] ")
    expect(settle["exception"]).to include("bad input")
  end

  it "keeps running when a settle answers 409" do
    worker = http_worker(api_key)
    worker.job("SdkHttpJob") { |_ctx| "done" }
    gateway.answer_settles_with(409)

    gateway.enqueue("SdkHttpJob")
    worker.start
    wait_until { gateway.settles.size == 1 }

    gateway.enqueue("SdkHttpJob")
    wait_until { gateway.settles.size == 2 }

    expect(worker.state).to eq(:running)
    expect(gateway.settles.map { |b| b["settlement"] }).to eq([Milvaion::Gateway::SETTLE_ACK, Milvaion::Gateway::SETTLE_ACK])
  end

  it "stops a running job that the cancellations endpoint reports" do
    worker = http_worker(api_key)
    worker.job("SlowJob") do |ctx|
      ctx.sleep(30)
      "not cancelled"
    end

    occurrence_id = gateway.enqueue("SlowJob")
    worker.start
    wait_until { gateway.statuses(occurrence_id).include?(s::RUNNING) }

    gateway.cancel(occurrence_id)
    settle = wait_until(10) { gateway.settles.first }

    expect(settle["settlement"]).to eq(Milvaion::Gateway::SETTLE_ACK)
    expect(gateway.statuses(occurrence_id).last).to eq(s::CANCELLED)
    expect(gateway.requests_to("cancellations").map(&:body).flat_map { |b| b["occurrenceIds"] }).to include(occurrence_id)
  end

  it "renews the leases of running jobs and survives losing one" do
    gateway.lease_seconds = 1
    gateway.renew_status = 409
    worker = http_worker(api_key)
    worker.job("SlowJob") do |ctx|
      ctx.sleep(1.5)
      "done"
    end

    gateway.enqueue("SlowJob")
    worker.start

    renew = wait_until { gateway.requests_to("renew").first }
    settle = wait_until(10) { gateway.settles.first }

    expect(renew.body["workerId"]).to eq("rb-http")
    expect(renew.body["leases"]).to eq([{ "id" => 1, "leaseId" => settle["leaseId"] }])
    expect(settle["settlement"]).to eq(Milvaion::Gateway::SETTLE_ACK)
    expect(worker.state).to eq(:running)
  end

  it "does not run a job a second time when it is delivered again while it still runs here" do
    runs = Queue.new
    release = Queue.new
    worker = http_worker(api_key)
    worker.job("SlowJob") do |_ctx|
      runs << :run
      release.pop
      "done"
    end

    occurrence_id = gateway.enqueue("SlowJob")
    worker.start
    wait_until { gateway.statuses(occurrence_id).include?(s::RUNNING) }

    new_lease_id = gateway.redeliver(1)
    wait_until { gateway.handed_out.size == 2 }
    # The lease thread asks again only once it has handled the answer with the duplicate.
    asked = gateway.requests_to("lease").size
    wait_until { gateway.requests_to("lease").size > asked }

    expect(worker.instance_variable_get(:@http).running).to eq(1)

    release << :go
    settle = wait_until { gateway.settles.first }
    Kernel.sleep(0.2)

    expect(runs.size).to eq(1)
    expect(gateway.settles.size).to eq(1)
    expect(settle.values_at("id", "settlement", "leaseId")).to eq([1, Milvaion::Gateway::SETTLE_ACK, new_lease_id])
    expect(gateway.statuses(occurrence_id)).to eq([s::RUNNING, s::COMPLETED])
  end

  it "stops a running job whose lease a renewal reports as lost, without settling it" do
    gateway.lease_seconds = 1
    gateway.renew_lost = [1]
    seen = Queue.new
    worker = http_worker(api_key)
    worker.job("SlowJob") do |ctx|
      begin
        ctx.sleep(30)
      ensure
        seen << ctx.abort_reason
      end
      "not stopped"
    end

    occurrence_id = gateway.enqueue("SlowJob")
    worker.start

    expect(seen.pop).to eq(Milvaion::AbortReason::LEASE_LOST)
    wait_until { worker.running_jobs.zero? && worker.instance_variable_get(:@http).running.zero? }
    Kernel.sleep(0.2)

    expect(gateway.requests_to("renew").first.body["leases"].map { |l| l["id"] }).to eq([1])
    expect(gateway.settles).to be_empty
    expect(gateway.statuses(occurrence_id)).to eq([s::RUNNING])
    expect(worker.state).to eq(:running)
  end

  it "requeues jobs that are still running when the worker stops" do
    worker = http_worker(api_key, shutdown_timeout: 0.2)
    worker.job("SlowJob") do |ctx|
      ctx.sleep(30)
      "done"
    end

    occurrence_id = gateway.enqueue("SlowJob")
    worker.start
    wait_until { gateway.statuses(occurrence_id).include?(s::RUNNING) }
    worker.stop

    expect(gateway.settles.map { |b| b["settlement"] }).to eq([Milvaion::Gateway::SETTLE_REQUEUE])
    expect(gateway.requests_to("heartbeat").last.body["isStopping"]).to be(true)
    expect(worker.state).to eq(:stopped)
  end

  it "connects to no broker and no Redis" do
    expect(Milvaion::CancellationListener).not_to receive(:new)
    expect(Milvaion::KafkaTransport).not_to receive(:new)
    expect(Milvaion::KafkaTransport).not_to receive(:load_rdkafka!)

    worker = http_worker(api_key)
    expect(worker).not_to receive(:connect)
    worker.job("SdkHttpJob") { |_ctx| nil }

    expect(worker.options.redis_url).not_to be_nil
    worker.start

    expect(worker.state).to eq(:running)
    expect(gateway.requests.first.path).to eq("register")
  end

  it "fails to start at once when the gateway refuses the key" do
    server = TCPServer.new("127.0.0.1", 0)
    port = server.addr[1]
    thread = Thread.new do
      socket = server.accept
      length = 0

      while (line = socket.gets("\r\n")) && line != "\r\n"
        length = line.split(":", 2)[1].to_i if line.downcase.start_with?("content-length:")
      end

      socket.read(length)
      text = JSON.generate({ "message" => "Unauthorized" })
      socket.write("HTTP/1.1 401 Unauthorized\r\nContent-Length: #{text.bytesize}\r\nConnection: close\r\n\r\n#{text}")
      socket.close
    rescue IOError, SystemCallError
      nil
    end

    worker = http_worker(api_key, http: { base_url: "http://127.0.0.1:#{port}" })
    worker.job("SdkHttpJob") { |_ctx| nil }

    expect { worker.start }.to raise_error(Milvaion::ConnectionError, /refused to register.*401/)
    expect(worker.state).to eq(:stopped)
  ensure
    server&.close
    thread&.join(1)
  end

  describe "losing a lease" do
    let(:registry) { Milvaion::CancellationRegistry.new }
    let(:transport) do
      options = Milvaion::WorkerOptions.new(worker_id: "rb-http", transport: "http", logger: test_logger,
                                            http: { base_url: gateway.url, api_key: api_key })
      described_class.new(options, -> {}, {}, registry)
    end
    let(:signal) { Milvaion::AbortSignal.new }
    let(:lease) do
      Milvaion::HttpTransport::Lease.new(id: 7, lease_id: "old-lease", occurrence_id: OCCURRENCE_ID, retry_count: 0, redelivered: false,
                                         body: "", settled: false, lost: false)
    end

    before do
      transport.instance_variable_get(:@held)[lease.id] = lease
      registry.register(OCCURRENCE_ID, signal)
    end

    after { transport.close }

    it "cancels the run of a job whose lease the renewal reports as lost" do
      allow(transport.client).to receive(:renew).and_return(Milvaion::Gateway::RenewResult.new(0, [7]))

      transport.send(:renew, [lease])

      expect(transport.client).to have_received(:renew).with([{ "id" => 7, "leaseId" => "old-lease" }])
      expect(signal.reason).to eq(Milvaion::AbortReason::LEASE_LOST)
      expect(lease.settled).to be(true)
    end

    it "keeps running a job whose lease a redelivery replaced while the renewal was on its way" do
      allow(transport.client).to receive(:renew) do |_leases|
        # The job is delivered again meanwhile: the running attempt takes over the new lease.
        transport.send(:begin_job, { "id" => 7, "leaseId" => "new-lease", "occurrenceId" => OCCURRENCE_ID, "body" => "" })
        Milvaion::Gateway::RenewResult.new(0, [7])
      end

      transport.send(:renew, [lease])

      expect(signal.aborted?).to be(false)
      expect([lease.settled, lease.lease_id]).to eq([false, "new-lease"])
    end

    it "treats a renewal answer without lost as nothing lost" do
      stub = Milvaion::Gateway::Client.new(Milvaion::Gateway::Settings.new(base_url: gateway.url, api_key: api_key), "rb-http", test_logger)
      allow(stub).to receive(:post_json).and_return({ "renewed" => 1 })

      expect(stub.renew([{ "id" => 7, "leaseId" => "old-lease" }]).to_a).to eq([1, []])
    end
  end

  it "splits log batches into requests of at most 1000 entries" do
    options = Milvaion::WorkerOptions.new(worker_id: "rb-http", transport: "http", logger: test_logger,
                                          http: { base_url: gateway.url, api_key: api_key })
    transport = described_class.new(options, -> {}, {}, Milvaion::CancellationRegistry.new)
    logs = Array.new(1500) { |i| { "occurrenceId" => OCCURRENCE_ID, "workerId" => "rb-http-1", "log" => { "message" => i.to_s } } }

    transport.publish("", Milvaion::Protocol::QUEUE_WORKER_LOGS, JSON.generate({ "logs" => logs, "count" => 1500 }))
    transport.close

    sent = gateway.requests_to("logs").map(&:body)
    expect(sent.map { |b| [b["logs"].size, b["count"]] }).to eq([[1000, 1000], [500, 500]])
  end

  describe Milvaion::Gateway::Settings do
    it "applies defaults and limits" do
      settings = described_class.new(base_url: "https://milvaion.example.com/base/", api_key: " key ")

      expect([settings.base_url, settings.api_key, settings.request_timeout, settings.lease_wait]).to eq(["https://milvaion.example.com/base", "key", 30.0, 20])
      expect(described_class.new(base_url: "http://h", api_key: "k", lease_wait: 90).lease_wait).to eq(30)
      expect(described_class.new(base_url: "http://h", api_key: "k", request_timeout: 0).request_timeout).to eq(1.0)
    end

    it "rejects invalid values" do
      expect { described_class.new(base_url: "ftp://h", api_key: "k") }.to raise_error(ArgumentError, /base_url/)
      expect { described_class.new(base_url: "", api_key: "k") }.to raise_error(ArgumentError, /base_url/)
      expect { described_class.new(base_url: "http://h") }.to raise_error(ArgumentError, /api_key/)
      expect { described_class.new(base_url: "http://h", api_key: "a\nb") }.to raise_error(ArgumentError, /line breaks/)
      expect { described_class.new(base_url: "http://h", api_key: "k", lease_wait: "soon") }.to raise_error(ArgumentError, /lease_wait/)
      expect { described_class.new(base_url: "http://h", api_key: "k", token: "t") }.to raise_error(ArgumentError, /token/)
      expect { Milvaion::WorkerOptions.new(worker_id: "w", transport: "http") }.to raise_error(ArgumentError, /base_url/)
    end

    it "keeps the API key out of inspect" do
      settings = described_class.new(base_url: "http://h", api_key: "very-secret")

      expect(settings.inspect).not_to include("very-secret")
      expect(settings.to_s).not_to include("very-secret")
    end
  end

  describe "environment" do
    it "reads MILVAION_BASE_URL and MILVAION_API_KEY, the MILVAION_HTTP_* names winning" do
      env = {
        "MILVAION_WORKER_ID" => "env-worker",
        "MILVAION_TRANSPORT" => "http",
        "MILVAION_BASE_URL" => "http://api:8080",
        "MILVAION_API_KEY" => "plain-key",
        "MILVAION_HTTP_LEASE_WAIT_SECONDS" => "5",
        "MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS" => "12"
      }

      options = Milvaion::WorkerOptions.from_env(env)

      expect(options.http?).to be(true)
      expect([options.http.base_url, options.http.api_key, options.http.lease_wait, options.http.request_timeout]).to eq(["http://api:8080", "plain-key", 5, 12.0])

      named = Milvaion::WorkerOptions.from_env(env.merge("MILVAION_HTTP_BASE_URL" => "https://gw", "MILVAION_HTTP_API_KEY" => "http-key"))
      expect([named.http.base_url, named.http.api_key]).to eq(["https://gw", "http-key"])

      overridden = Milvaion::WorkerOptions.from_env(env, http: { lease_wait: 2 })
      expect([overridden.http.base_url, overridden.http.lease_wait]).to eq(["http://api:8080", 2])

      expect(Milvaion::WorkerOptions.from_env(env.merge("MILVAION_TRANSPORT" => "rabbitmq")).http).to be_nil
      expect { Milvaion::WorkerOptions.from_env(env.merge("MILVAION_HTTP_LEASE_WAIT_SECONDS" => "x")) }.to raise_error(ArgumentError, /MILVAION_HTTP_LEASE_WAIT_SECONDS/)
    end
  end

  describe Milvaion::Gateway do
    it "treats server errors, timeouts and network errors as transient" do
      expect(described_class.transient?(Milvaion::Gateway::GatewayError.new(503, "x"))).to be(true)
      expect(described_class.transient?(Milvaion::Gateway::GatewayError.new(429, "x"))).to be(true)
      expect(described_class.transient?(Milvaion::Gateway::GatewayError.new(401, "x"))).to be(false)
      expect(described_class.transient?(Milvaion::Gateway::GatewayError.new(409, "x"))).to be(false)
      expect(described_class.transient?(Errno::ECONNREFUSED.new)).to be(true)
      expect(described_class.transient?(Net::ReadTimeout.new)).to be(true)
      expect(described_class.transient?(ArgumentError.new)).to be(false)
    end

    it "reads properties case-insensitively" do
      expect(described_class.property({ "LeaseSeconds" => 30 }, "leaseSeconds")).to eq(30)
      expect(described_class.property({ "leaseSeconds" => 5 }, "leaseSeconds")).to eq(5)
      expect(described_class.property({}, "jobs")).to be_nil
      expect(described_class.property(nil, "jobs")).to be_nil
    end
  end
end
