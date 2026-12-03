package com.milvasoft.milvaion.worker;

import org.junit.jupiter.api.Test;

import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

/** The RabbitMQ worker's check that the scheduler still knows it, against a fake of Redis. */
class RegistrationWatchTest {
    static final String WORKER_KEY = "Milvaion:JobScheduler:workers:java-worker";
    static final String INSTANCE_KEY = "Milvaion:JobScheduler:workers:java-worker:instances:java-worker-abcd1234";

    /** Redis keys that exist; records every question. */
    static final class FakeKeys implements RegistrationWatch.Keys {
        volatile Set<String> existing = Set.of(WORKER_KEY, INSTANCE_KEY);
        volatile boolean down;
        final List<List<String>> asked = new ArrayList<>();
        boolean closed;

        @Override
        public synchronized long exists(String... keys) {
            asked.add(List.of(keys));

            if (down) throw new IllegalStateException("Redis is not reachable");

            return java.util.Arrays.stream(keys).filter(existing::contains).count();
        }

        @Override
        public void close() {
            closed = true;
        }
    }

    final AtomicLong now = new AtomicLong(1_000_000_000L);
    final AtomicInteger registrations = new AtomicInteger();
    final FakeKeys keys = new FakeKeys();

    RegistrationWatch watch(WorkerOptions options) {
        return new RegistrationWatch(options.resolve(), keys, registrations::incrementAndGet, now::get);
    }

    static WorkerOptions options() {
        return new WorkerOptions().workerId("java-worker").instanceId("java-worker-abcd1234").heartbeatInterval(Duration.ofSeconds(30));
    }

    void advance(Duration duration) {
        now.addAndGet(duration.toNanos());
    }

    @Test
    void firstCheckWaitsOneIntervalAndAsksForBothKeys() {
        RegistrationWatch watch = watch(options());

        watch.afterHeartbeat();
        advance(Duration.ofSeconds(29));
        watch.afterHeartbeat();
        assertTrue(keys.asked.isEmpty(), "not before one interval after start");

        advance(Duration.ofSeconds(1));
        watch.afterHeartbeat();
        assertEquals(List.of(List.of(WORKER_KEY, INSTANCE_KEY)), keys.asked);
        assertEquals(0, registrations.get(), "both keys exist: nothing to do");
    }

    @Test
    void registersAgainWhenTheWorkerKeyIsGone() {
        RegistrationWatch watch = watch(options());
        // A heartbeat recreates the instance key, but not the worker key.
        keys.existing = Set.of(INSTANCE_KEY);

        advance(Duration.ofSeconds(30));
        watch.afterHeartbeat();

        assertEquals(1, registrations.get());
    }

    @Test
    void registersAgainWhenTheInstanceKeyIsGone() {
        RegistrationWatch watch = watch(options());
        keys.existing = Set.of(WORKER_KEY);

        advance(Duration.ofSeconds(30));
        watch.afterHeartbeat();

        assertEquals(1, registrations.get());
    }

    @Test
    void checksAtMostOnceAnInterval() {
        RegistrationWatch watch = watch(options());
        keys.existing = Set.of();

        advance(Duration.ofSeconds(30));
        watch.afterHeartbeat();
        advance(Duration.ofSeconds(10));
        watch.afterHeartbeat();
        assertEquals(1, keys.asked.size());
        assertEquals(1, registrations.get());

        advance(Duration.ofSeconds(20));
        watch.afterHeartbeat();
        assertEquals(2, keys.asked.size());
        assertEquals(2, registrations.get());
    }

    @Test
    void intervalIsAtLeastTenSeconds() {
        RegistrationWatch watch = watch(options().heartbeatInterval(Duration.ofSeconds(2)));

        advance(Duration.ofSeconds(9));
        watch.afterHeartbeat();
        assertTrue(keys.asked.isEmpty());

        advance(Duration.ofSeconds(1));
        watch.afterHeartbeat();
        assertEquals(1, keys.asked.size());
    }

    @Test
    void unreachableRedisIsSkippedSilently() {
        RegistrationWatch watch = watch(options());
        keys.down = true;

        advance(Duration.ofSeconds(30));
        watch.afterHeartbeat();

        assertEquals(1, keys.asked.size());
        assertEquals(0, registrations.get(), "not knowing is not the same as being forgotten");
    }

    @Test
    void usesTheConfiguredKeyPrefix() {
        RegistrationWatch watch = watch(options().redisKeyPrefix("Custom:"));

        advance(Duration.ofSeconds(30));
        watch.afterHeartbeat();

        assertEquals(List.of(List.of("Custom:workers:java-worker", "Custom:workers:java-worker:instances:java-worker-abcd1234")), keys.asked);
    }

    @Test
    void closeClosesTheRedisConnection() {
        watch(options()).close();

        assertTrue(keys.closed);
    }

    @Test
    void onlyRabbitMqWorkersWithRedisAreWatched() {
        assertTrue(RegistrationWatch.applies(options().resolve()));
        assertTrue(!RegistrationWatch.applies(options().redisUri(null).resolve()), "Redis disabled");
        assertTrue(!RegistrationWatch.applies(options().transport(TransportType.KAFKA).kafka(new KafkaOptions().bootstrapServers("localhost:9092")).resolve()));
        assertTrue(!RegistrationWatch.applies(options().transport(TransportType.HTTP)
                .http(new HttpOptions().baseUrl("http://localhost:5000").apiKey("k")).resolve()), "HTTP re-registers on a 403 from lease");
    }
}
