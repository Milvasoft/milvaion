package com.milvasoft.milvaion.worker;

import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.node.ArrayNode;
import com.fasterxml.jackson.databind.node.ObjectNode;
import com.milvasoft.milvaion.worker.JobProcessorTest.FakeDelivery;
import com.milvasoft.milvaion.worker.JobProcessorTest.FakePublisher;
import com.milvasoft.milvaion.worker.JobProcessorTest.Published;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.time.Instant;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

/** Durable execution: step, sleep, waitForEvent, replay and the Suspended outcome. Mirrors the .NET DurableExecutionTests. */
class DurableExecutionTest {
    static final int RUNNING = JobStatus.RUNNING.code();
    static final int SUSPENDED = JobStatus.SUSPENDED.code();
    static final int COMPLETED = JobStatus.COMPLETED.code();
    static final int FAILED = JobStatus.FAILED.code();

    /** The .NET tests' OrderJob: a step, a long sleep, an event wait and a second step. */
    static final class OrderJob implements JobHandler {
        final AtomicInteger chargeRuns = new AtomicInteger();
        final AtomicInteger shipRuns = new AtomicInteger();
        volatile Integer charged;
        volatile DurableEvent approval;

        @Override
        public Object handle(JobContext ctx) throws Exception {
            charged = ctx.step("charge", Integer.class, () -> {
                chargeRuns.incrementAndGet();
                return 42;
            });

            ctx.sleep(Duration.ofHours(1));

            approval = ctx.waitForEvent("order.approved", Duration.ofDays(1), "order-1");

            ctx.step("ship", () -> shipRuns.incrementAndGet());

            return "shipped";
        }
    }

    final List<JobProcessor> processors = new ArrayList<>();
    final List<LogBuffer> buffers = new ArrayList<>();

    @AfterEach
    void cleanUp() {
        processors.forEach(JobProcessor::close);
        buffers.forEach(LogBuffer::close);
    }

    /** One worker with one handler, over a fake broker. */
    final class Harness {
        final FakePublisher pub = new FakePublisher();
        final List<Duration> retrySleeps = Collections.synchronizedList(new ArrayList<>());
        final List<Duration> durableSleeps = Collections.synchronizedList(new ArrayList<>());
        final JobProcessor processor;
        final ResolvedJob consumer;

        Harness(JobHandler handler, JobOptions jobOptions) {
            WorkerOptions options = new WorkerOptions().workerId("java-worker").redisUri(null).jobHeartbeatInterval(Duration.ZERO)
                    .instanceId("java-worker-abcd1234").resolve();
            LogBuffer logs = new LogBuffer(batch -> pub.publish("", Protocol.QUEUE_WORKER_LOGS, Json.bytes(batch), true), 50, 5, 10_000);
            buffers.add(logs);

            consumer = jobOptions.resolve("TestJob", handler, options);
            processor = new JobProcessor(options, Map.of("testjob", consumer), pub, logs, new CancellationRegistry());
            processor.sleeper = (duration, latch) -> {
                retrySleeps.add(duration);
                return latch.getCount() == 0;
            };
            processor.durableSleeper = durableSleeps::add;
            processors.add(processor);
        }

        Harness(JobHandler handler) {
            this(handler, new JobOptions());
        }

        Harness run(FakeDelivery delivery) {
            processor.handle(delivery.delivery, consumer);
            return this;
        }

        List<JsonNode> statusBodies() {
            return pub.to(Protocol.QUEUE_STATUS_UPDATES).stream().map(Published::body).toList();
        }

        List<Integer> statuses() {
            return pub.statuses();
        }

        JsonNode last() {
            return pub.lastStatus();
        }

        /** The checkpoints reported at once with a Running status. */
        List<JsonNode> reportedCheckpoints() {
            List<JsonNode> out = new ArrayList<>();
            statusBodies().stream().filter(s -> s.get("status").asInt() == RUNNING && s.has("durable"))
                    .forEach(s -> s.get("durable").get("checkpoints").forEach(out::add));
            return out;
        }
    }

    /** What the API does between runs: keeps the reported checkpoints and sends the job body again with them. */
    static final class Api {
        final Map<Integer, ObjectNode> checkpoints = new TreeMap<>();
        JsonNode job;
        int resume;

        Api absorb(Harness h) {
            for (JsonNode status : h.statusBodies()) {
                JsonNode durable = status.get("durable");

                if (durable == null) continue;

                for (JsonNode cp : durable.get("checkpoints")) {
                    int seq = cp.get("seq").asInt();
                    ObjectNode known = checkpoints.get(seq);

                    if (known == null || (!known.get("done").asBoolean() && cp.get("done").asBoolean())) checkpoints.put(seq, cp.deepCopy());
                }

                if (status.get("status").asInt() == SUSPENDED) job = durable.get("job");
            }

            return this;
        }

        /** The time of the open sleep has come. */
        Api timePasses() {
            checkpoints.values().stream().filter(c -> c.get("kind").asInt() == 1 && !c.get("done").asBoolean())
                    .forEach(c -> c.put("until", Json.time(Instant.now().minusSeconds(1))));
            return this;
        }

        /** An event arrives for the open wait. */
        Api event(String payload) {
            openWait().put("done", true).put("result", payload).put("doneAt", Json.now());
            return this;
        }

        /** The open wait reached its timeout. */
        Api timeout() {
            openWait().put("done", true).put("timedOut", true).put("doneAt", Json.now());
            return this;
        }

        ObjectNode openWait() {
            return checkpoints.values().stream().filter(c -> c.get("kind").asInt() == 2 && !c.get("done").asBoolean()).findFirst().orElseThrow();
        }

        /** The next delivery: the stored job body plus durable, with resume raised by one. */
        FakeDelivery resumeDelivery() {
            resume++;
            ObjectNode body = job.deepCopy();
            ObjectNode durable = body.putObject("durable");
            durable.put("version", 1);
            durable.put("resume", resume);
            ArrayNode list = durable.putArray("checkpoints");
            checkpoints.values().forEach(list::add);

            return delivery(body);
        }
    }

    static FakeDelivery delivery(JsonNode body) {
        Map<String, Object> fields = Json.MAPPER.convertValue(body, new TypeReference<Map<String, Object>>() { });
        return new FakeDelivery(fields, Map.of(), false);
    }

    static FakeDelivery deliveryWithDurable(String durableJson) throws Exception {
        ObjectNode body = Json.object();
        body.set("durable", Json.MAPPER.readTree(durableJson));
        return delivery(body);
    }

    static void assertAllResume(Harness h, int resume) {
        List<JsonNode> statuses = h.statusBodies();
        assertFalse(statuses.isEmpty());
        statuses.forEach(s -> assertEquals(resume, s.get("resume").asInt(-1), "resume of " + s));
    }

    static void assertPermanentFailure(Harness h, FakeDelivery d, String... fragments) {
        assertEquals(List.of("ack"), d.settled);
        assertEquals(FAILED, h.last().get("status").asInt());
        String exception = h.last().get("exception").asText();
        assertTrue(exception.startsWith("[PERMANENT FAILURE] "), exception);
        for (String fragment : fragments) assertTrue(exception.contains(fragment), "'" + fragment + "' in " + exception);
        assertEquals(1, h.pub.deadLettered().size());
        assertEquals(0, h.pub.deadLettered().get(0).headers().get("MaxRetries"));
        assertTrue(h.retrySleeps.isEmpty(), "no retry");
    }

    // -- First run, resume, events ------------------------------------------------------------------------------------

    @Test
    void firstRunRunsTheStepOnceAndSuspendsAtALongSleep() {
        OrderJob job = new OrderJob();
        FakeDelivery d = new FakeDelivery();
        Harness h = new Harness(job).run(d);

        assertEquals(1, job.chargeRuns.get());
        assertEquals(List.of("ack"), d.settled);
        assertEquals(List.of(RUNNING, RUNNING, SUSPENDED), h.statuses());
        assertTrue(h.pub.deadLettered().isEmpty(), "no DLQ");
        assertTrue(h.pub.to(h.consumer.queue()).isEmpty(), "no retry");
        assertTrue(h.retrySleeps.isEmpty());

        // The finished step is reported at once.
        List<JsonNode> reported = h.reportedCheckpoints();
        assertEquals(1, reported.size());
        assertEquals("charge", reported.get(0).get("name").asText());
        assertEquals("42", reported.get(0).get("result").asText());

        JsonNode durable = h.last().get("durable");
        assertEquals(1, durable.get("version").asInt());
        Instant until = Instant.parse(durable.get("suspendUntil").asText());
        assertTrue(Math.abs(Duration.between(Instant.now().plus(Duration.ofHours(1)), until).toSeconds()) < 60, until.toString());
        assertFalse(durable.has("waitSeq"));

        JsonNode checkpoints = durable.get("checkpoints");
        assertEquals(2, checkpoints.size());
        JsonNode step = checkpoints.get(0);
        assertEquals(0, step.get("seq").asInt());
        assertEquals(0, step.get("kind").asInt());
        assertEquals("charge", step.get("name").asText());
        assertEquals("42", step.get("result").asText());
        assertTrue(step.get("done").asBoolean());
        assertTrue(step.get("createdAt").isTextual());
        JsonNode sleep = checkpoints.get(1);
        assertEquals(1, sleep.get("seq").asInt());
        assertEquals(1, sleep.get("kind").asInt());
        assertEquals("sleep", sleep.get("name").asText());
        assertFalse(sleep.get("done").asBoolean());
        assertFalse(sleep.has("result"));
        assertEquals(durable.get("suspendUntil").asText(), sleep.get("until").asText());

        JsonNode sentBack = durable.get("job");
        assertEquals(JobProcessorTest.JOB_ID, sentBack.get("id").asText());
        assertEquals("TestJob", sentBack.get("jobNameInWorker").asText());
        assertFalse(sentBack.has("durable"));

        assertTrue(h.pub.logs().stream().anyMatch(l -> l.get("message").asText().startsWith("Suspended: sleeping until ")));
        assertAllResume(h, 0);
    }

    @Test
    void resumeReplaysFinishedStepsAndSuspendsAtTheEventWait() {
        OrderJob job = new OrderJob();
        Api api = new Api().absorb(new Harness(job).run(new FakeDelivery()));

        FakeDelivery d = api.timePasses().resumeDelivery();
        Harness h = new Harness(job).run(d);

        assertEquals(1, job.chargeRuns.get(), "the step's result is replayed, not run again");
        assertEquals(42, job.charged);
        assertEquals(List.of("ack"), d.settled);
        assertEquals(SUSPENDED, h.last().get("status").asInt());
        assertAllResume(h, 1);

        // The sleep that ended is reported done at once.
        List<JsonNode> reported = h.reportedCheckpoints();
        assertEquals(1, reported.size());
        assertEquals(1, reported.get(0).get("kind").asInt());
        assertTrue(reported.get(0).get("done").asBoolean());

        JsonNode durable = h.last().get("durable");
        assertEquals(2, durable.get("waitSeq").asInt());
        JsonNode wait = null;
        for (JsonNode cp : durable.get("checkpoints")) if (cp.get("kind").asInt() == 2) wait = cp;
        assertNotNull(wait);
        assertEquals("order.approved", wait.get("name").asText());
        assertEquals("order-1", wait.get("correlation").asText());
        assertFalse(wait.get("done").asBoolean());
        assertEquals(durable.get("suspendUntil").asText(), wait.get("until").asText());
        assertFalse(durable.get("job").has("durable"), "the job body is sent back without the old durable state");
        assertTrue(h.pub.logs().stream().anyMatch(l -> l.get("message").asText().startsWith("Suspended: waiting for event 'order.approved' until ")));
    }

    @Test
    void eventResumesWithItsPayloadAndFinishesTheJob() {
        OrderJob job = new OrderJob();
        Api api = new Api().absorb(new Harness(job).run(new FakeDelivery()));
        api.absorb(new Harness(job).run(api.timePasses().resumeDelivery()));

        FakeDelivery d = api.event("{\"approvedBy\":\"ayse\"}").resumeDelivery();
        Harness h = new Harness(job).run(d);

        assertEquals(COMPLETED, h.last().get("status").asInt());
        assertEquals("shipped", h.last().get("result").asText());
        assertEquals(List.of("ack"), d.settled);
        assertTrue(job.approval.received());
        assertEquals("ayse", job.approval.payload(new TypeReference<Map<String, String>>() { }).get("approvedBy"));
        assertEquals(1, job.chargeRuns.get());
        assertEquals(1, job.shipRuns.get());
        assertAllResume(h, 2);
    }

    @Test
    void timedOutWaitResumesWithoutTheEvent() {
        OrderJob job = new OrderJob();
        Api api = new Api().absorb(new Harness(job).run(new FakeDelivery()));
        api.absorb(new Harness(job).run(api.timePasses().resumeDelivery()));

        Harness h = new Harness(job).run(api.timeout().resumeDelivery());

        assertEquals(COMPLETED, h.last().get("status").asInt());
        assertFalse(job.approval.received());
        assertNull(job.approval.payload());
        assertEquals(1, job.shipRuns.get());
    }

    @Test
    void aDeadlineTheApiHasNotClosedTimesOutInTheWorker() throws Exception {
        OrderJob job = new OrderJob();
        String past = Json.time(Instant.now().minusSeconds(1));
        FakeDelivery d = deliveryWithDurable("{\"version\":1,\"resume\":2,\"checkpoints\":["
                + "{\"seq\":0,\"kind\":0,\"name\":\"charge\",\"result\":\"42\",\"done\":true},"
                + "{\"seq\":1,\"kind\":1,\"name\":\"sleep\",\"until\":\"" + Json.time(Instant.now().minusSeconds(7200)) + "\",\"done\":true},"
                + "{\"seq\":2,\"kind\":2,\"name\":\"order.approved\",\"correlation\":\"order-1\",\"until\":\"" + past + "\",\"done\":false}]}");

        Harness h = new Harness(job).run(d);

        assertEquals(COMPLETED, h.last().get("status").asInt());
        assertFalse(job.approval.received());
        JsonNode timedOut = h.reportedCheckpoints().stream().filter(c -> c.get("seq").asInt() == 2).findFirst().orElseThrow();
        assertTrue(timedOut.get("done").asBoolean());
        assertTrue(timedOut.get("timedOut").asBoolean());
        assertAllResume(h, 2);
    }

    @Test
    void crashAfterAStepDoesNotRunTheStepAgain() throws Exception {
        // The worker died after it reported the charge step; the occurrence is sent again with that checkpoint.
        OrderJob job = new OrderJob();
        FakeDelivery d = deliveryWithDurable("{\"version\":1,\"resume\":1,\"checkpoints\":[{\"seq\":0,\"kind\":0,\"name\":\"charge\",\"result\":\"7\",\"done\":true}]}");

        Harness h = new Harness(job).run(d);

        assertEquals(0, job.chargeRuns.get());
        assertEquals(7, job.charged);
        assertEquals(SUSPENDED, h.last().get("status").asInt());
        assertTrue(h.reportedCheckpoints().isEmpty(), "a replayed step is not reported again");
    }

    @Test
    void duplicateDeliveryOfTheSameResumeReplaysTheSameWay() {
        OrderJob job = new OrderJob();
        Api api = new Api().absorb(new Harness(job).run(new FakeDelivery()));
        api.timePasses();
        api.resume = 0;
        JsonNode a = new Harness(job).run(api.resumeDelivery()).last();
        api.resume = 0;
        JsonNode b = new Harness(job).run(api.resumeDelivery()).last();

        assertEquals(a.get("durable").get("waitSeq").asInt(), b.get("durable").get("waitSeq").asInt());
        assertEquals(1, job.chargeRuns.get());
    }

    @Test
    void propertyNamesOfTheDurableStateAreCaseInsensitive() throws Exception {
        OrderJob job = new OrderJob();
        FakeDelivery d = deliveryWithDurable("{\"Version\":1,\"Resume\":3,\"Checkpoints\":[{\"Seq\":0,\"Kind\":0,\"Name\":\"charge\",\"Result\":\"5\",\"Done\":true}]}");
        // Rename the property itself: the body says "Durable".
        ObjectNode body = (ObjectNode) Json.parse(d.delivery.body());
        body.set("Durable", body.remove("durable"));

        Harness h = new Harness(job).run(delivery(body));

        assertEquals(0, job.chargeRuns.get());
        assertEquals(5, job.charged);
        assertAllResume(h, 3);
        assertFalse(h.last().get("durable").get("job").has("Durable"));
    }

    // -- Failures -----------------------------------------------------------------------------------------------------

    @Test
    void changedCodeFailsPermanentlyWithAClearError() throws Exception {
        OrderJob job = new OrderJob();
        FakeDelivery d = deliveryWithDurable("{\"version\":1,\"resume\":1,\"checkpoints\":[{\"seq\":0,\"kind\":0,\"name\":\"reserve\",\"result\":\"1\",\"done\":true}]}");

        Harness h = new Harness(job).run(d);

        assertPermanentFailure(h, d, "NonDeterministicReplayException",
                "Durable replay does not match at position 0: the code called step 'charge', but the occurrence recorded step 'reserve' there.");
        assertEquals(0, job.chargeRuns.get());
        assertAllResume(h, 1);
    }

    @Test
    void aRecordedResultOfAnotherTypeFailsPermanently() throws Exception {
        FakeDelivery d = deliveryWithDurable("{\"version\":1,\"resume\":1,\"checkpoints\":[{\"seq\":0,\"kind\":0,\"name\":\"charge\",\"result\":\"\\\"not a number\\\"\",\"done\":true}]}");

        Harness h = new Harness(new OrderJob()).run(d);

        assertPermanentFailure(h, d, "The recorded result of step 'charge' (position 0) cannot be read as Integer");
    }

    @Test
    void aNewerProtocolFailsPermanently() throws Exception {
        OrderJob job = new OrderJob();
        FakeDelivery d = deliveryWithDurable("{\"version\":2,\"resume\":1,\"checkpoints\":[]}");

        Harness h = new Harness(job).run(d);

        assertPermanentFailure(h, d, "durable protocol version 2", "Upgrade the worker SDK.");
        assertEquals(0, job.chargeRuns.get(), "the handler does not run");
        assertAllResume(h, 1);
    }

    @Test
    void aStepResultOverTheLimitFailsPermanently() {
        FakeDelivery d = new FakeDelivery();
        Harness h = new Harness(ctx -> ctx.step("big", String.class, () -> "x".repeat(DurableCheckpoint.MAX_RESULT_LENGTH))).run(d);

        assertPermanentFailure(h, d, "The result of step 'big' is 262146 characters as JSON; a step may record at most 262144.");
    }

    @Test
    void atMostAThousandDurableCalls() {
        AtomicInteger runs = new AtomicInteger();
        FakeDelivery d = new FakeDelivery();
        Harness h = new Harness(ctx -> {
            for (int i = 0; i <= DurableCheckpoint.MAX_CHECKPOINTS; i++) ctx.step("s" + i, () -> runs.incrementAndGet());
            return null;
        }).run(d);

        assertEquals(1000, runs.get());
        assertPermanentFailure(h, d, "An occurrence may make at most 1000 durable calls.");
    }

    @Test
    void parallelDurableCallsAreRefused() {
        FakeDelivery d = new FakeDelivery();
        Harness h = new Harness(ctx -> {
            CountDownLatch entered = new CountDownLatch(1);
            CountDownLatch release = new CountDownLatch(1);
            Thread first = new Thread(() -> {
                try {
                    ctx.step("a", Integer.class, () -> {
                        entered.countDown();
                        release.await();
                        return 1;
                    });
                } catch (Exception ignored) {
                    // The test looks at the second call
                }
            });
            first.start();
            entered.await();

            try {
                return ctx.step("b", Integer.class, () -> 2);
            } finally {
                release.countDown();
                first.join();
            }
        }, new JobOptions().maxRetries(0)).run(d);

        assertEquals(FAILED, h.last().get("status").asInt());
        assertTrue(h.last().get("exception").asText().contains("Durable calls must not run in parallel"), h.last().get("exception").asText());
    }

    // -- Suspension -----------------------------------------------------------------------------------------------------

    @Test
    void aSwallowedSuspensionStillSuspends() {
        AtomicInteger laterStepRuns = new AtomicInteger();
        AtomicReference<Throwable> laterCall = new AtomicReference<>();
        FakeDelivery d = new FakeDelivery();
        Harness h = new Harness(ctx -> {
            try {
                ctx.sleep(Duration.ofMinutes(5));
            } catch (Exception swallowed) {
                // Wrong, but common.
            }

            try {
                ctx.step("after", () -> laterStepRuns.incrementAndGet());
            } catch (Exception e) {
                laterCall.set(e);
            }

            return "pretends to be done";
        }).run(d);

        assertEquals(List.of("ack"), d.settled);
        assertEquals(SUSPENDED, h.last().get("status").asInt());
        assertTrue(h.last().get("durable").get("suspendUntil").isTextual());
        assertEquals(0, laterStepRuns.get());
        assertTrue(laterCall.get() instanceof JobSuspendedException, String.valueOf(laterCall.get()));
        assertTrue(h.pub.deadLettered().isEmpty());
    }

    @Test
    void aShortSleepWaitsInTheWorker() {
        FakeDelivery d = new FakeDelivery();
        Harness h = new Harness(ctx -> {
            ctx.sleep(Duration.ofMillis(20));
            return null;
        }).run(d);

        assertEquals(List.of(Duration.ofMillis(20)), h.durableSleeps);
        assertEquals(List.of(RUNNING, RUNNING, COMPLETED), h.statuses());
        JsonNode sleep = h.reportedCheckpoints().get(0);
        assertEquals(1, sleep.get("kind").asInt());
        assertTrue(sleep.get("done").asBoolean());
        assertEquals(List.of("ack"), d.settled);
    }

    @Test
    void tenSecondsIsStillAnInlineSleep() {
        Harness h = new Harness(ctx -> {
            ctx.sleep(Duration.ofSeconds(10));
            return null;
        }).run(new FakeDelivery());

        assertEquals(List.of(Duration.ofSeconds(10)), h.durableSleeps);
        assertEquals(COMPLETED, h.last().get("status").asInt());
    }

    @Test
    void aJobWithoutDurableCallsReportsResumeZero() {
        Harness h = new Harness(ctx -> "ok").run(new FakeDelivery());

        assertEquals(List.of(RUNNING, COMPLETED), h.statuses());
        assertAllResume(h, 0);
        assertFalse(h.last().has("durable"));
    }

    // -- Pieces ---------------------------------------------------------------------------------------------------------

    @Test
    void theJobBodySentBackLeavesOutTheOldDurableState() {
        byte[] body = "{\"id\":\"0193b7a4-0000-7000-8000-000000000001\",\"jobNameInWorker\":\"OrderJob\",\"Durable\":{\"resume\":1,\"checkpoints\":[]},\"jobData\":\"{}\"}"
                .getBytes(StandardCharsets.UTF_8);

        JsonNode job = JobProcessor.durableJobBody(body);

        assertEquals("OrderJob", job.get("jobNameInWorker").asText());
        assertEquals("{}", job.get("jobData").asText());
        assertFalse(job.has("Durable"));
        assertFalse(job.has("durable"));
    }

    @Test
    void theRuntimeReportsAFinishedStepRightAway() throws Exception {
        List<DurableCheckpoint> published = new ArrayList<>();
        DurableRuntime runtime = new DurableRuntime(null, published::add);

        String result = runtime.step("a", () -> "x", json -> Json.MAPPER.readValue(json, String.class), "String");

        assertEquals("x", result);
        assertEquals(1, published.size());
        assertEquals("a", published.get(0).name);
        assertEquals("\"x\"", published.get(0).result);
        assertTrue(published.get(0).done);
    }

    @Test
    void aWaitIsNotReportedBeforeTheSuspension() {
        List<DurableCheckpoint> published = new ArrayList<>();
        DurableRuntime runtime = new DurableRuntime(null, published::add);

        JobSuspendedException suspended = assertThrows(JobSuspendedException.class, () -> runtime.waitForEvent("e", Duration.ofMinutes(1), null));

        assertTrue(published.isEmpty());
        assertEquals(0, runtime.suspension().waitSeq());
        assertEquals(runtime.suspension().until(), suspended.until());
        assertEquals(1, runtime.recorded().size());
    }

    @Test
    void namesAndArgumentsAreChecked() {
        DurableRuntime runtime = new DurableRuntime(null, null);

        assertThrows(IllegalArgumentException.class, () -> runtime.step(" ", () -> 1, json -> 1, "int"));
        assertThrows(IllegalArgumentException.class, () -> runtime.step("x".repeat(101), () -> 1, json -> 1, "int"));
        assertThrows(IllegalArgumentException.class, () -> runtime.sleep(Duration.ofSeconds(-1)));
        assertThrows(IllegalArgumentException.class, () -> runtime.waitForEvent("e", Duration.ZERO, null));
        assertThrows(IllegalArgumentException.class, () -> runtime.waitForEvent("e", Duration.ofMinutes(1), "c".repeat(201)));
    }

    @Test
    void aContextWithoutARuntimeDoesNotSupportDurableCalls() {
        JobContext context = new JobContext(JobProcessorTest.OCCURRENCE_ID, Json.object(), 0, "i", new Abort(), log -> { });

        assertThrows(UnsupportedOperationException.class, () -> context.sleep(Duration.ofSeconds(1)));
        assertEquals(0, context.resume());
    }

    @Test
    void jobSuspendedExceptionIsNotAPermanentFailure() {
        assertFalse(PermanentJobException.class.isAssignableFrom(JobSuspendedException.class));
        assertTrue(PermanentJobException.class.isAssignableFrom(NonDeterministicReplayException.class));
        assertEquals(8, JobStatus.SUSPENDED.code());
    }
}
