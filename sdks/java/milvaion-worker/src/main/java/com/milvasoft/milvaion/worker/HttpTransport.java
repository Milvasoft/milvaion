package com.milvasoft.milvaion.worker;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.node.ObjectNode;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.Semaphore;
import java.util.concurrent.TimeUnit;

/**
 * The HTTP transport: leases jobs from the API's worker gateway with long polls, for when the API runs in
 * PostgreSQL-only mode. No broker and no Redis are used. See docs/portaldocs/37-worker-gateway.md.
 *
 * <p>A job is leased only when the instance has a free slot, and job types at their own limit are left out of the
 * request. Leases are renewed every third of {@code leaseSeconds} while their jobs run; a worker that dies stops
 * renewing, and the API delivers its jobs again. A retry is scheduled by the API, so a failed job holds no slot while
 * it waits. Cancellations are long-polled from the gateway instead of Redis.
 */
final class HttpTransport implements WorkerTransport {
    private static final Logger LOG = LoggerFactory.getLogger(HttpTransport.class);
    private static final int MAX_JOBS_PER_REQUEST = 20;
    private static final int MAX_RENEW_PER_REQUEST = 500;
    private static final int MAX_CANCELLATION_IDS = 1000;
    private static final int CANCELLATION_WAIT_SECONDS = 20;
    private static final long MINIMUM_POLL_MS = 1000;
    private static final long RENEW_STEP_MS = 250;

    private final WorkerOptions options;
    private final GatewayClient client;
    private final CancellationRegistry cancellations;
    private final int maxParallel;
    private final Semaphore slots;
    private final Map<String, Semaphore> typeSlots = new LinkedHashMap<>();
    private final Map<String, String> typeNames = new LinkedHashMap<>();
    private final ConcurrentHashMap<Long, HttpDelivery> held = new ConcurrentHashMap<>();
    private final JobTransport jobTransport = new HttpJobTransport();
    private final ScheduledExecutorService renewer = Executors.newSingleThreadScheduledExecutor(r -> LogBuffer.daemon(r, "milvaion-http-renew"));
    private ExecutorService executor;
    private JobProcessor processor;
    private WorkerTransport.Hooks hooks;
    private Thread leaseThread;
    private Thread cancellationThread;
    private volatile int leaseSeconds = 60;
    private volatile long lastRenewal = System.nanoTime();
    private volatile boolean stopping;
    private volatile boolean closing;
    long errorDelayMs = 5000;

    HttpTransport(WorkerOptions options, CancellationRegistry cancellations) {
        this.options = options;
        this.client = new GatewayClient(options.http(), options.workerId(), options.instanceId());
        this.cancellations = cancellations;
        this.maxParallel = options.maxParallelJobs();
        this.slots = new Semaphore(maxParallel);
    }

    @Override
    public String name() {
        return "HTTP";
    }

    @Override
    public boolean usesRedis() {
        return false;
    }

    @Override
    public JobTransport jobs() {
        return jobTransport;
    }

    @Override
    public void start(Map<String, ResolvedJob> jobs, JobProcessor processor, Hooks hooks) throws Exception {
        this.processor = processor;
        this.hooks = hooks;

        for (ResolvedJob job : jobs.values()) {
            String key = job.name().toLowerCase(Locale.ROOT);
            typeSlots.put(key, new Semaphore(Math.max(1, job.maxParallelJobs())));
            typeNames.put(key, job.name());
        }

        registerAtStartup();

        executor = Executors.newCachedThreadPool(r -> LogBuffer.daemon(r, "milvaion-http-job"));
        renewer.scheduleWithFixedDelay(this::renewQuietly, RENEW_STEP_MS, RENEW_STEP_MS, TimeUnit.MILLISECONDS);
        leaseThread = LogBuffer.daemon(this::leaseLoop, "milvaion-http-lease");
        cancellationThread = LogBuffer.daemon(this::cancellationLoop, "milvaion-http-cancellations");
        leaseThread.start();
        cancellationThread.start();

        LOG.info("Leasing jobs from the worker gateway at {} (max {} job(s) in parallel).", client.baseAddress(), maxParallel);
    }

    /** Registers, retrying errors that may pass until the startup timeout. A refusal (bad key, taken worker id) fails at once. */
    private void registerAtStartup() throws Exception {
        long deadline = System.nanoTime() + options.startupTimeout().toNanos();

        while (true) {
            try {
                hooks.register();
                return;
            } catch (GatewayClient.GatewayException e) {
                if (!e.isTransient()) throw new IllegalStateException("The worker gateway refused to register the worker: " + e.getMessage(), e);

                waitBeforeRegistering(deadline, e);
            } catch (java.io.IOException e) {
                waitBeforeRegistering(deadline, e);
            }
        }
    }

    private void waitBeforeRegistering(long deadline, Exception e) throws InterruptedException {
        if (System.nanoTime() + 2_000_000_000L > deadline)
            throw new IllegalStateException("Could not register with the worker gateway at " + client.baseAddress() + " within "
                    + options.startupTimeout() + ": " + e.getMessage(), e);

        LOG.warn("Could not register with the worker gateway: {}. Retrying...", e.getMessage());
        Thread.sleep(2000);
    }

    // ---------------------------------------------------------------- leasing

    private void leaseLoop() {
        while (!stopping) {
            try {
                leaseOnce();
            } catch (InterruptedException e) {
                if (stopping) break;
            } catch (Throwable e) {
                LOG.error("Unexpected error in the HTTP lease loop.", e);
                sleepQuietly(errorDelayMs);
            }
        }
    }

    private void leaseOnce() throws InterruptedException {
        slots.acquire();

        int taken = 1;

        while (taken < MAX_JOBS_PER_REQUEST && slots.tryAcquire()) taken++;

        try {
            long started = System.nanoTime();
            List<String> full = new ArrayList<>();

            typeSlots.forEach((key, slot) -> {
                if (slot.availablePermits() == 0) full.add(typeNames.get(key));
            });

            JsonNode response = client.lease(taken, full);
            int seconds = GatewayClient.field(response, "leaseSeconds").asInt(0);

            if (seconds > 0) leaseSeconds = seconds;

            JsonNode jobs = GatewayClient.field(response, "jobs");
            int count = 0;

            if (jobs.isArray()) {
                for (JsonNode job : jobs) {
                    HttpDelivery delivery = toDelivery(job);

                    if (delivery == null) continue;

                    count++;

                    if (takeOverLease(delivery)) continue; // its slot is released with the unused ones below

                    if (stopping) {
                        // Answered while stopping: give the job back at once.
                        Thread.interrupted();
                        delivery.settle(GatewayClient.REQUEUE, 0, 0, 0, null, null);
                        continue;
                    }

                    taken--;
                    start(delivery);
                }
            }

            // The API answers at once while it shuts down.
            if (count == 0 && !stopping && System.nanoTime() - started < MINIMUM_POLL_MS * 1_000_000) Thread.sleep(MINIMUM_POLL_MS);
        } catch (InterruptedException e) {
            throw e;
        } catch (Exception e) {
            if (stopping) return;

            if (e instanceof GatewayClient.GatewayException gateway && gateway.statusCode() == 403) {
                // The API may have lost the registration, for example after a restore. Register again.
                LOG.warn("The worker gateway does not know this worker any more ({}). Registering again.", e.getMessage());
                hooks.reregister();
            } else {
                LOG.warn("Could not lease jobs from the worker gateway. Trying again in {}s: {}", errorDelayMs / 1000.0, e.getMessage());
            }

            Thread.sleep(errorDelayMs);
        } finally {
            if (taken > 0) slots.release(taken);
        }
    }

    private HttpDelivery toDelivery(JsonNode job) {
        JsonNode id = GatewayClient.field(job, "id");
        JsonNode leaseId = GatewayClient.field(job, "leaseId");

        if (!id.canConvertToLong() || !leaseId.isTextual()) {
            LOG.warn("The worker gateway handed out a job without an id or lease id. Ignoring it; it is delivered again when its lease expires.");
            return null;
        }

        String occurrenceId = GatewayClient.field(job, "occurrenceId").asText("");
        int retryCount = Math.max(0, GatewayClient.field(job, "retryCount").asInt(0));
        boolean redelivered = GatewayClient.field(job, "redelivered").asBoolean(false);
        JsonNode bodyNode = GatewayClient.field(job, "body");
        byte[] body = bodyNode.isTextual() ? bodyNode.asText().getBytes(StandardCharsets.UTF_8) : new byte[0];

        return new HttpDelivery(id.asLong(), leaseId.asText(), occurrenceId, retryCount, redelivered, body);
    }

    /**
     * When the API or its database was away longer than a lease, the lease of a job still running here expires and the
     * gateway hands the job out again, usually to this same instance. Starting it would run the job twice side by side.
     * Instead the running attempt carries on under the new lease, so its renewals and its final settle use it.
     * Returns true when the delivery was such a redelivery and must not be started.
     */
    private boolean takeOverLease(HttpDelivery delivery) {
        HttpDelivery running = held.get(delivery.id);

        if (running == null || !running.replaceLease(delivery.leaseId)) return false;

        LOG.warn("The worker gateway handed out job message {} (occurrence {}) again while it still runs here. Not starting a second run; "
                + "the running one continues under the new lease.", delivery.id, delivery.occurrenceId);

        return true;
    }

    /** Runs a leased job. Its instance slot is already taken. */
    private void start(HttpDelivery delivery) {
        held.put(delivery.id, delivery);

        try {
            executor.execute(() -> run(delivery));
        } catch (RuntimeException e) {
            held.remove(delivery.id);
            slots.release();
            delivery.settle(GatewayClient.REQUEUE, 0, 0, 0, null, null);
        }
    }

    private void run(HttpDelivery delivery) {
        Semaphore typeSlot = null;

        try {
            Semaphore slot = typeSlot(delivery.body);

            if (slot != null && !slot.tryAcquire()) {
                // More jobs of one type arrived in one answer than may run. The next request leaves the type out.
                delivery.settle(GatewayClient.REQUEUE, 0, 0, 0, null, null);
                return;
            }

            typeSlot = slot;

            Map<String, Object> headers = new LinkedHashMap<>();
            headers.put("OccurrenceId", delivery.occurrenceId);
            headers.put("x-retry-count", delivery.retryCount);

            processor.handle(new Delivery(delivery.body, headers, delivery.occurrenceId, delivery.redelivered, delivery), null);
        } catch (Throwable e) {
            LOG.error("Job message {} failed unexpectedly.", delivery.id, e);
        } finally {
            held.remove(delivery.id, delivery);

            if (typeSlot != null) typeSlot.release();

            slots.release();
        }
    }

    private Semaphore typeSlot(byte[] body) {
        JsonNode job = Json.parse(body);

        if (job == null || !job.isObject()) return null; // the processor rejects it

        JsonNode name = GatewayClient.field(job, "jobNameInWorker");

        return name.isTextual() ? typeSlots.get(name.asText().toLowerCase(Locale.ROOT)) : null;
    }

    // ---------------------------------------------------------------- lease renewal

    private void renewQuietly() {
        try {
            renew();
        } catch (Throwable e) {
            LOG.warn("Could not renew the leases of running jobs: {}", e.getMessage());
        }
    }

    /** Called every {@value #RENEW_STEP_MS} ms: the lease time is only known from the first answer on and may be short. */
    private void renew() throws Exception {
        List<HttpDelivery> active = new ArrayList<>();

        for (HttpDelivery delivery : held.values()) {
            if (!delivery.settled) active.add(delivery);
        }

        if (active.isEmpty()) {
            lastRenewal = System.nanoTime();
            return;
        }

        if (System.nanoTime() - lastRenewal < leaseSeconds * 1_000_000_000L / 3) return;

        lastRenewal = System.nanoTime();

        for (int from = 0; from < active.size(); from += MAX_RENEW_PER_REQUEST) {
            List<HttpDelivery> chunk = active.subList(from, Math.min(active.size(), from + MAX_RENEW_PER_REQUEST));
            Map<Long, String> leases = new LinkedHashMap<>();

            chunk.forEach(d -> leases.put(d.id, d.leaseId));

            GatewayClient.Renewal renewal;

            try {
                renewal = client.renew(leases);
            } catch (GatewayClient.GatewayException e) {
                if (e.statusCode() != 409) throw e;

                renewal = new GatewayClient.Renewal(0, List.of());
            }

            int renewed = renewal.renewed();

            for (long id : renewal.lost()) loseLease(id, leases.get(id));

            // Leases replaced by a redelivery meanwhile are not counted: the job holds a newer lease.
            long stillHeld = chunk.stream().filter(d -> !d.settled && held.containsKey(d.id) && d.leaseId.equals(leases.get(d.id))).count();

            if (renewed < stillHeld)
                LOG.warn("Worker {} lost the lease of a running job. The API delivers it again.", options.instanceId());
        }
    }

    /**
     * The gateway says the lease sent in a renewal is no longer held: another instance took the job over after the
     * lease expired, so both would run it. The run here is cancelled and reports nothing more; the API would refuse its
     * status updates and settle anyway. Nothing happens when the job has moved to a newer lease meanwhile (a redelivery
     * to this instance, see {@link #takeOverLease}) or has already been settled.
     */
    private void loseLease(long id, String sentLeaseId) {
        HttpDelivery delivery = held.get(id);

        if (delivery == null || sentLeaseId == null || !delivery.loseLease(sentLeaseId)) return;

        LOG.warn("Lost the lease of job message {} (occurrence {}) to another instance. Cancelling its run.", id, delivery.occurrenceId);

        cancellations.loseLease(delivery.occurrenceId);
    }

    // ---------------------------------------------------------------- cancellations

    private void cancellationLoop() {
        while (!closing) {
            try {
                long started = System.nanoTime();
                List<String> running = cancellations.runningOccurrenceIds(MAX_CANCELLATION_IDS);
                int stopped = 0;

                for (String occurrenceId : client.cancellations(running, CANCELLATION_WAIT_SECONDS)) {
                    if (cancellations.cancel(occurrenceId, null)) {
                        stopped++;
                        LOG.info("Cancelling occurrence {} as the worker gateway asked.", occurrenceId);
                    }
                }

                if (stopped == 0 && System.nanoTime() - started < MINIMUM_POLL_MS * 1_000_000) Thread.sleep(MINIMUM_POLL_MS);
            } catch (InterruptedException e) {
                if (closing) break;
            } catch (Exception e) {
                if (closing) break;

                LOG.warn("Could not ask the worker gateway for cancellations. Trying again in {}s: {}", errorDelayMs / 1000.0, e.getMessage());
                sleepQuietly(errorDelayMs);
            }
        }
    }

    // ---------------------------------------------------------------- settling

    /** One leased job. It is its own settler; once settled, later outcomes are ignored. */
    private final class HttpDelivery implements Delivery.Settler {
        final long id;
        /** Replaced when the gateway hands the job out again while it still runs here. */
        volatile String leaseId;
        final String occurrenceId;
        final int retryCount;
        final boolean redelivered;
        final byte[] body;
        volatile boolean settled;

        HttpDelivery(long id, String leaseId, String occurrenceId, int retryCount, boolean redelivered, byte[] body) {
            this.id = id;
            this.leaseId = leaseId;
            this.occurrenceId = occurrenceId;
            this.retryCount = retryCount;
            this.redelivered = redelivered;
            this.body = body;
        }

        /** Moves the job to a new lease. False once it is settled: then the redelivery is a new run. */
        synchronized boolean replaceLease(String newLeaseId) {
            if (settled) return false;

            leaseId = newLeaseId;

            return true;
        }

        /**
         * Marks the job settled without telling the gateway, when the lease a renewal sent was lost. False when the job
         * is already settled or holds another lease by now.
         */
        synchronized boolean loseLease(String lostLeaseId) {
            if (settled || !lostLeaseId.equals(leaseId)) return false;

            settled = true;

            return true;
        }

        @Override
        public void ack() {
            settle(GatewayClient.ACK, 0, 0, 0, null, null);
        }

        @Override
        public void nack(boolean requeue) {
            if (requeue) settle(GatewayClient.REQUEUE, 0, 0, 0, null, null);
            else reject("The worker rejected the message.");
        }

        @Override
        public void reject(String reason) {
            settle(GatewayClient.DEAD_LETTER, retryCount, 0, 0, reason, JobStatus.FAILED.code());
        }

        /** Tells the gateway the outcome. Never throws: when it cannot be told, the job is delivered again after its lease expires. */
        synchronized void settle(int settlement, int retries, int maxRetries, int delaySeconds, String exception, Integer status) {
            if (settled) return;

            ObjectNode request = Json.object();
            request.put("id", id);
            request.put("leaseId", leaseId);
            request.put("settlement", settlement);
            request.put("retryCount", retries);
            request.put("maxRetries", maxRetries);
            request.put("delaySeconds", delaySeconds);
            request.put("exception", exception);
            request.put("status", status == null ? JobStatus.FAILED.code() : status);

            try {
                // Not stopped by shutdown: the outcome has to reach the API.
                if (!client.settle(request))
                    LOG.warn("Job message {} was settled after its lease had been lost. The API delivers it again.", id);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                LOG.error("Settling job message {} was interrupted. The API delivers it again when its lease expires.", id);
            } catch (Exception e) {
                LOG.error("Could not settle job message {} (settlement {}). The API delivers it again when its lease expires: {}", id, settlement, e.getMessage());
            }

            // Also after a failure: nothing renews the lease any more.
            settled = true;
        }
    }

    private HttpDelivery heldByOccurrence(String occurrenceId) {
        for (HttpDelivery delivery : held.values()) {
            if (!delivery.settled && delivery.occurrenceId.equalsIgnoreCase(occurrenceId)) return delivery;
        }

        return null;
    }

    private final class HttpJobTransport implements JobTransport {
        @Override
        public void publishStatus(String occurrenceId, byte[] body) throws Exception {
            client.status(body);
        }

        @Override
        public boolean waitsForRetryDelay() {
            return false; // the API holds the job until it is due
        }

        @Override
        public void publishRetry(Delivery delivery, ResolvedJob consumer, String jobId, String occurrenceId, int retryCount, int maxRetries, Duration delay) {
            HttpDelivery leased = delivery.settler() instanceof HttpDelivery d ? d : heldByOccurrence(occurrenceId);

            if (leased == null) {
                LOG.warn("Job {} could not be retried: it is not leased any more (occurrence {}).", jobId, occurrenceId);
                return;
            }

            leased.settle(GatewayClient.RETRY, retryCount, maxRetries, delaySeconds(delay), null, null);
        }

        @Override
        public void publishDeadLetter(String jobId, String occurrenceId, byte[] body, int retryCount, int maxRetries) {
            // The API keeps the job data it has, with its secret references, so only the failure is sent.
            HttpDelivery leased = heldByOccurrence(occurrenceId);

            if (leased == null) {
                LOG.warn("Job {} could not be dead-lettered: it is not leased any more (occurrence {}).", jobId, occurrenceId);
                return;
            }

            JsonNode message = Json.parse(body);
            String exception = message == null ? null : GatewayClient.field(message, "exception").asText(null);
            JsonNode status = message == null ? null : GatewayClient.field(message, "status");

            leased.settle(GatewayClient.DEAD_LETTER, retryCount, maxRetries, 0, exception,
                    status != null && status.isInt() ? status.asInt() : JobStatus.FAILED.code());
        }
    }

    static int delaySeconds(Duration delay) {
        if (delay == null || delay.isNegative() || delay.isZero()) return 0;

        return (int) Math.min(Integer.MAX_VALUE, (delay.toMillis() + 999) / 1000);
    }

    // ---------------------------------------------------------------- publishing

    @Override
    public void publishRegistration(byte[] body) throws Exception {
        client.register(body);
    }

    @Override
    public void publishHeartbeat(byte[] body) throws Exception {
        client.heartbeat(body);
    }

    @Override
    public void publishLogs(String key, byte[] body) throws Exception {
        client.logs(body);
    }

    // ---------------------------------------------------------------- lifecycle

    @Override
    public void stopConsuming() {
        stopping = true;

        if (leaseThread != null) leaseThread.interrupt();
    }

    @Override
    public void close() {
        stopping = true;
        closing = true;

        for (Thread thread : new Thread[]{leaseThread, cancellationThread}) {
            if (thread == null) continue;

            thread.interrupt();

            try {
                thread.join(5000);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            }
        }

        renewer.shutdownNow();

        // Jobs whose handlers did not stop: give them back so they run again.
        for (HttpDelivery delivery : held.values()) {
            if (!delivery.settled) delivery.settle(GatewayClient.REQUEUE, 0, 0, 0, null, null);
        }

        if (executor != null) executor.shutdownNow();
    }

    private static void sleepQuietly(long millis) {
        try {
            Thread.sleep(millis);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }
}
