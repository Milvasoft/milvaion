# frozen_string_literal: true

require "json"

module Milvaion
  # Runs a worker on the API's worker gateway, in PostgreSQL-only mode
  # (docs/portaldocs/37-worker-gateway.md). The worker talks to the API alone, with an API key: no
  # broker client and no Redis connection is made. Jobs are leased with long polls, cancellations
  # are asked for with long polls, and status updates, logs, heartbeats and registrations are posted.
  #
  # One lease thread asks for as many jobs as the instance has free slots, leaving out job types at
  # their own limit; leases are renewed every third of their lifetime while the jobs run, and every
  # outcome is settled with the gateway. It is also the publisher the processor reports through.
  class HttpTransport
    MAX_JOBS_PER_REQUEST = 20
    MAX_RENEW_PER_REQUEST = 500
    MAX_CANCELLATION_IDS = 1000
    CANCELLATION_WAIT = 20

    # Interrupts a thread of the transport that waits on the gateway. Not a StandardError, so no
    # rescue meant for request failures catches it.
    class StopRequested < Exception; end # rubocop:disable Lint/InheritException

    # A job leased from the gateway. settled: the gateway has been told the outcome (or was tried),
    # nothing renews the lease any more. lost: the gateway said the lease is not held any more; the
    # job is delivered again.
    Lease = Struct.new(:id, :lease_id, :occurrence_id, :retry_count, :redelivered, :body, :settled, :lost, keyword_init: true)

    # What the processor knows of the "queue" a job came from, when its type is not registered.
    Source = Struct.new(:queue)

    # Wait after a failed lease or cancellation request, in seconds.
    attr_accessor :error_delay
    # An empty answer that came sooner than this is followed by a pause (the API answers at once while it stops).
    attr_accessor :min_poll_time
    # How often the renewal thread looks at the running jobs.
    attr_accessor :renewal_step
    # How long a request for cancellations waits for one.
    attr_accessor :cancellation_wait

    attr_reader :client

    # register publishes this instance's registration (and a first heartbeat); it raises on failure.
    def initialize(options, register, jobs, cancellations)
      @options = options
      @settings = options.http
      @register = register
      @jobs = jobs
      @cancellations = cancellations
      @logger = options.logger
      @client = Gateway::Client.new(@settings, options.worker_id, @logger, instance_id: options.instance_id)

      @error_delay = 5
      @min_poll_time = 1
      @renewal_step = 0.25
      @cancellation_wait = CANCELLATION_WAIT

      @mutex = Mutex.new
      @slot_freed = ConditionVariable.new
      @held = {}
      @per_type = Hash.new(0)
      @running = 0
      @lease_seconds = 60.0
      @lease_stop = AbortSignal.new
      @background_stop = AbortSignal.new
      @heartbeat_mutex = Mutex.new
      @heartbeat_failed = false
      @threads = {}
    end

    # Registers the instance (repeated until startup_timeout while the API cannot be reached) and
    # starts leasing jobs, renewing leases and listening for cancellations.
    def start(processor, pool)
      @processor = processor
      @pool = pool
      deadline = monotonic + @options.startup_timeout.to_f

      begin
        @register.call
      rescue StandardError => e
        raise ConnectionError, "The worker gateway at #{@settings.base_url} refused to register the worker: #{e.message}" unless Gateway.transient?(e)
        raise ConnectionError, "Could not reach the worker gateway within #{@options.startup_timeout}s: #{e.message}" if monotonic + 2 > deadline

        @logger.warn("Could not reach the worker gateway at #{@settings.base_url}: #{e.message}")
        Kernel.sleep(2)
        retry
      end

      @threads[:lease] = start_thread("milvaion-http-lease") { lease_loop }
      @threads[:renew] = start_thread("milvaion-http-renew") { renew_loop }
      @threads[:cancel] = start_thread("milvaion-http-cancellations") { cancellation_loop }

      @logger.info("Leasing jobs from #{@settings.base_url} over HTTP (max parallel jobs #{@options.max_parallel_jobs}).")
      self
    end

    # Maps the processor's RabbitMQ-named destinations to the gateway's endpoints. A dead letter
    # settles the job's lease.
    def publish(exchange, routing_key, body, persistent: true, correlation_id: nil, headers: nil, key: nil) # rubocop:disable Lint/UnusedMethodArgument
      if exchange == Protocol::EXCHANGE_DEAD_LETTER && routing_key == Protocol::DEAD_LETTER_ROUTING_KEY
        dead_letter(body, correlation_id, headers || {})
        return
      end

      raise Error, "No gateway endpoint for exchange #{exchange.inspect} and routing key #{routing_key.inspect}" unless exchange.empty?

      if routing_key == Protocol::QUEUE_WORKER_LOGS
        send_logs(body)
        return
      end

      heartbeat = routing_key == Protocol::QUEUE_WORKER_HEARTBEAT

      begin
        @client.publish(routing_key, body)
      rescue StandardError
        @heartbeat_mutex.synchronize { @heartbeat_failed = true } if heartbeat
        raise
      end

      after_heartbeat if heartbeat
    end

    # The processor publishes through the transport; there is nothing to detach.
    def detach; end

    # Stops leasing. Running jobs carry on and can still settle and report.
    def stop_consuming
      @lease_stop.trigger(AbortReason::SHUTDOWN, "stopping")
      @mutex.synchronize { @slot_freed.broadcast }
      stop_thread(@threads.delete(:lease))
    end

    # Runs once running jobs have finished or have been given back.
    def drained
      @background_stop.trigger(AbortReason::SHUTDOWN, "stopping")
      stop_thread(@threads.delete(:renew))
      stop_thread(@threads.delete(:cancel))
    end

    # Disconnects, after the final heartbeat and logs have been sent.
    def close
      stop_consuming
      drained
      @client.close
    end

    # Number of jobs leased and not finished yet.
    def running
      @mutex.synchronize { @running }
    end

    private

    def monotonic
      Process.clock_gettime(Process::CLOCK_MONOTONIC)
    end

    def start_thread(name, &block)
      Thread.new do
        Thread.current.name = name
        Thread.current.report_on_exception = false

        begin
          block.call
        rescue StopRequested
          nil
        rescue StandardError => e
          @logger.error("Thread #{name} of the http transport ended unexpectedly: #{e.class}: #{e.message}")
        end
      end
    end

    # Stops a loop thread: it sees its stop signal, and one waiting on the gateway is interrupted.
    def stop_thread(thread)
      return if thread.nil? || thread == Thread.current
      return if thread.join(0.05)

      thread.raise(StopRequested) if thread.alive?
      thread.join(5)
    rescue StopRequested, StandardError
      # join re-raises what ended the thread; it has ended either way.
      nil
    end

    # Publishing

    def send_logs(body)
      batch = JSON.parse(body)
      logs = Array(batch["logs"])

      if logs.size <= Gateway::MAX_LOGS_PER_REQUEST
        @client.publish(Protocol::QUEUE_WORKER_LOGS, body)
        return
      end

      logs.each_slice(Gateway::MAX_LOGS_PER_REQUEST) do |part|
        @client.publish(Protocol::QUEUE_WORKER_LOGS, JSON.generate(batch.merge("logs" => part, "count" => part.size)))
      end
    end

    # Registers again once heartbeats get through after failing: the API may have dropped the
    # instance while it could not be reached.
    def after_heartbeat
      failed = @heartbeat_mutex.synchronize do
        was = @heartbeat_failed
        @heartbeat_failed = false
        was
      end

      register_again if failed
    end

    def register_again
      Thread.new do
        Thread.current.name = "milvaion-http-register"
        @register.call
      rescue StandardError => e
        @logger.warn("Could not register again with the worker gateway: #{e.message}")
        @heartbeat_mutex.synchronize { @heartbeat_failed = true }
      end
    end

    # Leasing

    def lease_loop
      Thread.handle_interrupt(StopRequested => :never) do
        until @lease_stop.aborted?
          begin
            lease_once
          rescue StandardError => e
            @logger.error("Unexpected error while leasing jobs: #{e.class}: #{e.message}")
            @lease_stop.wait(error_delay)
          end
        end
      end
    rescue StopRequested
      nil
    end

    def lease_once
      free = @mutex.synchronize do
        available = @options.max_parallel_jobs - @running
        @slot_freed.wait(@mutex, 0.5) if available <= 0
        available
      end

      return if free <= 0

      excluded = @mutex.synchronize do
        @jobs.values.select { |job| @per_type[job.name.downcase] >= job.max_parallel_jobs }.map(&:name)
      end

      started = monotonic

      begin
        response = Thread.handle_interrupt(StopRequested => :immediate) do
          @client.lease([free, MAX_JOBS_PER_REQUEST].min, excluded)
        end
      rescue StandardError => e
        @logger.warn("Could not lease jobs. Trying again in #{Processor.seconds(error_delay)}s: #{e.message}")
        register_again if e.is_a?(Gateway::GatewayError) && e.status == 403
        @lease_stop.wait(error_delay)
        return
      end

      lease_seconds = Gateway.property(response, "leaseSeconds")
      @lease_seconds = lease_seconds.to_f if lease_seconds.is_a?(Numeric) && lease_seconds.positive?

      jobs = Array(Gateway.property(response, "jobs")).select { |job| job.is_a?(Hash) }
      jobs.each { |job| begin_job(job) }

      @lease_stop.wait(min_poll_time) if jobs.empty? && monotonic - started < min_poll_time
    end

    def begin_job(job)
      body = Gateway.property(job, "body")
      lease = Lease.new(
        id: Gateway.property(job, "id").to_i,
        lease_id: Gateway.property(job, "leaseId").to_s,
        occurrence_id: Gateway.property(job, "occurrenceId").to_s,
        retry_count: [0, Gateway.property(job, "retryCount").to_i].max,
        redelivered: Gateway.property(job, "redelivered") == true,
        body: body.is_a?(String) ? body : "",
        settled: false,
        lost: false
      )

      attempt = @mutex.synchronize do
        current = @held[lease.id]

        if current && !current.settled
          # Delivered again while it still runs here (its lease expired while the API could not be reached): the
          # running attempt takes over the new lease, renews it and settles with it. No slot was taken for it.
          current.lease_id = lease.lease_id
          current.lost = false
          next current
        end

        @held[lease.id] = lease
        @running += 1
        nil
      end

      if attempt
        @logger.warn("Job message #{lease.id} (occurrence #{lease.occurrence_id}) was delivered again while it still runs here. " \
                     "Keeping the running attempt, which takes over the new lease.")
        return
      end

      delivery = build_delivery(lease)
      return if @pool.post(delivery) { |item| run(lease, item) }

      # The worker is stopping: give the job back.
      settle(lease, Gateway::SETTLE_REQUEUE)
      finished(lease, nil)
    end

    def run(lease, delivery)
      job = Processor.parse_job(lease.body)
      key = job ? job["jobNameInWorker"].downcase : nil
      registered = key ? @jobs[key] : nil
      counted = nil

      begin
        # Its lease was lost to another instance before it could start.
        return if @mutex.synchronize { lease.settled }

        if registered
          over = @mutex.synchronize do
            next true if @per_type[key] >= registered.max_parallel_jobs

            @per_type[key] += 1
            counted = key
            false
          end

          if over
            # More jobs of one type arrived in one answer than may run. The next request leaves the type out.
            settle(lease, Gateway::SETTLE_REQUEUE)
            return
          end
        end

        @processor.handle(delivery, registered || Source.new("worker-gateway"))
      ensure
        finished(lease, counted)
      end
    end

    def finished(lease, counted)
      @mutex.synchronize do
        @per_type[counted] -= 1 if counted
        @held.delete(lease.id) if @held[lease.id].equal?(lease)
        @running -= 1
        @slot_freed.broadcast
      end
    end

    def build_delivery(lease)
      Delivery.new(
        body: lease.body,
        headers: { "OccurrenceId" => lease.occurrence_id, "x-retry-count" => lease.retry_count },
        correlation_id: lease.occurrence_id,
        redelivered: lease.redelivered,
        ack: -> { settle(lease, Gateway::SETTLE_ACK) },
        nack: lambda { |requeue|
          if requeue
            settle(lease, Gateway::SETTLE_REQUEUE)
          else
            settle(lease, Gateway::SETTLE_DEAD_LETTER, "retryCount" => lease.retry_count, "exception" => "The worker rejected the message.")
          end
        },
        reject: lambda { |reason|
          settle(lease, Gateway::SETTLE_DEAD_LETTER, "retryCount" => lease.retry_count, "exception" => "The worker rejected the message: #{reason}")
        },
        # The API waits out the delay, so the job holds no slot here meanwhile.
        schedule_retry: lambda { |request|
          delay = [0, (request.not_before - Time.now).round].max
          settle(lease, Gateway::SETTLE_RETRY, "retryCount" => request.retry_count, "maxRetries" => request.max_retries, "delaySeconds" => delay)
        }
      )
    end

    # Settles the job as a dead letter. The API keeps the job data it has, so only the failure is sent.
    def dead_letter(body, correlation_id, headers)
      occurrence_id = correlation_id.to_s.downcase
      lease = @mutex.synchronize { @held.values.find { |l| l.occurrence_id.downcase == occurrence_id && !l.settled } }

      if lease.nil?
        @logger.warn("Occurrence #{correlation_id} could not be dead-lettered: its job is not leased any more.")
        return
      end

      message = JSON.parse(body)
      status = message["status"]

      settle(lease, Gateway::SETTLE_DEAD_LETTER,
             "retryCount" => Processor.parse_retry_count(headers),
             "maxRetries" => non_negative(headers["MaxRetries"]),
             "exception" => message["exception"],
             "status" => status.is_a?(Integer) ? status : Status::FAILED)
    end

    def settle(lease, settlement, fields = {})
      # Also after a failure nothing renews the lease any more. The lease id is read under the lock: a redelivery of
      # the running job replaces it.
      lease_id = @mutex.synchronize do
        next nil if lease.settled

        lease.settled = true
        lease.lease_id
      end

      return if lease_id.nil?

      request = {
        "id" => lease.id,
        "leaseId" => lease_id,
        "settlement" => settlement,
        "retryCount" => 0,
        "maxRetries" => 0,
        "delaySeconds" => 0,
        "exception" => nil,
        "status" => Status::FAILED
      }.merge(fields)

      begin
        unless @client.settle(request)
          lease.lost = true
          @logger.warn("Job message #{lease.id} was settled after its lease had been lost. The API delivers it again.")
        end
      rescue StandardError => e
        @logger.error("Could not settle job message #{lease.id} (settlement #{settlement}). The API delivers it again when its lease expires: #{e.message}")
      end
    end

    def non_negative(value)
      case value
      when Integer then [0, value].max
      when String then value.strip.match?(/\A\d+\z/) ? value.strip.to_i : 0
      else 0
      end
    end

    # Renewing

    def renew_loop
      last = monotonic

      Thread.handle_interrupt(StopRequested => :never) do
        # Short steps: the lease time is only known from the first answer on.
        until @background_stop.wait(renewal_step)
          held = @mutex.synchronize { @held.values.reject { |l| l.settled || l.lost } }

          if held.empty?
            last = monotonic
            next
          end

          next if monotonic - last < @lease_seconds / 3.0

          last = monotonic

          held.each_slice(MAX_RENEW_PER_REQUEST) do |part|
            Thread.handle_interrupt(StopRequested => :immediate) { renew(part) }
          end
        end
      end
    rescue StopRequested
      nil
    end

    def renew(leases)
      # The lease ids as sent: a redelivery of a running job can replace one meanwhile.
      sent = @mutex.synchronize { leases.map { |l| [l, l.lease_id] } }

      begin
        result = @client.renew(sent.map { |l, lease_id| { "id" => l.id, "leaseId" => lease_id } })
      rescue Gateway::GatewayError => e
        unless e.status == 409
          @logger.warn("Could not renew the leases of running jobs: #{e.message}")
          return
        end

        if leases.size == 1
          leases.first.lost = true
          @logger.warn("Lost the lease of job message #{leases.first.id}. The API delivers it again.")
          return
        end

        leases.each { |lease| renew([lease]) }
        return
      rescue StandardError => e
        @logger.warn("Could not renew the leases of running jobs: #{e.message}")
        return
      end

      lose(sent, result.lost) unless result.lost.empty?

      expected = @mutex.synchronize { leases.count { |l| !l.settled && @held[l.id].equal?(l) } }
      @logger.warn("Lost the lease of a running job. The API delivers it again.") if result.lost.empty? && result.renewed < expected
    end

    # The gateway said these leases are not held any more: another instance may run the jobs now. A job that still
    # runs here with the lease that was sent stops, without a final status or settlement. One whose lease was replaced
    # meanwhile by a redelivery keeps running.
    def lose(sent, lost_ids)
      lost_ids.uniq.each do |id|
        lease, sent_lease_id = sent.find { |l, _lease_id| l.id == id }
        next if lease.nil?

        lost = @mutex.synchronize do
          next false unless @held[lease.id].equal?(lease) && !lease.settled && lease.lease_id == sent_lease_id

          # Nothing renews or settles it any more.
          lease.settled = true
          lease.lost = true
        end

        next unless lost

        @logger.warn("Lost the lease of job message #{lease.id} (occurrence #{lease.occurrence_id}) to another instance. Cancelling its run.")
        @cancellations.abort_run(lease.occurrence_id, AbortReason::LEASE_LOST, "Another worker instance took over the lease of the job.")
      end
    end

    # Cancellations

    def cancellation_loop
      Thread.handle_interrupt(StopRequested => :never) do
        until @background_stop.aborted?
          begin
            cancellation_once
          rescue StandardError => e
            @logger.error("Unexpected error while asking for cancellations: #{e.class}: #{e.message}")
            @background_stop.wait(error_delay)
          end
        end
      end
    rescue StopRequested
      nil
    end

    def cancellation_once
      started = monotonic

      begin
        cancelled = Thread.handle_interrupt(StopRequested => :immediate) do
          @client.cancellations(@cancellations.running_ids.first(MAX_CANCELLATION_IDS), cancellation_wait)
        end
      rescue StandardError => e
        @logger.warn("Could not ask for cancellations. Trying again in #{Processor.seconds(error_delay)}s: #{e.message}")
        @background_stop.wait(error_delay)
        return
      end

      stopped = 0

      cancelled.each do |occurrence_id|
        next unless @cancellations.cancel(occurrence_id)

        stopped += 1
        @logger.info("Cancelling occurrence #{occurrence_id}.")
      end

      @background_stop.wait(min_poll_time) if stopped.zero? && monotonic - started < min_poll_time
    end
  end
end
