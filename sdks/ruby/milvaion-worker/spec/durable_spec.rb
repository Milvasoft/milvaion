# frozen_string_literal: true

# The job of the .NET tests: a charge step, an hour's sleep, a wait for approval and a ship step.
class DurableOrderJob
  attr_reader :charge_runs, :ship_runs, :charged, :approval

  def initialize
    @charge_runs = 0
    @ship_runs = 0
  end

  def call(ctx)
    @charged = ctx.step("charge") do
      @charge_runs += 1
      42
    end

    ctx.durable_sleep(3600)

    @approval = ctx.wait_for_event("order.approved", timeout: 86_400, correlation: "order-1")

    ctx.step("ship") do
      @ship_runs += 1
      nil
    end
  end
end

# Runs deliveries through a processor and merges the reported checkpoints the way the API does.
class DurableHarness
  attr_reader :harness, :history, :suspended, :settled

  def initialize(handler, **job_options)
    @harness = Harness.new({ "TestJob" => handler }, **job_options)
    @history = {}
    @suspended = nil
    @settled = []
  end

  def pub
    harness.pub
  end

  def body(durable = nil)
    job = { "id" => JOB_ID, "displayName" => "Order", "jobNameInWorker" => "TestJob", "jobData" => "{}", "tags" => {} }
    job["durable"] = durable if durable
    JSON.generate(job)
  end

  # Runs one delivery; returns the status updates it published.
  def run(body)
    @settled = []
    before = pub.to("job_status_updates_queue").size
    delivery = Milvaion::Delivery.new(
      body: body,
      headers: { "OccurrenceId" => OCCURRENCE_ID.b },
      correlation_id: nil,
      redelivered: false,
      ack: -> { @settled << "ack" },
      nack: ->(requeue) { @settled << (requeue ? "requeue" : "nack") }
    )

    harness.processor.handle(delivery, harness.consumer)

    statuses = pub.to("job_status_updates_queue")[before..].map { |m| m[:body] }
    @suspended = nil

    statuses.each do |status|
      (status.dig("durable", "checkpoints") || []).each do |checkpoint|
        kept = @history[checkpoint["seq"]]
        @history[checkpoint["seq"]] = checkpoint if kept.nil? || (!kept["done"] && checkpoint["done"])
      end

      @suspended = status if status["status"] == Milvaion::Status::SUSPENDED
    end

    statuses
  end

  # The body the API sends to resume the last suspended run. event: the payload of the event that arrived; false: the
  # wait timed out; nil: no event (a sleep).
  def resume_body(resume, event = nil)
    raise "the last run did not suspend" unless @suspended

    wait_seq = @suspended["durable"]["waitSeq"]

    if wait_seq && !event.nil?
      @history[wait_seq] = @history[wait_seq].merge("done" => true)
      @history[wait_seq] = event == false ? @history[wait_seq].merge("timedOut" => true) : @history[wait_seq].merge("result" => event)
    end

    # The API resumes a sleep when its time is reached; here no time passed, so the timer is moved back.
    @history.each do |seq, checkpoint|
      @history[seq] = checkpoint.merge("until" => Milvaion.iso(Time.now - 1)) if checkpoint["kind"] == 1 && !checkpoint["done"]
    end

    job = @suspended["durable"]["job"].merge("durable" => { "version" => 1, "resume" => resume, "checkpoints" => @history.values })
    JSON.generate(job)
  end
end

RSpec.describe "Durable execution" do
  s = Milvaion::Status

  it "runs the step once and suspends at a long sleep on the first run" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)

    statuses = h.run(h.body)

    expect(job.charge_runs).to eq(1)
    expect(h.settled).to eq(["ack"])
    expect(h.pub.dead_lettered).to be_empty
    expect(h.pub.to(h.harness.consumer.queue)).to be_empty
    expect(h.harness.sleeps).to be_empty
    expect(statuses.map { |st| st["status"] }).to eq([s::RUNNING, s::RUNNING, s::SUSPENDED])

    durable = statuses.last["durable"]
    expect(Time.iso8601(durable["suspendUntil"])).to be_within(60).of(Time.now + 3600)
    expect(durable).not_to have_key("waitSeq")
    expect(durable["version"]).to eq(1)
    expect(durable["checkpoints"].size).to eq(2)
    expect(durable["checkpoints"][0]).to include("seq" => 0, "kind" => 0, "name" => "charge", "result" => "42", "done" => true)
    expect(durable["checkpoints"][1]).to include("seq" => 1, "kind" => 1, "name" => "sleep", "done" => false)
    expect(durable["checkpoints"][1]).to have_key("until")
  end

  it "reports a finished step at once with a Running status" do
    h = DurableHarness.new(DurableOrderJob.new)

    statuses = h.run(h.body)

    expect(statuses[1]["status"]).to eq(s::RUNNING)
    expect(statuses[1]["durable"]["version"]).to eq(1)
    expect(statuses[1]["durable"]["checkpoints"]).to match([a_hash_including("name" => "charge", "result" => "42", "done" => true)])
  end

  it "publishes a finished step from the runtime right away" do
    published = []
    runtime = Milvaion::DurableRuntime.new(nil, publish: ->(checkpoint) { published << checkpoint })

    expect(runtime.step("a") { "x" }).to eq("x")
    expect(published).to match([a_hash_including("name" => "a", "result" => '"x"', "done" => true, "timedOut" => false)])
  end

  it "replays finished steps on resume and suspends at the event wait" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)
    h.run(h.body)

    statuses = h.run(h.resume_body(1))

    expect(job.charge_runs).to eq(1)
    expect(job.charged).to eq(42)
    expect(h.settled).to eq(["ack"])
    expect(statuses.last["status"]).to eq(s::SUSPENDED)
    expect(statuses.last["durable"]["waitSeq"]).to eq(2)

    events = statuses.last["durable"]["checkpoints"].select { |c| c["kind"] == 2 }
    expect(events).to match([a_hash_including("name" => "order.approved", "correlation" => "order-1", "done" => false)])
    expect(h.history[1]["done"]).to be(true)
  end

  it "resumes with the payload of the event and finishes the job" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)
    h.run(h.body)
    h.run(h.resume_body(1))

    statuses = h.run(h.resume_body(2, '{"approvedBy":"ayse"}'))

    expect(statuses.last["status"]).to eq(s::COMPLETED)
    expect(job.approval.received?).to be(true)
    expect(job.approval.data["approvedBy"]).to eq("ayse")
    expect(job.charge_runs).to eq(1)
    expect(job.ship_runs).to eq(1)
  end

  it "resumes without the event after the wait timed out" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)
    h.run(h.body)
    h.run(h.resume_body(1))

    statuses = h.run(h.resume_body(2, false))

    expect(statuses.last["status"]).to eq(s::COMPLETED)
    expect(job.approval.received?).to be(false)
    expect(job.approval.payload).to be_nil
    expect(job.approval.data).to be_nil
  end

  it "times out a wait in the worker when its deadline passed and the API has not closed it" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)

    statuses = h.run(h.body({ "version" => 1, "resume" => 2, "checkpoints" => [
                               { "seq" => 0, "kind" => 0, "name" => "charge", "result" => "42", "done" => true },
                               { "seq" => 1, "kind" => 1, "name" => "sleep", "until" => Milvaion.iso(Time.now - 7200), "done" => true },
                               { "seq" => 2, "kind" => 2, "name" => "order.approved", "correlation" => "order-1", "until" => Milvaion.iso(Time.now - 1), "done" => false }
                             ] }))

    expect(statuses.last["status"]).to eq(s::COMPLETED)
    expect(job.approval.received?).to be(false)
    expect(job.charge_runs).to eq(0)
    expect(h.history[2]).to include("done" => true, "timedOut" => true)
  end

  it "does not run a step again after a crash once its checkpoint reached the API" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)

    statuses = h.run(h.body({ "version" => 1, "resume" => 1, "checkpoints" => [{ "seq" => 0, "kind" => 0, "name" => "charge", "result" => "7", "done" => true }] }))

    expect(job.charge_runs).to eq(0)
    expect(job.charged).to eq(7)
    expect(statuses.last["status"]).to eq(s::SUSPENDED)
  end

  it "fails permanently with a clear error when the code changed" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)

    statuses = h.run(h.body({ "Version" => 1, "Resume" => 1, "Checkpoints" => [{ "Seq" => 0, "Kind" => 0, "Name" => "reserve", "Result" => "1", "Done" => true }] }))

    final = statuses.last
    expect(final["status"]).to eq(s::FAILED)
    expect(final["exception"]).to start_with("[PERMANENT FAILURE] ")
    expect(final["exception"]).to include("does not match at position 0", "step 'charge'", "step 'reserve'")
    expect(job.charge_runs).to eq(0)
    expect(h.pub.dead_lettered.first[:headers]["MaxRetries"]).to eq(0)
  end

  it "fails permanently on a newer protocol version" do
    job = DurableOrderJob.new
    h = DurableHarness.new(job)

    statuses = h.run(h.body({ "version" => Milvaion::DurableRuntime::VERSION + 1, "resume" => 1, "checkpoints" => [] }))

    expect(statuses.last["status"]).to eq(s::FAILED)
    expect(statuses.last["exception"]).to start_with("[PERMANENT FAILURE] ")
    expect(statuses.last["exception"]).to include("Upgrade the worker SDK")
    expect(job.charge_runs).to eq(0)
    expect(h.pub.dead_lettered.size).to eq(1)
  end

  it "still suspends when the code swallows the suspension" do
    after = nil
    h = DurableHarness.new(lambda { |ctx|
      begin
        ctx.durable_sleep(300)
      rescue Exception # rubocop:disable Lint/RescueException,Lint/SuppressedException -- wrong, but it happens
      end

      begin
        ctx.step("after") { 1 }
      rescue Milvaion::JobSuspended => e
        after = e
      end

      "done"
    })

    statuses = h.run(h.body)

    expect(statuses.last["status"]).to eq(s::SUSPENDED)
    expect(statuses.last["durable"]["suspendUntil"]).not_to be_nil
    expect(after).to be_a(Milvaion::JobSuspended)
    expect(h.settled).to eq(["ack"])
  end

  it "is not caught by a bare rescue" do
    expect(Milvaion::JobSuspended.ancestors).not_to include(StandardError)
    expect(Milvaion::JobSuspended.ancestors).not_to include(Milvaion::PermanentJobError)
  end

  it "waits in the worker for a short sleep" do
    h = DurableHarness.new(->(ctx) { ctx.durable_sleep(0.02) })

    statuses = h.run(h.body)

    expect(statuses.map { |st| st["status"] }).to eq([s::RUNNING, s::RUNNING, s::COMPLETED])
    expect(statuses[1]["durable"]["checkpoints"]).to match([a_hash_including("name" => "sleep", "kind" => 1, "done" => true)])
  end

  it "refuses a durable call inside a step" do
    h = DurableHarness.new(->(ctx) { ctx.step("a") { ctx.step("b") { 2 } } }, max_retries: 0)

    statuses = h.run(h.body)

    expect(statuses.last["status"]).to eq(s::FAILED)
    expect(statuses.last["exception"]).to include("must not run in parallel or inside a step")
  end

  it "accepts durable calls again after a refused nested call" do
    runtime = Milvaion::DurableRuntime.new(nil)
    inner = nil

    runtime.step("a") do
      runtime.step("b") { 2 }
    rescue Milvaion::Error => e
      inner = e
      1
    end

    expect(inner.message).to include("must not run")
    expect(runtime.step("c") { 3 }).to eq(3)
  end

  it "sends the job body back without the old durable state" do
    job = Milvaion::DurableRuntime.job_body('{"id":"0193b7a4-0000-7000-8000-000000000001","jobNameInWorker":"OrderJob","Durable":{"resume":1,"checkpoints":[]},"jobData":"{}","tags":{}}')

    expect(JSON.generate(job)).to eq('{"id":"0193b7a4-0000-7000-8000-000000000001","jobNameInWorker":"OrderJob","jobData":"{}","tags":{}}')
  end

  it "puts the received job body without durable into the Suspended status" do
    h = DurableHarness.new(DurableOrderJob.new)
    h.run(h.body)

    statuses = h.run(h.resume_body(1))

    sent = statuses.last["durable"]["job"]
    expect(sent.keys.map(&:downcase)).not_to include("durable")
    expect(sent).to include("id" => JOB_ID, "jobNameInWorker" => "TestJob", "jobData" => "{}", "tags" => {})
  end

  it "puts resume on every status update" do
    h = DurableHarness.new(DurableOrderJob.new)

    first = h.run(h.body)
    second = h.run(h.resume_body(1))
    third = h.run(h.resume_body(2, "{}"))

    expect(first.map { |st| st["resume"] }.uniq).to eq([0])
    expect(second.map { |st| st["resume"] }.uniq).to eq([1])
    expect(third.map { |st| st["resume"] }.uniq).to eq([2])
  end

  it "fails permanently when a step result is over the limit" do
    h = DurableHarness.new(->(ctx) { ctx.step("big") { "a" * Milvaion::DurableRuntime::MAX_RESULT_LENGTH } })

    statuses = h.run(h.body)

    expect(statuses.last["status"]).to eq(s::FAILED)
    expect(statuses.last["exception"]).to start_with("[PERMANENT FAILURE] ")
    expect(statuses.last["exception"]).to include("at most 262144")
  end

  it "allows at most 1000 durable calls" do
    h = DurableHarness.new(lambda { |ctx|
      (0..Milvaion::DurableRuntime::MAX_CHECKPOINTS).each { |i| ctx.step("s#{i}") { i } }
    })

    statuses = h.run(h.body)

    expect(statuses.last["status"]).to eq(s::FAILED)
    expect(statuses.last["exception"]).to start_with("[PERMANENT FAILURE] ")
    expect(statuses.last["exception"]).to include("at most 1000 durable calls")
  end

  it "does not support durable calls outside a worker" do
    ctx = Milvaion::JobContext.new(occurrence_id: OCCURRENCE_ID, job: { "id" => JOB_ID }, retry_count: 0, instance_id: "i",
                                   abort: Milvaion::AbortSignal.new, sink: ->(_log) {})

    expect { ctx.durable_sleep(1) }.to raise_error(Milvaion::Error, /only possible in a job the worker runs/)
  end
end
