package com.milvasoft.milvaion.worker;

import java.time.Instant;

/**
 * Thrown by a durable call ({@link JobContext#sleep}, {@link JobContext#waitForEvent}) that suspends the occurrence.
 * Let it propagate out of the handler: the worker reports the occurrence as Suspended and frees its slot, and Milvaion
 * runs the job again when the time is up or the event arrives. Catching it does not stop the suspension: every later
 * durable call of the run throws it again, and the run ends as Suspended even if the handler returns.
 *
 * <p>It is not a {@link PermanentJobException} and not a failure.
 */
public final class JobSuspendedException extends RuntimeException {
    private final transient Instant until;

    JobSuspendedException(Instant until, String message) {
        super(message, null, false, false);
        this.until = until;
    }

    /** When the occurrence resumes at the latest. */
    public Instant until() {
        return until;
    }
}
