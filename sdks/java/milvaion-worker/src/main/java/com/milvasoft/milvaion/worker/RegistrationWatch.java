package com.milvasoft.milvaion.worker;

import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import redis.clients.jedis.Jedis;

import java.net.URI;
import java.time.Duration;
import java.util.function.LongSupplier;

/**
 * Registers a RabbitMQ worker again when the scheduler has forgotten it.
 *
 * <p>Over RabbitMQ a heartbeat gets no answer, and the API drops heartbeats of instances it does not know. An instance
 * is forgotten when Redis loses its data, or when the API removes it after its heartbeats stopped for a while (a long
 * broker outage). It then never came back by itself: its jobs were skipped as having no worker until it was restarted.
 * So after its heartbeats, at most once an interval, the worker checks the keys the API's worker store writes and
 * registers again when one is gone. Both keys are checked: a heartbeat recreates the instance key, but not the worker
 * key with the job types and limits, which only a registration carries.
 *
 * <p>The HTTP transport does not need this (it registers again on a 403 from lease), and neither does Kafka.
 */
final class RegistrationWatch implements AutoCloseable {
    private static final Logger LOG = LoggerFactory.getLogger(RegistrationWatch.class);
    private static final Duration MINIMUM_INTERVAL = Duration.ofSeconds(10);

    /** Asks Redis which keys exist. */
    interface Keys extends AutoCloseable {
        /** How many of the given keys exist. Throws when Redis cannot be asked. */
        long exists(String... keys) throws Exception;

        @Override
        void close();
    }

    private final String workerKey;
    private final String instanceKey;
    private final String instanceId;
    private final Keys keys;
    private final Runnable register;
    private final LongSupplier nanoTime;
    private final long intervalNanos;
    private long lastCheck;

    RegistrationWatch(WorkerOptions options, Keys keys, Runnable register) {
        this(options, keys, register, System::nanoTime);
    }

    RegistrationWatch(WorkerOptions options, Keys keys, Runnable register, LongSupplier nanoTime) {
        this.workerKey = options.redisKeyPrefix() + "workers:" + options.workerId();
        this.instanceKey = workerKey + ":instances:" + options.instanceId();
        this.instanceId = options.instanceId();
        this.keys = keys;
        this.register = register;
        this.nanoTime = nanoTime;
        Duration heartbeat = options.heartbeatInterval();
        this.intervalNanos = (heartbeat.compareTo(MINIMUM_INTERVAL) > 0 ? heartbeat : MINIMUM_INTERVAL).toNanos();
        // The first check waits one interval, so the API has processed the registration sent at startup.
        this.lastCheck = nanoTime.getAsLong();
    }

    /** Whether the worker needs this: RabbitMQ with Redis configured. */
    static boolean applies(WorkerOptions options) {
        return options.transport() == TransportType.RABBITMQ && options.redisUri() != null;
    }

    /** Called after the periodic heartbeat, on the heartbeat thread. */
    void afterHeartbeat() {
        long now = nanoTime.getAsLong();

        if (now - lastCheck < intervalNanos) return;

        lastCheck = now;

        long found;

        try {
            found = keys.exists(workerKey, instanceKey);
        } catch (Exception e) {
            // Redis is not reachable: whether the scheduler knows the worker cannot be told, so nothing is done.
            LOG.debug("Could not check whether the scheduler still knows worker instance {}: {}", instanceId, e.getMessage());
            return;
        }

        if (found >= 2) return;

        LOG.warn("The scheduler does not know worker instance {} any more. Registering again.", instanceId);

        register.run();
    }

    @Override
    public void close() {
        keys.close();
    }

    /**
     * Keys read over a regular Redis connection of its own, created on first use: the cancellation listener's
     * connection is a pub/sub subscriber and cannot run EXISTS.
     */
    static Keys redis(String uri) {
        return new RedisKeys(URI.create(uri));
    }

    private static final class RedisKeys implements Keys {
        private final URI uri;
        private Jedis jedis;
        private boolean closed;

        RedisKeys(URI uri) {
            this.uri = uri;
        }

        @Override
        public synchronized long exists(String... keys) {
            if (closed) throw new IllegalStateException("The worker is stopping.");

            try {
                if (jedis == null) jedis = new Jedis(uri);

                return jedis.exists(keys);
            } catch (RuntimeException e) {
                // A broken connection is opened again on the next check.
                disconnect();
                throw e;
            }
        }

        @Override
        public synchronized void close() {
            closed = true;
            disconnect();
        }

        private void disconnect() {
            if (jedis == null) return;

            try {
                jedis.close();
            } catch (RuntimeException e) {
                // Already disconnected
            }

            jedis = null;
        }
    }
}
