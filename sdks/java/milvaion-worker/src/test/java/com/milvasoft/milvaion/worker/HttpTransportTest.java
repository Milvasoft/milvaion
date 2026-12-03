package com.milvasoft.milvaion.worker;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.node.ArrayNode;
import com.fasterxml.jackson.databind.node.ObjectNode;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

import java.io.IOException;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Queue;
import java.util.Set;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.Executors;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Function;
import java.util.function.Predicate;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

/** The HTTP transport against an in-process fake of the API's worker gateway. */
class HttpTransportTest {
    static final String API_KEY = "test-key-123";
    static final String WORKER = "http-test-worker";
    static final String JOB_ID = "0193a6c2-0000-7c41-9a3b-2f6e8d4c1b99";
    static final String LEASE = "0193a6c2-1111-7c41-9a3b-2f6e8d4c1b00";
    static final String LEASE_2 = "0193a6c2-2222-7c41-9a3b-2f6e8d4c1b00";

    private FakeGateway gateway;
    private Sentinels sentinels;
    private MilvaionWorker worker;

    @BeforeEach
    void setUp() throws IOException {
        gateway = new FakeGateway();
        sentinels = new Sentinels();
    }

    @AfterEach
    void tearDown() throws Exception {
        if (worker != null) worker.close();

        gateway.close();
        sentinels.close();
    }

    // ---------------------------------------------------------------- tests

    @Test
    void leasedJobIsProcessedAndAcked() throws Exception {
        worker = newWorker(options()).job("SdkHttpJob", ctx -> {
            ctx.log("hello from the job");
            return Map.of("ok", true, "language", "java");
        });
        worker.start();

        String occurrence = occurrence(1);
        gateway.jobs.add(job(11, occurrence, "SdkHttpJob", 0, false));

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 11).body();
        assertEquals(GatewayClient.ACK, settle.path("settlement").asInt());
        assertEquals(LEASE, settle.path("leaseId").asText());
        assertEquals(WORKER, settle.path("workerId").asText());

        List<JsonNode> statuses = gateway.bodies("status");
        assertTrue(statuses.stream().anyMatch(s -> s.path("occurrenceId").asText().equals(occurrence) && s.path("status").asInt() == JobStatus.RUNNING.code()));
        JsonNode completed = statuses.stream().filter(s -> s.path("status").asInt() == JobStatus.COMPLETED.code()).findFirst().orElseThrow();
        assertEquals(occurrence, completed.path("occurrenceId").asText());
        assertEquals(Map.of("ok", true, "language", "java"), Json.MAPPER.readValue(completed.path("result").asText(), Map.class));

        FakeGateway.Request logs = gateway.await("logs", r -> true);
        assertEquals("workerId=" + WORKER, logs.query());
        assertTrue(logs.body().path("logs").toString().contains("hello from the job"));

        assertEquals("register", gateway.requests.get(0).path(), "registers before anything else");
        JsonNode registration = gateway.requests.get(0).body();
        assertEquals(WORKER, registration.path("workerId").asText());
        assertTrue(registration.path("jobTypes").toString().contains("SdkHttpJob"));

        JsonNode lease = gateway.await("lease", r -> true).body();
        assertEquals(WORKER, lease.path("workerId").asText());
        assertEquals(1, lease.path("waitSeconds").asInt());
        assertTrue(lease.path("maxJobs").asInt() >= 1 && lease.path("maxJobs").asInt() <= 4);
        assertTrue(lease.path("excludedJobTypes").isArray());
    }

    @Test
    void everyRequestCarriesTheApiKey() throws Exception {
        worker = newWorker(options()).job("SdkHttpJob", ctx -> "done");
        worker.start();
        gateway.jobs.add(job(12, occurrence(2), "SdkHttpJob", 0, false));
        gateway.await("settle", r -> true);
        worker.close();

        List<String> paths = gateway.requests.stream().map(FakeGateway.Request::path).distinct().toList();
        assertTrue(paths.containsAll(List.of("register", "heartbeat", "lease", "status", "settle", "cancellations")), paths.toString());
        assertTrue(gateway.requests.stream().allMatch(r -> API_KEY.equals(r.apiKey())), "X-ApiKey on every request");
    }

    @Test
    void failingJobIsSettledAsRetryWithBackoff() throws Exception {
        worker = newWorker(options()).job("FlakyJob", ctx -> {
            throw new IllegalStateException("boom");
        }, new JobOptions().maxRetries(3).baseRetryDelay(Duration.ofSeconds(2)));
        worker.start();

        gateway.jobs.add(job(21, occurrence(3), "FlakyJob", 1, false));

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 21).body();
        assertEquals(GatewayClient.RETRY, settle.path("settlement").asInt());
        assertEquals(2, settle.path("retryCount").asInt(), "retries made including the next one");
        assertEquals(3, settle.path("maxRetries").asInt());
        assertEquals(4, settle.path("delaySeconds").asInt(), "2 s × 2^1");

        Thread.sleep(300);
        assertEquals(1, gateway.bodies("settle").size(), "the processor's ack after the retry is not sent again");
        assertTrue(gateway.bodies("status").stream().noneMatch(s -> s.path("status").asInt() == JobStatus.FAILED.code()));
    }

    @Test
    void lastRetryIsDeadLettered() throws Exception {
        worker = newWorker(options()).job("FlakyJob", ctx -> {
            throw new IllegalStateException("still broken");
        }, new JobOptions().maxRetries(3).baseRetryDelay(Duration.ofSeconds(1)));
        worker.start();

        gateway.jobs.add(job(22, occurrence(4), "FlakyJob", 3, false));

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 22).body();
        assertEquals(GatewayClient.DEAD_LETTER, settle.path("settlement").asInt());
        assertEquals(3, settle.path("retryCount").asInt());
        assertEquals(3, settle.path("maxRetries").asInt());
        assertEquals(JobStatus.FAILED.code(), settle.path("status").asInt());
        assertTrue(settle.path("exception").asText().startsWith("Max retries (3) exceeded."), settle.toString());
    }

    @Test
    void permanentErrorIsDeadLettered() throws Exception {
        worker = newWorker(options()).job("BadDataJob", ctx -> {
            throw new PermanentJobException("bad data");
        });
        worker.start();

        gateway.jobs.add(job(31, occurrence(5), "BadDataJob", 0, false));

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 31).body();
        assertEquals(GatewayClient.DEAD_LETTER, settle.path("settlement").asInt());
        assertEquals(0, settle.path("maxRetries").asInt());
        assertTrue(settle.path("exception").asText().startsWith("[PERMANENT FAILURE] "), settle.toString());
        assertEquals(1, gateway.bodies("settle").size());
    }

    @Test
    void conflictOnSettleDoesNotStopTheWorker() throws Exception {
        worker = newWorker(options()).job("SdkHttpJob", ctx -> "ok");
        worker.start();

        gateway.settleStatuses.add(409);
        gateway.jobs.add(job(41, occurrence(6), "SdkHttpJob", 0, false));
        gateway.await("settle", r -> r.body().path("id").asLong() == 41);

        gateway.jobs.add(job(42, occurrence(7), "SdkHttpJob", 0, true));
        JsonNode second = gateway.await("settle", r -> r.body().path("id").asLong() == 42).body();
        assertEquals(GatewayClient.ACK, second.path("settlement").asInt());

        waitUntil(() -> worker.runningJobs() == 0);
        assertEquals(1, gateway.bodies("settle").stream().filter(s -> s.path("id").asLong() == 41).count(), "a lost lease is not retried");
    }

    @Test
    void cancellationFromTheGatewayStopsARunningJob() throws Exception {
        worker = newWorker(options()).job("LongJob", ctx -> {
            Thread.sleep(30_000);
            return "finished";
        });
        worker.start();

        String occurrence = occurrence(8);
        gateway.jobs.add(job(51, occurrence, "LongJob", 0, false));
        gateway.await("status", r -> r.body().path("status").asInt() == JobStatus.RUNNING.code());

        gateway.cancellations.add(occurrence);

        JsonNode cancelled = gateway.await("status", r -> r.body().path("status").asInt() == JobStatus.CANCELLED.code()).body();
        assertEquals(occurrence, cancelled.path("occurrenceId").asText());

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 51).body();
        assertEquals(GatewayClient.ACK, settle.path("settlement").asInt());
        assertTrue(gateway.bodies("cancellations").stream().anyMatch(c -> c.path("occurrenceIds").toString().contains(occurrence)),
                "the running occurrence is sent with the cancellation poll");
    }

    @Test
    void renewsLeasesAndLeavesFullJobTypesOut() throws Exception {
        gateway.leaseSeconds = 1;
        worker = newWorker(options()).job("SlowJob", ctx -> {
            Thread.sleep(1500);
            return "ok";
        }, new JobOptions().maxParallelJobs(1));
        worker.start();

        gateway.jobs.add(job(61, occurrence(9), "SlowJob", 0, false));

        JsonNode renew = gateway.await("renew", r -> r.body().path("leases").size() > 0).body();
        assertEquals(WORKER, renew.path("workerId").asText());
        assertEquals(61, renew.path("leases").path(0).path("id").asLong());
        assertEquals(LEASE, renew.path("leases").path(0).path("leaseId").asText());

        gateway.await("lease", r -> r.body().path("excludedJobTypes").toString().contains("SlowJob"));
        gateway.await("settle", r -> r.body().path("id").asLong() == 61);
    }

    @Test
    void redeliveryOfAJobStillRunningHereDoesNotStartASecondRun() throws Exception {
        CountDownLatch release = new CountDownLatch(1);
        AtomicInteger runs = new AtomicInteger();
        worker = newWorker(options().maxParallelJobs(2)).job("LongJob", ctx -> {
            runs.incrementAndGet();
            release.await(30, TimeUnit.SECONDS);
            return "finished";
        }).job("QuickJob", ctx -> "quick");
        worker.start();

        String occurrence = occurrence(12);
        gateway.jobs.add(job(91, occurrence, "LongJob", 0, false));
        gateway.await("status", r -> r.body().path("status").asInt() == JobStatus.RUNNING.code());

        // The lease expired while the API was away; the gateway hands the same message out again with a new lease.
        gateway.jobs.add(job(91, occurrence, "LongJob", 0, true, LEASE_2));
        waitUntil(() -> gateway.jobs.isEmpty());

        // The slot taken for the redelivery is free again: with 2 slots and one job running, another job runs.
        gateway.jobs.add(job(92, occurrence(13), "QuickJob", 0, false));
        gateway.await("settle", r -> r.body().path("id").asLong() == 92);
        assertTrue(gateway.bodies("settle").stream().noneMatch(s -> s.path("id").asLong() == 91), "the first run still holds the job");

        release.countDown();

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 91).body();
        assertEquals(GatewayClient.ACK, settle.path("settlement").asInt());
        assertEquals(LEASE_2, settle.path("leaseId").asText(), "settled with the new lease");

        waitUntil(() -> worker.runningJobs() == 0);
        Thread.sleep(200);
        assertEquals(1, runs.get(), "the body ran once");
        assertEquals(1, gateway.bodies("settle").stream().filter(s -> s.path("id").asLong() == 91).count());
        assertEquals(1, gateway.bodies("status").stream()
                .filter(s -> s.path("occurrenceId").asText().equals(occurrence) && s.path("status").asInt() == JobStatus.COMPLETED.code()).count());
    }

    @Test
    void leaseRequestCarriesTheInstanceId() throws Exception {
        worker = newWorker(options()).job("SdkHttpJob", ctx -> "ok");
        worker.start();

        JsonNode lease = gateway.await("lease", r -> true).body();
        assertEquals(worker.instanceId(), lease.path("instanceId").asText());
    }

    @Test
    void lostLeaseCancelsTheRunWithoutSettlingIt() throws Exception {
        gateway.leaseSeconds = 1;
        CountDownLatch aborted = new CountDownLatch(1);
        worker = newWorker(options()).job("LongJob", ctx -> {
            try {
                Thread.sleep(30_000);
            } finally {
                if (ctx.isAborted()) aborted.countDown();
            }
            return "finished";
        });
        worker.start();

        String occurrence = occurrence(14);
        gateway.lostLeases.add(LEASE);
        gateway.jobs.add(job(101, occurrence, "LongJob", 0, false));

        gateway.await("renew", r -> r.body().path("leases").toString().contains(LEASE));
        assertTrue(aborted.await(5, TimeUnit.SECONDS), "the run is cancelled");
        waitUntil(() -> worker.runningJobs() == 0);
        Thread.sleep(1000);

        assertTrue(gateway.bodies("settle").stream().noneMatch(s -> s.path("id").asLong() == 101), "nothing settles a lost lease");
        assertTrue(gateway.bodies("status").stream().noneMatch(s -> s.path("occurrenceId").asText().equals(occurrence)
                && s.path("status").asInt() != JobStatus.RUNNING.code()), "no final status for a run that lost its lease");
        long renewsWithTheJob = gateway.bodies("renew").stream().filter(r -> r.path("leases").toString().contains("\"id\":101")).count();
        Thread.sleep(800);
        assertEquals(renewsWithTheJob, gateway.bodies("renew").stream().filter(r -> r.path("leases").toString().contains("\"id\":101")).count(),
                "a lost lease is not renewed any more");
    }

    @Test
    void lostLeaseThatWasReplacedMeanwhileDoesNotCancel() throws Exception {
        gateway.leaseSeconds = 1;
        CountDownLatch release = new CountDownLatch(1);
        AtomicInteger runs = new AtomicInteger();
        worker = newWorker(options()).job("LongJob", ctx -> {
            runs.incrementAndGet();
            release.await(30, TimeUnit.SECONDS);
            return ctx.isAborted() ? "aborted" : "finished";
        });
        worker.start();

        String occurrence = occurrence(15);
        // While the renew with the old lease is in flight, the job is handed out again (new lease) and the
        // answer reports the old lease as lost.
        gateway.onRenew = request -> {
            if (!request.path("leases").toString().contains(LEASE)) return List.of();

            gateway.onRenew = r -> List.of();
            gateway.jobs.add(job(111, occurrence, "LongJob", 0, true, LEASE_2));

            try {
                waitUntil(() -> gateway.jobs.isEmpty());
                Thread.sleep(300);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            }

            return List.of(111L);
        };
        gateway.jobs.add(job(111, occurrence, "LongJob", 0, false));

        gateway.await("renew", r -> r.body().path("leases").toString().contains(LEASE_2));
        release.countDown();

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 111).body();
        assertEquals(GatewayClient.ACK, settle.path("settlement").asInt());
        assertEquals(LEASE_2, settle.path("leaseId").asText());
        assertEquals(1, runs.get());
        assertTrue(gateway.bodies("status").stream().anyMatch(s -> s.path("occurrenceId").asText().equals(occurrence)
                && s.path("status").asInt() == JobStatus.COMPLETED.code() && s.path("result").asText().equals("finished")), "not cancelled");
    }

    @Test
    void renewAnswerWithoutLostIsAccepted() throws Exception {
        gateway.leaseSeconds = 1;
        gateway.renewWithoutLost = true;
        worker = newWorker(options()).job("SlowJob", ctx -> {
            Thread.sleep(1200);
            return "ok";
        });
        worker.start();

        gateway.jobs.add(job(121, occurrence(16), "SlowJob", 0, false));
        gateway.await("renew", r -> r.body().path("leases").size() > 0);

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 121).body();
        assertEquals(GatewayClient.ACK, settle.path("settlement").asInt());
    }

    @Test
    void shutdownRequeuesJobsThatDoNotFinish() throws Exception {
        worker = newWorker(options().shutdownTimeout(Duration.ofMillis(300))).job("LongJob", ctx -> {
            Thread.sleep(30_000);
            return "finished";
        });
        worker.start();

        gateway.jobs.add(job(71, occurrence(10), "LongJob", 0, false));
        gateway.await("status", r -> r.body().path("status").asInt() == JobStatus.RUNNING.code());

        worker.close();

        JsonNode settle = gateway.await("settle", r -> r.body().path("id").asLong() == 71).body();
        assertEquals(GatewayClient.REQUEUE, settle.path("settlement").asInt());
        assertTrue(gateway.bodies("heartbeat").stream().anyMatch(h -> h.path("isStopping").asBoolean()));
    }

    @Test
    void noBrokerOrRedisConnectionInHttpMode() throws Exception {
        worker = newWorker(options()).job("SdkHttpJob", ctx -> "ok");
        worker.start();
        gateway.jobs.add(job(81, occurrence(11), "SdkHttpJob", 0, false));
        gateway.await("settle", r -> true);
        worker.close();
        Thread.sleep(200);

        assertEquals(0, sentinels.accepted.get(), "nothing connected to the RabbitMQ, Redis or Kafka addresses");
    }

    @Test
    void refusedKeyFailsStartAtOnce() {
        gateway.registerStatus = 401;
        worker = newWorker(options().startupTimeout(Duration.ofSeconds(20))).job("SdkHttpJob", ctx -> "ok");

        long started = System.nanoTime();
        IllegalStateException error = assertThrows(IllegalStateException.class, worker::start);

        assertTrue(error.getMessage().contains("401"), error.getMessage());
        assertFalse(error.getMessage().contains(API_KEY), "the API key is never in messages");
        assertTrue(System.nanoTime() - started < TimeUnit.SECONDS.toNanos(10));
        worker = null;
    }

    @Test
    void optionsFromEnvironmentAndValidation() {
        WorkerOptions options = WorkerOptions.fromEnv(Map.of(
                "MILVAION_WORKER_ID", "w",
                "MILVAION_TRANSPORT", "HTTP",
                "MILVAION_BASE_URL", "https://api.example.com/milvaion/",
                "MILVAION_API_KEY", "secret-value",
                "MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS", "12",
                "MILVAION_HTTP_LEASE_WAIT_SECONDS", "45")).resolve();

        assertEquals(TransportType.HTTP, options.transport());
        assertEquals("https://api.example.com/milvaion", options.http().baseUrl());
        assertEquals("secret-value", options.http().apiKey());
        assertEquals(Duration.ofSeconds(12), options.http().requestTimeout());
        assertEquals(30, options.http().leaseWaitSeconds(), "the lease wait is at most 30 s");
        assertFalse(options.http().toString().contains("secret-value"));
        assertEquals("https://api.example.com/milvaion/api/v1/worker-gateway/", new GatewayClient(options.http(), "w", "w-1").baseAddress());

        HttpOptions defaults = new HttpOptions().baseUrl("http://localhost:5000").apiKey("k").resolve();
        assertEquals(20, defaults.leaseWaitSeconds());
        assertEquals(Duration.ofSeconds(30), defaults.requestTimeout());
        assertEquals("b", HttpOptions.fromEnv(Map.of("MILVAION_HTTP_API_KEY", "b")).apiKey());

        assertEquals(TransportType.HTTP, TransportType.parse("http"));
        assertThrows(IllegalArgumentException.class, () -> new HttpOptions().baseUrl("ftp://x").apiKey("k").resolve());
        assertThrows(IllegalArgumentException.class, () -> new HttpOptions().baseUrl("localhost:5000").apiKey("k").resolve());
        assertThrows(IllegalArgumentException.class, () -> new HttpOptions().baseUrl("http://localhost:5000").resolve());
        assertThrows(IllegalArgumentException.class, () -> new WorkerOptions().workerId("w").transport(TransportType.HTTP).resolve());

        assertEquals(0, HttpTransport.delaySeconds(Duration.ZERO));
        assertEquals(2, HttpTransport.delaySeconds(Duration.ofMillis(1500)));
        assertEquals(40, HttpTransport.delaySeconds(Duration.ofSeconds(40)));
    }

    // ---------------------------------------------------------------- helpers

    private WorkerOptions options() {
        return new WorkerOptions()
                .workerId(WORKER)
                .transport(TransportType.HTTP)
                .http(new HttpOptions().baseUrl(gateway.url()).apiKey(API_KEY).leaseWait(Duration.ofSeconds(1)).requestTimeout(Duration.ofSeconds(5)))
                .maxParallelJobs(4)
                .shutdownTimeout(Duration.ofSeconds(5))
                .startupTimeout(Duration.ofSeconds(5))
                // Must stay unused in HTTP mode.
                .redisUri("redis://127.0.0.1:" + sentinels.redis.getLocalPort())
                .rabbitMqUri("amqp://guest:guest@127.0.0.1:" + sentinels.rabbit.getLocalPort() + "/")
                .kafka(new KafkaOptions().bootstrapServers("127.0.0.1:" + sentinels.kafka.getLocalPort()));
    }

    private static MilvaionWorker newWorker(WorkerOptions options) {
        return new MilvaionWorker(options);
    }

    static String occurrence(int n) {
        return String.format("0193a6c2-5d1e-7c41-9a3b-%012d", n);
    }

    static ObjectNode job(long id, String occurrenceId, String jobName, int retryCount, boolean redelivered) {
        return job(id, occurrenceId, jobName, retryCount, redelivered, LEASE);
    }

    static ObjectNode job(long id, String occurrenceId, String jobName, int retryCount, boolean redelivered, String leaseId) {
        ObjectNode body = Json.object();
        body.put("id", JOB_ID);
        body.put("displayName", jobName + " display");
        body.put("jobNameInWorker", jobName);
        body.put("jobData", "{}");
        body.put("executeAt", "2026-12-03T10:00:00Z");

        ObjectNode job = Json.object();
        job.put("id", id);
        job.put("leaseId", leaseId);
        job.put("occurrenceId", occurrenceId);
        job.put("retryCount", retryCount);
        job.put("redelivered", redelivered);
        job.put("body", Json.string(body));
        return job;
    }

    static void waitUntil(java.util.function.BooleanSupplier condition) throws InterruptedException {
        long deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(10);

        while (!condition.getAsBoolean()) {
            if (System.nanoTime() > deadline) throw new AssertionError("Condition not met in time");

            Thread.sleep(20);
        }
    }

    /** Listening sockets standing in for RabbitMQ, Redis and Kafka; they count connection attempts. */
    static final class Sentinels implements AutoCloseable {
        final ServerSocket rabbit = new ServerSocket(0, 50, InetAddress.getLoopbackAddress());
        final ServerSocket redis = new ServerSocket(0, 50, InetAddress.getLoopbackAddress());
        final ServerSocket kafka = new ServerSocket(0, 50, InetAddress.getLoopbackAddress());
        final AtomicInteger accepted = new AtomicInteger();

        Sentinels() throws IOException {
            for (ServerSocket socket : List.of(rabbit, redis, kafka)) {
                LogBuffer.daemon(() -> {
                    while (!socket.isClosed()) {
                        try (Socket ignored = socket.accept()) {
                            accepted.incrementAndGet();
                        } catch (IOException e) {
                            return;
                        }
                    }
                }, "sentinel").start();
            }
        }

        @Override
        public void close() throws IOException {
            rabbit.close();
            redis.close();
            kafka.close();
        }
    }

    /** An in-process worker gateway that records every request. */
    static final class FakeGateway implements AutoCloseable {
        record Request(String method, String path, String query, String apiKey, JsonNode body) {
        }

        final HttpServer server;
        final List<Request> requests = new CopyOnWriteArrayList<>();
        final BlockingQueue<ObjectNode> jobs = new LinkedBlockingQueue<>();
        final BlockingQueue<String> cancellations = new LinkedBlockingQueue<>();
        final Queue<Integer> settleStatuses = new ConcurrentLinkedQueue<>();
        volatile int leaseSeconds = 30;
        volatile int registerStatus = 200;
        final Set<String> lostLeases = ConcurrentHashMap.newKeySet();
        volatile Function<JsonNode, List<Long>> onRenew = request -> List.of();
        /** Answers renewals like an API from before lease fencing, without {@code lost}. */
        volatile boolean renewWithoutLost;

        FakeGateway() throws IOException {
            server = HttpServer.create(new InetSocketAddress(InetAddress.getLoopbackAddress(), 0), 0);
            server.setExecutor(Executors.newCachedThreadPool(r -> LogBuffer.daemon(r, "fake-gateway")));
            server.createContext("/api/v1/worker-gateway/", this::handle);
            server.start();
        }

        String url() {
            return "http://127.0.0.1:" + server.getAddress().getPort() + "/";
        }

        private void handle(HttpExchange exchange) throws IOException {
            try (exchange) {
                byte[] bytes = exchange.getRequestBody().readAllBytes();
                String path = exchange.getRequestURI().getPath().substring("/api/v1/worker-gateway/".length());
                JsonNode body = bytes.length == 0 ? Json.object() : Json.parse(bytes);
                requests.add(new Request(exchange.getRequestMethod(), path, exchange.getRequestURI().getQuery(),
                        exchange.getRequestHeaders().getFirst("X-ApiKey"), body));

                int status = 200;
                Object answer;

                switch (path) {
                    case "register" -> {
                        status = registerStatus;
                        answer = status == 200 ? Map.of("accepted", 1) : Map.of("message", "Unauthorized");
                    }
                    case "lease" -> answer = lease(body);
                    case "renew" -> answer = renew(body);
                    case "settle" -> {
                        Integer next = settleStatuses.poll();
                        status = next == null ? 200 : next;
                        answer = status == 200 ? Map.of("accepted", 1) : Map.of("message", "The lease is not held.");
                    }
                    case "cancellations" -> {
                        String id = cancellations.poll(Math.min(1000, body.path("waitSeconds").asInt() * 1000L), TimeUnit.MILLISECONDS);
                        answer = Map.of("occurrenceIds", id == null ? List.of() : List.of(id));
                    }
                    default -> answer = Map.of("accepted", 1);
                }

                byte[] response = Json.bytes(answer);
                exchange.getResponseHeaders().add("Content-Type", "application/json");
                exchange.sendResponseHeaders(status, response.length);

                try (OutputStream out = exchange.getResponseBody()) {
                    out.write(response);
                }
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            } catch (IOException e) {
                // The client went away (a long poll interrupted at shutdown).
            }
        }

        /** Leases listed in {@link #lostLeases} or ids returned by {@link #onRenew} are reported lost; the rest are renewed. */
        private Map<String, Object> renew(JsonNode request) {
            List<Long> lost = new ArrayList<>(onRenew.apply(request));

            for (JsonNode lease : request.path("leases")) {
                if (lostLeases.contains(lease.path("leaseId").asText()) && !lost.contains(lease.path("id").asLong())) lost.add(lease.path("id").asLong());
            }

            int renewed = request.path("leases").size() - lost.size();

            return renewWithoutLost ? Map.of("renewed", renewed) : Map.of("renewed", renewed, "lost", lost);
        }

        private ObjectNode lease(JsonNode request) throws InterruptedException {
            ObjectNode answer = Json.object();
            answer.put("leaseSeconds", leaseSeconds);
            ArrayNode list = answer.putArray("jobs");
            int max = Math.max(1, request.path("maxJobs").asInt(1));
            ObjectNode first = jobs.poll(request.path("waitSeconds").asInt() * 1000L, TimeUnit.MILLISECONDS);

            if (first != null) {
                list.add(first);

                for (ObjectNode next; list.size() < max && (next = jobs.poll()) != null; ) list.add(next);
            }

            return answer;
        }

        List<JsonNode> bodies(String path) {
            List<JsonNode> result = new ArrayList<>();

            for (Request request : requests) {
                if (request.path().equals(path)) result.add(request.body());
            }

            return result;
        }

        Request await(String path, Predicate<Request> match) throws InterruptedException {
            long deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(15);

            while (System.nanoTime() < deadline) {
                for (Request request : requests) {
                    if (request.path().equals(path) && match.test(request)) return request;
                }

                Thread.sleep(20);
            }

            throw new AssertionError("No matching " + path + " request. Seen: " + requests.stream().map(Request::path).toList());
        }

        @Override
        public void close() {
            server.stop(0);
        }
    }
}
