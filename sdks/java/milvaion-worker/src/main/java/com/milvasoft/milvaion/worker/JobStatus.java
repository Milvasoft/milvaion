package com.milvasoft.milvaion.worker;

/** The API's JobOccurrenceStatus, sent as a number. */
public enum JobStatus {
    QUEUED(0),
    RUNNING(1),
    COMPLETED(2),
    FAILED(3),
    CANCELLED(4),
    TIMED_OUT(5),
    UNKNOWN(6),
    SKIPPED(7),
    /** Waiting for a durable sleep or event; not final. The occurrence runs again when it resumes. */
    SUSPENDED(8);

    private final int code;

    JobStatus(int code) {
        this.code = code;
    }

    /** The numeric value the API uses. */
    public int code() {
        return code;
    }
}
