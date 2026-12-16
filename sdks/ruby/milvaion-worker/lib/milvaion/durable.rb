# frozen_string_literal: true

require "json"
require "time"

module Milvaion
  # Raised by a durable call (ctx.durable_sleep past 10 seconds, ctx.wait_for_event) to stop the job code while the
  # occurrence waits. It is not a StandardError, so a plain `rescue` does not catch it; do not rescue it at all. The
  # worker reports the occurrence as Suspended and the API sends it again when the wait is over. A handler that rescues
  # it anyway is still suspended, and every further durable call raises it again.
  class JobSuspended < Exception # rubocop:disable Lint/InheritException -- user code must not swallow it with a bare rescue
    # When the occurrence is resumed at the latest, a UTC Time.
    attr_reader :until_time

    def initialize(until_time, message)
      super(message)
      @until_time = until_time
    end
  end

  # A resumed occurrence made a durable call that does not match what an earlier run recorded at the same position:
  # the code between durable calls took another path, or steps were renamed, reordered or removed while the occurrence
  # was suspended. The occurrence fails permanently.
  class NonDeterministicReplayError < PermanentJobError; end

  # What JobContext#wait_for_event returns: the event that arrived, or that none did before the timeout.
  class DurableEvent
    # The event name waited for.
    attr_reader :name
    # The event's payload as JSON text; nil when the wait timed out or the event had none.
    attr_reader :payload

    def initialize(name, received, payload)
      @name = name
      @received = received
      @payload = payload
    end

    # False when the wait timed out.
    def received?
      @received
    end

    # The payload parsed (string keys); nil when there is none.
    def data
      return nil if payload.nil? || payload.strip.empty?

      JSON.parse(payload)
    rescue JSON::ParserError
      raise PermanentJobError, "The payload of event '#{name}' is not valid JSON."
    end
  end

  # The durable calls of one run of an occurrence: replays what earlier runs recorded, records what this run does, and
  # suspends the occurrence when it has to wait. See docs/githubdocs/WORKER-PROTOCOL.md, "Durable execution".
  #
  # Durable calls are numbered in the order the code makes them. On a replay the call at a position must be the same
  # kind and name as the one recorded there, or the run fails permanently. A checkpoint is kept as a Hash with symbol
  # keys (:seq, :kind, :name, :result, :until, :correlation, :done, :timed_out, :created_at, :done_at); times are UTC
  # Time objects or nil.
  class DurableRuntime
    # The protocol version this SDK speaks. A durable state of a later version is refused.
    VERSION = 1
    # The longest result one step may record, as JSON.
    MAX_RESULT_LENGTH = 262_144
    # The most durable calls one occurrence may make.
    MAX_CHECKPOINTS = 1000
    # Sleeps up to this many seconds wait in the worker; longer ones suspend the occurrence.
    INLINE_SLEEP_LIMIT = 10.0

    KIND_STEP = 0
    KIND_SLEEP = 1
    KIND_EVENT = 2

    # How often the occurrence was resumed before this run: 0 for the first run.
    attr_reader :resume
    # { until: Time, wait_seq: Integer or nil } once the code has to wait.
    attr_reader :suspension

    # state:   from DurableRuntime.state; nil for the first run.
    # publish: called with a finished checkpoint (wire form) to report it to the API right away.
    # clock:   returns the current Time; for tests.
    # wait:    waits the given seconds in the worker, for a short sleep.
    def initialize(state, publish: nil, clock: nil, wait: nil)
      if state && state[:version] > VERSION
        raise PermanentJobError, "The occurrence was suspended with durable protocol version #{state[:version]}, and this worker speaks " \
                                 "version #{VERSION}. Upgrade the worker SDK."
      end

      @history = {}
      (state ? state[:checkpoints] : []).each { |checkpoint| @history[checkpoint[:seq]] = checkpoint }
      @recorded = []
      @resume = state ? state[:resume] : 0
      @publish = publish
      @clock = clock || -> { Time.now.utc }
      @wait = wait || ->(seconds) { Kernel.sleep(seconds) if seconds.positive? }
      @next = 0
      @busy = false
      @mutex = Mutex.new
      @suspension = nil
    end

    # Runs the block once and records its result as JSON. On a later run of the same occurrence it returns the recorded
    # result without running the block. Either way the value is what the JSON reads back as (string keys), so the code
    # sees the same value on every run.
    def step(name, &block)
      raise ArgumentError, "A durable step needs a block." unless block

      validate_name(name, "step")

      enter do
        seq = @next
        recorded = @history[seq]

        if recorded
          expect_recorded(recorded, KIND_STEP, name, seq)

          if recorded[:done]
            @next += 1
            next decode_result(recorded[:result], "The recorded result of step '#{name}' (position #{seq})")
          end
        end

        check_room(seq)

        started_at = now
        value = yield

        json =
          begin
            JSON.generate(value)
          rescue JSON::GeneratorError, NoMethodError, TypeError => e
            raise PermanentJobError, "The result of step '#{name}' cannot be recorded as JSON: #{e.message}"
          end

        length = DurableRuntime.length(json)

        if length > MAX_RESULT_LENGTH
          raise PermanentJobError, "The result of step '#{name}' is #{length} characters as JSON; a step may record at most #{MAX_RESULT_LENGTH}. " \
                                   "Store large data elsewhere (files, the key/value store) and return a reference."
        end

        @next += 1
        record(checkpoint(seq, KIND_STEP, name, result: json, done: true, created_at: started_at, done_at: now), publish: true)

        decode_result(json, "The result of step '#{name}'")
      end
    end

    # Waits. A sleep of 10 seconds or less waits in the worker; a longer one suspends the occurrence until the time is
    # reached.
    def sleep(seconds)
      seconds = Float(seconds)
      raise ArgumentError, "A sleep cannot be negative." if seconds.negative?

      enter do
        seq = @next
        current = now
        recorded = @history[seq]

        if recorded
          expect_recorded(recorded, KIND_SLEEP, "sleep", seq)

          if recorded[:done] || recorded[:until].nil? || recorded[:until] <= current
            @next += 1
            record(finished(recorded, current), publish: true) unless recorded[:done]
            next nil
          end

          # Sent again before the timer was due, for example after a crash: wait for the rest of it.
          suspend(recorded[:until], nil, "Sleeping until #{Milvaion.iso(recorded[:until])}.")
        end

        check_room(seq)

        until_time = current + seconds

        if seconds <= INLINE_SLEEP_LIMIT
          @wait.call(seconds)
          @next += 1
          record(checkpoint(seq, KIND_SLEEP, "sleep", until_time: until_time, done: true, created_at: current, done_at: now), publish: true)
          next nil
        end

        record(checkpoint(seq, KIND_SLEEP, "sleep", until_time: until_time, created_at: current), publish: false)
        suspend(until_time, nil, "Sleeping until #{Milvaion.iso(until_time)}.")
      end
    end

    # Suspends the occurrence until an event with this name (and an accepted correlation) arrives or the timeout
    # (seconds) passes. Returns a DurableEvent.
    def wait_for_event(name, timeout, correlation = nil)
      validate_name(name, "event")
      timeout = Float(timeout)
      raise ArgumentError, "The timeout must be positive." unless timeout.positive?
      raise ArgumentError, "A correlation is at most 200 characters." if correlation && DurableRuntime.length(correlation.to_s) > 200

      correlation = correlation&.to_s

      enter do
        seq = @next
        current = now
        recorded = @history[seq]

        if recorded
          expect_recorded(recorded, KIND_EVENT, name, seq)

          if recorded[:done]
            @next += 1
            next DurableEvent.new(name, !recorded[:timed_out], recorded[:timed_out] ? nil : recorded[:result])
          end

          if recorded[:until].nil? || recorded[:until] <= current
            @next += 1
            timed_out = finished(recorded, current)
            timed_out[:timed_out] = true
            record(timed_out, publish: true)
            next DurableEvent.new(name, false, nil)
          end

          suspend(recorded[:until], seq, "Waiting for event '#{name}' until #{Milvaion.iso(recorded[:until])}.")
        end

        check_room(seq)

        until_time = current + timeout
        record(checkpoint(seq, KIND_EVENT, name, until_time: until_time, correlation: correlation, created_at: current), publish: false)
        suspend(until_time, seq, "Waiting for event '#{name}' until #{Milvaion.iso(until_time)}.")
      end
    end

    # The durable part of the Suspended status (without the job body), or nil if the run did not suspend.
    def report
      suspension = @mutex.synchronize { @suspension }
      return nil if suspension.nil?

      report = {
        "version" => VERSION,
        "checkpoints" => @mutex.synchronize { @recorded.dup }.map { |checkpoint| DurableRuntime.wire(checkpoint) },
        "suspendUntil" => Milvaion.iso(suspension[:until])
      }
      report["waitSeq"] = suspension[:wait_seq] unless suspension[:wait_seq].nil?
      report
    end

    # The durable state of a job body, or nil when the body has none (the first run). Property names are read
    # case-insensitively.
    def self.state(job)
      durable = property(job, "durable")
      return nil unless durable.is_a?(Hash)

      version = property(durable, "version")
      resume = property(durable, "resume")
      checkpoints = property(durable, "checkpoints")

      {
        version: version.is_a?(Numeric) ? version.to_i : VERSION,
        resume: resume.is_a?(Numeric) ? [0, resume.to_i].max : 0,
        checkpoints: (checkpoints.is_a?(Array) ? checkpoints : []).filter_map { |raw| read_checkpoint(raw) }
      }
    end

    # The resume of a job body: 0 for the first run.
    def self.resume_of(job)
      durable = property(job, "durable")
      resume = durable.is_a?(Hash) ? property(durable, "resume") : nil
      resume.is_a?(Numeric) ? [0, resume.to_i].max : 0
    end

    # The job body as received, as a Hash without its durable state: the API puts the current one in when it resumes
    # the occurrence. nil when the body is not a JSON object.
    def self.job_body(body)
      job = JSON.parse(body.to_s)
      return nil unless job.is_a?(Hash)

      job.reject { |key, _| key.to_s.casecmp?("durable") }
    rescue JSON::ParserError, EncodingError
      nil
    end

    # A checkpoint as it goes on the wire.
    def self.wire(checkpoint)
      wire = { "seq" => checkpoint[:seq], "kind" => checkpoint[:kind], "name" => checkpoint[:name] }
      wire["result"] = checkpoint[:result] unless checkpoint[:result].nil?
      wire["until"] = Milvaion.iso(checkpoint[:until]) unless checkpoint[:until].nil?
      wire["correlation"] = checkpoint[:correlation] unless checkpoint[:correlation].nil?
      wire["done"] = checkpoint[:done]
      wire["timedOut"] = checkpoint[:timed_out]
      wire["createdAt"] = Milvaion.iso(checkpoint[:created_at]) unless checkpoint[:created_at].nil?
      wire["doneAt"] = Milvaion.iso(checkpoint[:done_at]) unless checkpoint[:done_at].nil?
      wire
    end

    # Length in UTF-16 code units, as the API counts it.
    def self.length(text)
      text.to_s.encode(Encoding::UTF_16LE, invalid: :replace, undef: :replace).bytesize / 2
    end

    def self.read_checkpoint(raw)
      return nil unless raw.is_a?(Hash)

      seq = property(raw, "seq")
      kind = property(raw, "kind")
      name = property(raw, "name")
      return nil unless seq.is_a?(Numeric) && kind.is_a?(Numeric) && name.is_a?(String)

      result = property(raw, "result")
      correlation = property(raw, "correlation")

      {
        seq: seq.to_i,
        kind: kind.to_i,
        name: name,
        result: result.nil? || result.is_a?(String) ? result : JSON.generate(result),
        until: read_time(property(raw, "until")),
        correlation: correlation.is_a?(String) ? correlation : nil,
        done: property(raw, "done") == true,
        timed_out: property(raw, "timedOut") == true,
        created_at: read_time(property(raw, "createdAt")),
        done_at: read_time(property(raw, "doneAt"))
      }
    end

    # An ISO 8601 time as a UTC Time; a time without an offset is UTC.
    def self.read_time(value)
      return nil unless value.is_a?(String) && !value.strip.empty?

      text = value.strip
      text += "Z" unless text.match?(/(Z|[+-]\d\d:?\d\d)\z/i)
      Time.iso8601(text).utc
    rescue ArgumentError
      nil
    end

    # A property of a JSON object, matched case-insensitively.
    def self.property(object, name)
      return nil unless object.is_a?(Hash)
      return object[name] if object.key?(name)

      object.each { |key, value| return value if key.to_s.casecmp?(name) }
      nil
    end

    private_class_method :read_checkpoint, :read_time, :property

    private

    # Durable calls run one at a time, and none after the run suspended: code that rescued the suspension is told
    # again. A durable call made inside a step's block, or from another thread meanwhile, is refused.
    def enter
      @mutex.synchronize do
        raise JobSuspended.new(@suspension[:until], "The occurrence is suspended; durable calls are not possible until it is resumed.") if @suspension

        if @busy
          raise Error, "Durable calls must not run in parallel or inside a step: finish each one before the next, " \
                       "so every replay makes them in the same order."
        end

        @busy = true
      end

      begin
        yield
      ensure
        @mutex.synchronize { @busy = false }
      end
    end

    def record(checkpoint, publish:)
      @mutex.synchronize do
        @history[checkpoint[:seq]] = checkpoint
        @recorded << checkpoint
      end

      @publish&.call(DurableRuntime.wire(checkpoint)) if publish
    end

    def suspend(until_time, wait_seq, reason)
      @mutex.synchronize { @suspension = { until: until_time, wait_seq: wait_seq } }
      raise JobSuspended.new(until_time, reason)
    end

    def now
      @clock.call.utc
    end

    def check_room(seq)
      return if seq < MAX_CHECKPOINTS

      raise PermanentJobError, "An occurrence may make at most #{MAX_CHECKPOINTS} durable calls. Split the work into several jobs or workflow steps."
    end

    def validate_name(name, what)
      raise ArgumentError, "A durable #{what} needs a name." if !name.is_a?(String) || name.strip.empty?
      raise ArgumentError, "A durable #{what} name is at most 100 characters." if DurableRuntime.length(name) > 100
    end

    def expect_recorded(recorded, kind, name, seq)
      return if recorded[:kind] == kind && recorded[:name] == name

      raise NonDeterministicReplayError,
            "Durable replay does not match at position #{seq}: the code called #{describe(kind, name)}, but the occurrence recorded " \
            "#{describe(recorded[:kind], recorded[:name])} there. The code between durable calls must take the same path on every replay: " \
            "read the clock, random numbers and outside data inside a step, and do not reorder, rename or remove steps of occurrences " \
            "that are still suspended."
    end

    def describe(kind, name)
      case kind
      when KIND_STEP then "step '#{name}'"
      when KIND_SLEEP then "a sleep"
      else "a wait for event '#{name}'"
      end
    end

    def decode_result(json, what)
      return nil if json.nil? || json.strip.empty?

      JSON.parse(json)
    rescue JSON::ParserError => e
      raise NonDeterministicReplayError, "#{what} cannot be read back as JSON: #{e.message}"
    end

    def finished(checkpoint, current)
      checkpoint.merge(done: true, done_at: current)
    end

    def checkpoint(seq, kind, name, result: nil, until_time: nil, correlation: nil, done: false, timed_out: false, created_at: nil, done_at: nil)
      { seq: seq, kind: kind, name: name, result: result, until: until_time, correlation: correlation, done: done, timed_out: timed_out,
        created_at: created_at, done_at: done_at }
    end
  end
end
