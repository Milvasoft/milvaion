# frozen_string_literal: true

require "json"
require "net/http"
require "openssl"
require "uri"

module Milvaion
  # Client side of the API's worker gateway, used by the "http" transport (PostgreSQL-only mode).
  # See docs/portaldocs/37-worker-gateway.md in the repository. Only the standard library is used
  # (net/http), so the http transport needs neither a broker client nor Redis.
  module Gateway
    PATH = "/api/v1/worker-gateway/"
    MAX_WAIT_SECONDS = 30
    MAX_LOGS_PER_REQUEST = 1000

    SETTLE_ACK = 0
    SETTLE_REQUEUE = 1
    SETTLE_RETRY = 2
    SETTLE_DEAD_LETTER = 3

    # The gateway answered with an error status.
    class GatewayError < ConnectionError
      attr_reader :status

      def initialize(status, message)
        super(message)
        @status = status
      end
    end

    # The gateway did not answer in time.
    class GatewayTimeout < ConnectionError; end

    # Answer to a renewal. renewed: how many leases were still held. lost: message ids of the request whose lease is
    # not held any more (another instance may have taken the job over); empty from API versions that do not send it.
    RenewResult = Struct.new(:renewed, :lost)

    # Gateway settings with every default applied, validated. Built by WorkerOptions.
    class Settings
      KEYS = %i[base_url api_key request_timeout lease_wait].freeze

      # base_url:        address of the API, with its base path if it has one.
      # request_timeout: seconds one request may take, on top of the time a long poll waits.
      # lease_wait:      seconds a request for jobs waits for one (0 to 30).
      attr_reader :base_url, :request_timeout, :lease_wait

      def initialize(options)
        options = (options || {}).to_h.transform_keys(&:to_sym)
        unknown = options.keys - KEYS
        raise ArgumentError, "Unknown http option(s): #{unknown.join(', ')}" unless unknown.empty?

        base_url = options[:base_url].to_s.strip
        uri = parse_uri(base_url)

        unless uri && %w[http https].include?(uri.scheme.to_s.downcase) && !uri.host.to_s.empty?
          raise ArgumentError, "http base_url must be the http(s) address of the Milvaion API"
        end

        @base_url = base_url.sub(%r{/+\z}, "")

        api_key = options[:api_key].to_s.strip
        raise ArgumentError, "http api_key is required" if api_key.empty?
        raise ArgumentError, "http api_key must not contain line breaks" if api_key.match?(/[\r\n\0]/)

        @api_key = api_key
        @request_timeout = [1.0, number(options[:request_timeout], 30, "request_timeout")].max
        @lease_wait = number(options[:lease_wait], 20, "lease_wait").clamp(0, MAX_WAIT_SECONDS).to_i
      end

      # API key sent in the X-ApiKey header. Left out of inspect and to_s.
      def api_key
        @api_key
      end

      def inspect
        "#<#{self.class.name} base_url=#{base_url.inspect} api_key=[REDACTED] request_timeout=#{request_timeout} lease_wait=#{lease_wait}>"
      end

      alias to_s inspect

      private

      def parse_uri(value)
        URI.parse(value)
      rescue URI::InvalidURIError
        nil
      end

      def number(value, default, name)
        return default.to_f if value.nil? || value.to_s.strip.empty?

        Float(value)
      rescue ArgumentError, TypeError
        raise ArgumentError, "http #{name} must be a number, got #{value.inspect}"
      end
    end

    # The http options found in the environment, as a Hash for WorkerOptions' http:.
    # Reads MILVAION_HTTP_BASE_URL (or MILVAION_BASE_URL), MILVAION_HTTP_API_KEY (or MILVAION_API_KEY),
    # MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS and MILVAION_HTTP_LEASE_WAIT_SECONDS.
    def self.options_from_env(env)
      read = ->(key) { env[key].to_s.strip }
      first = ->(*keys) { keys.map { |key| read.call(key) }.find { |value| !value.empty? } }
      values = {}

      base_url = first.call("MILVAION_HTTP_BASE_URL", "MILVAION_BASE_URL")
      values[:base_url] = base_url if base_url

      api_key = first.call("MILVAION_HTTP_API_KEY", "MILVAION_API_KEY")
      values[:api_key] = api_key if api_key

      { "MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS" => :request_timeout, "MILVAION_HTTP_LEASE_WAIT_SECONDS" => :lease_wait }.each do |key, name|
        raw = read.call(key)
        next if raw.empty?

        begin
          values[name] = Float(raw)
        rescue ArgumentError
          raise ArgumentError, "#{key} must be a number, got #{raw.inspect}"
        end
      end

      values
    end

    # Whether a failed request may succeed when it is sent again.
    def self.transient?(error)
      return error.status >= 500 || [408, 429].include?(error.status) if error.is_a?(GatewayError)

      error.is_a?(GatewayTimeout) || error.is_a?(SystemCallError) || error.is_a?(IOError) || error.is_a?(SocketError) ||
        error.is_a?(Timeout::Error) || error.is_a?(OpenSSL::SSL::SSLError) || error.is_a?(Net::HTTPBadResponse)
    end

    # Reads a property case-insensitively, as the API's JSON settings do.
    def self.property(hash, name)
      return nil unless hash.is_a?(Hash)
      return hash[name] if hash.key?(name)

      lower = name.downcase
      hash.each { |key, value| return value if key.is_a?(String) && key.downcase == lower }
      nil
    end

    # Talks to {base_url}/api/v1/worker-gateway. Thread-safe: every request takes a keep-alive
    # connection of its own from a small pool. Redirects are not followed, since they would send the
    # API key to another address.
    class Client
      ATTEMPTS = 3
      MAX_IDLE_CONNECTIONS = 8
      STALE_ERRORS = [EOFError, IOError, Errno::ECONNRESET, Errno::EPIPE, Errno::ECONNABORTED].freeze

      attr_reader :settings, :worker_id, :instance_id
      # Seconds before the n-th repeat of a failed request is n times this.
      attr_accessor :retry_delay

      # instance_id: sent with lease requests, so the API knows which instance holds a lease.
      def initialize(settings, worker_id, logger, instance_id: nil)
        @settings = settings
        @worker_id = worker_id
        @instance_id = instance_id
        @logger = logger
        @retry_delay = 1
        @uri = URI.parse(settings.base_url)
        @base_path = @uri.path.to_s.sub(%r{/+\z}, "")
        @headers = {
          "X-ApiKey" => settings.api_key,
          "Accept" => "application/json",
          "User-Agent" => "milvaion-worker-ruby/#{Worker::VERSION}"
        }.freeze
        @mutex = Mutex.new
        @idle = []
        @closed = false
      end

      def inspect
        "#<#{self.class.name} base_url=#{settings.base_url.inspect} worker_id=#{worker_id.inspect}>"
      end

      def ping
        send_request("GET", "ping", nil, 0)
        nil
      end

      # Sends a worker message that a broker would carry in queue.
      def publish(queue, body)
        path =
          case queue
          when Protocol::QUEUE_WORKER_REGISTRATION then "register"
          when Protocol::QUEUE_WORKER_HEARTBEAT then "heartbeat"
          when Protocol::QUEUE_STATUS_UPDATES then "status"
          when Protocol::QUEUE_WORKER_LOGS then "logs?workerId=#{URI.encode_www_form_component(worker_id)}"
          else raise Error, "Queue #{queue.inspect} is not available over HTTP."
          end

        # A late heartbeat is worthless: the next one replaces it.
        post_with_retry(path, body, queue == Protocol::QUEUE_WORKER_HEARTBEAT ? 1 : ATTEMPTS)
      end

      # Asks for up to max_jobs jobs, waiting up to lease_wait seconds for one.
      def lease(max_jobs, excluded_job_types)
        wait = settings.lease_wait
        post_json("lease", { "workerId" => worker_id, "instanceId" => instance_id, "maxJobs" => max_jobs, "waitSeconds" => wait,
                             "excludedJobTypes" => excluded_job_types }, wait)
      end

      # Renews the leases ([{ "id", "leaseId" }]). Returns a RenewResult.
      def renew(leases)
        response = post_json("renew", { "workerId" => worker_id, "leases" => leases }, 0)
        lost = Gateway.property(response, "lost")
        RenewResult.new(Gateway.property(response, "renewed").to_i, lost.is_a?(Array) ? lost.map(&:to_i) : [])
      end

      # Settles a job. False when its lease is not held any more (409).
      def settle(request)
        post_with_retry("settle", JSON.generate({ "workerId" => worker_id }.merge(request)), ATTEMPTS)
        true
      rescue GatewayError => e
        return false if e.status == 409

        raise
      end

      # Occurrences among occurrence_ids to stop, waiting up to wait_seconds for one.
      def cancellations(occurrence_ids, wait_seconds)
        response = post_json("cancellations", { "workerId" => worker_id, "occurrenceIds" => occurrence_ids, "waitSeconds" => wait_seconds }, wait_seconds)
        Array(Gateway.property(response, "occurrenceIds")).map(&:to_s)
      end

      def close
        idle = @mutex.synchronize do
          @closed = true
          taken = @idle.dup
          @idle.clear
          taken
        end

        idle.each { |http| finish(http) }
      end

      private

      def post_json(path, body, wait)
        content = send_request("POST", path, JSON.generate(body), wait)
        return {} if content.strip.empty?

        value = JSON.parse(content)
        value.is_a?(Hash) ? value : {}
      rescue JSON::ParserError
        raise GatewayError.new(502, "The worker gateway answered #{path} with a body that is not JSON.")
      end

      def post_with_retry(path, body, attempts)
        attempt = 1

        begin
          send_request("POST", path, body, 0)
        rescue StandardError => e
          raise if attempt >= attempts || !Gateway.transient?(e)

          @logger.debug("Gateway request #{path.split('?').first} failed (attempt #{attempt}/#{attempts}): #{e.message}")
          Kernel.sleep(retry_delay * attempt)
          attempt += 1
          retry
        end

        nil
      end

      def send_request(method, path, body, wait)
        name = path.split("?").first
        status, content = exchange(method, PATH + path, body, wait)

        unless status.between?(200, 299)
          message = error_message(content)
          raise GatewayError.new(status, "The worker gateway answered #{status} to #{name}#{message.empty? ? '' : ": #{message}"}")
        end

        content
      rescue Net::OpenTimeout, Net::ReadTimeout, Net::WriteTimeout
        raise GatewayTimeout, "The worker gateway did not answer #{name} in time."
      end

      def exchange(method, path, body, wait)
        http = take_idle

        if http
          begin
            return perform(http, method, path, body, wait)
          rescue *STALE_ERRORS
            # The server closed the idle connection; send once more on a new one.
            nil
          end
        end

        perform(open_connection, method, path, body, wait)
      end

      def perform(http, method, path, body, wait)
        keep = false

        begin
          http.read_timeout = wait.to_f + settings.request_timeout
          request = method == "GET" ? Net::HTTP::Get.new(@base_path + path, @headers) : Net::HTTP::Post.new(@base_path + path, @headers)

          unless body.nil?
            request["Content-Type"] = "application/json; charset=utf-8"
            request.body = body
          end

          response = http.request(request)
          keep = true
          [response.code.to_i, response.body.to_s]
        ensure
          keep ? give_back(http) : finish(http)
        end
      end

      def open_connection
        http = Net::HTTP.new(@uri.hostname, @uri.port)
        http.use_ssl = @uri.scheme.to_s.casecmp?("https")
        http.open_timeout = settings.request_timeout
        http.write_timeout = settings.request_timeout
        http.read_timeout = settings.request_timeout
        http.max_retries = 0
        http.start
        http
      end

      def take_idle
        @mutex.synchronize { @idle.pop }
      end

      def give_back(http)
        kept = @mutex.synchronize do
          next false if @closed || @idle.size >= MAX_IDLE_CONNECTIONS

          @idle << http
          true
        end

        finish(http) unless kept
      end

      def finish(http)
        http.finish if http.started?
      rescue StandardError
        nil
      end

      def error_message(content)
        value = JSON.parse(content.to_s)
        message = Gateway.property(value, "message")
        message.is_a?(String) ? message : ""
      rescue JSON::ParserError
        ""
      end
    end
  end
end
