package com.milvasoft.milvaion.worker;

import java.time.Duration;
import java.time.Instant;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.Callable;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.Consumer;
import java.util.function.Supplier;

/**
 * The durable calls of one run of an occurrence: replays what earlier runs recorded, records what this run does, and
 * suspends the occurrence when it has to wait.
 *
 * <p>Durable calls are numbered in the order the code makes them. On a replay the call at a position must be the same
 * kind and name as the one recorded there, or the run fails with {@link NonDeterministicReplayException}.
 */
final class DurableRuntime {
    /** Reads a recorded step result as the type the code expects. */
    interface Reader<T> {
        T read(String json) throws Exception;
    }

    interface Sleeper {
        void sleep(Duration duration) throws InterruptedException;
    }

    /** When the run has to wait: when to resume at the latest, and the position of the event wait, if it is one. */
    record Suspension(Instant until, Integer waitSeq) {
    }

    private final Map<Integer, DurableCheckpoint> history = new HashMap<>();
    private final List<DurableCheckpoint> recorded = new ArrayList<>();
    private final Consumer<DurableCheckpoint> publish;
    private final Supplier<Instant> clock;
    private final Sleeper sleeper;
    private final AtomicBoolean busy = new AtomicBoolean();
    private final int resume;
    private int next;
    private volatile Suspension suspension;

    /**
     * @param state   what earlier runs recorded; null for the first run
     * @param publish reports a finished checkpoint to the API right away, so a crash does not lose it; may be null
     * @param clock   the current time; for tests
     * @param sleeper waits out a short sleep; for tests
     */
    DurableRuntime(DurableCheckpoint.State state, Consumer<DurableCheckpoint> publish, Supplier<Instant> clock, Sleeper sleeper) {
        if (state != null && state.version() > DurableCheckpoint.VERSION)
            throw new PermanentJobException("The occurrence was suspended with durable protocol version " + state.version()
                    + ", and this worker speaks version " + DurableCheckpoint.VERSION + ". Upgrade the worker SDK.");

        if (state != null) for (DurableCheckpoint checkpoint : state.checkpoints()) history.put(checkpoint.seq, checkpoint);

        this.resume = state == null ? 0 : state.resume();
        this.publish = publish;
        this.clock = clock == null ? Instant::now : clock;
        this.sleeper = sleeper == null ? duration -> Thread.sleep(duration.toMillis()) : sleeper;
    }

    DurableRuntime(DurableCheckpoint.State state, Consumer<DurableCheckpoint> publish) {
        this(state, publish, null, null);
    }

    /** How often the occurrence was resumed before this run: 0 for the first run. */
    int resume() {
        return resume;
    }

    /** Set once the code has to wait. */
    Suspension suspension() {
        return suspension;
    }

    /** The checkpoints this run recorded or finished, in order. */
    synchronized List<DurableCheckpoint> recorded() {
        return List.copyOf(recorded);
    }

    <T> T step(String name, Callable<T> action, Reader<T> reader, String typeName) throws Exception {
        if (action == null) throw new IllegalArgumentException("A durable step needs a function.");

        validateName(name, "step");
        enter();

        try {
            int seq = next;
            DurableCheckpoint recorded = history.get(seq);

            if (recorded != null) match(recorded, DurableCheckpoint.STEP, name, seq);

            if (recorded != null && recorded.done) {
                next++;

                try {
                    return recorded.result == null || recorded.result.isEmpty() ? null : reader.read(recorded.result);
                } catch (Exception e) {
                    throw new NonDeterministicReplayException("The recorded result of step '" + name + "' (position " + seq + ") cannot be read as "
                            + typeName + ": " + e.getMessage());
                }
            }

            checkRoom(seq);

            Instant startedAt = clock.get();
            T result = action.call();
            String json = Json.MAPPER.writeValueAsString(result);

            if (json.length() > DurableCheckpoint.MAX_RESULT_LENGTH)
                throw new PermanentJobException("The result of step '" + name + "' is " + json.length() + " characters as JSON; a step may record at most "
                        + DurableCheckpoint.MAX_RESULT_LENGTH + ". Store large data elsewhere (files, the key/value store) and return a reference.");

            DurableCheckpoint checkpoint = new DurableCheckpoint(seq, DurableCheckpoint.STEP, name, startedAt);
            checkpoint.result = json;
            checkpoint.done = true;
            checkpoint.doneAt = clock.get();

            next++;
            record(checkpoint, true);

            return result;
        } finally {
            busy.set(false);
        }
    }

    void sleep(Duration duration) throws InterruptedException {
        if (duration == null || duration.isNegative()) throw new IllegalArgumentException("A sleep cannot be negative.");

        enter();

        try {
            int seq = next;
            Instant now = clock.get();
            DurableCheckpoint recorded = history.get(seq);

            if (recorded != null) {
                match(recorded, DurableCheckpoint.SLEEP, "sleep", seq);

                if (recorded.done || recorded.until == null || !recorded.until.isAfter(now)) {
                    next++;

                    if (!recorded.done) record(recorded.finished(now), true);

                    return;
                }

                // Sent again before the timer was due, for example after a crash: wait for the rest of it.
                suspend(recorded.until, null, "Sleeping until " + Json.time(recorded.until) + ".");
            }

            checkRoom(seq);

            Instant until = now.plus(duration);

            if (duration.compareTo(DurableCheckpoint.INLINE_SLEEP_LIMIT) <= 0) {
                sleeper.sleep(duration);

                DurableCheckpoint checkpoint = new DurableCheckpoint(seq, DurableCheckpoint.SLEEP, "sleep", now);
                checkpoint.until = until;
                checkpoint.done = true;
                checkpoint.doneAt = clock.get();

                next++;
                record(checkpoint, true);

                return;
            }

            DurableCheckpoint checkpoint = new DurableCheckpoint(seq, DurableCheckpoint.SLEEP, "sleep", now);
            checkpoint.until = until;
            record(checkpoint, false);

            suspend(until, null, "Sleeping until " + Json.time(until) + ".");
        } finally {
            busy.set(false);
        }
    }

    DurableEvent waitForEvent(String eventName, Duration timeout, String correlation) {
        validateName(eventName, "event");

        if (timeout == null || timeout.isZero() || timeout.isNegative()) throw new IllegalArgumentException("The timeout must be positive.");

        if (correlation != null && correlation.length() > 200) throw new IllegalArgumentException("A correlation is at most 200 characters.");

        enter();

        try {
            int seq = next;
            Instant now = clock.get();
            DurableCheckpoint recorded = history.get(seq);

            if (recorded != null) {
                match(recorded, DurableCheckpoint.EVENT, eventName, seq);

                if (recorded.done) {
                    next++;

                    return new DurableEvent(eventName, !recorded.timedOut, recorded.timedOut ? null : recorded.result);
                }

                if (recorded.until == null || !recorded.until.isAfter(now)) {
                    next++;

                    DurableCheckpoint timedOut = recorded.finished(now);
                    timedOut.timedOut = true;
                    timedOut.result = null;
                    record(timedOut, true);

                    return new DurableEvent(eventName, false, null);
                }

                suspend(recorded.until, seq, "Waiting for event '" + eventName + "' until " + Json.time(recorded.until) + ".");
            }

            checkRoom(seq);

            Instant until = now.plus(timeout);
            DurableCheckpoint checkpoint = new DurableCheckpoint(seq, DurableCheckpoint.EVENT, eventName, now);
            checkpoint.correlation = correlation;
            checkpoint.until = until;
            record(checkpoint, false);

            suspend(until, seq, "Waiting for event '" + eventName + "' until " + Json.time(until) + ".");

            return null;
        } finally {
            busy.set(false);
        }
    }

    private void record(DurableCheckpoint checkpoint, boolean report) {
        synchronized (this) {
            history.put(checkpoint.seq, checkpoint);
            recorded.add(checkpoint);
        }

        if (report && publish != null) publish.accept(checkpoint);
    }

    private void suspend(Instant until, Integer waitSeq, String reason) {
        suspension = new Suspension(until, waitSeq);

        throw new JobSuspendedException(until, reason);
    }

    /**
     * Durable calls run one at a time, and none after the run suspended: code that swallowed the suspension is told
     * again.
     */
    private void enter() {
        Suspension current = suspension;

        if (current != null)
            throw new JobSuspendedException(current.until(), "The occurrence is suspended; durable calls are not possible until it is resumed.");

        if (!busy.compareAndSet(false, true))
            throw new IllegalStateException("Durable calls must not run in parallel: finish each one before the next, so every replay makes them in the same order.");
    }

    private static void checkRoom(int seq) {
        if (seq >= DurableCheckpoint.MAX_CHECKPOINTS)
            throw new PermanentJobException("An occurrence may make at most " + DurableCheckpoint.MAX_CHECKPOINTS
                    + " durable calls. Split the work into several jobs or workflow steps.");
    }

    private static void validateName(String name, String what) {
        if (name == null || name.isBlank()) throw new IllegalArgumentException("A durable " + what + " needs a name.");

        if (name.length() > 100) throw new IllegalArgumentException("A durable " + what + " name is at most 100 characters.");
    }

    private static void match(DurableCheckpoint recorded, int kind, String name, int seq) {
        if (recorded.kind == kind && name.equals(recorded.name)) return;

        throw new NonDeterministicReplayException("Durable replay does not match at position " + seq + ": the code called "
                + DurableCheckpoint.describe(kind, name) + ", but the occurrence recorded " + DurableCheckpoint.describe(recorded.kind, recorded.name) + " there. "
                + "The code between durable calls must take the same path on every replay: read the clock, random numbers and outside data inside a step, "
                + "and do not reorder, rename or remove steps of occurrences that are still suspended.");
    }
}
