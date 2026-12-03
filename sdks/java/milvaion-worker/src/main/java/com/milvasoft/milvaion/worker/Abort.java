package com.milvasoft.milvaion.worker;

import java.util.ArrayList;
import java.util.List;

/** Abort state of one execution. */
final class Abort {
    private JobAbortedException.Reason reason;
    private String message = "";
    private final List<Runnable> listeners = new ArrayList<>();
    private volatile boolean leaseLost;

    synchronized JobAbortedException.Reason reason() {
        return reason;
    }

    /**
     * True when the job was cancelled because another instance took over its lease (HTTP transport). The job then
     * reports nothing more: the API refuses the old holder's status updates and settles.
     */
    boolean leaseLost() {
        return leaseLost;
    }

    /** Cancels the job because its lease was lost. Returns false if the job was already aborted. */
    boolean loseLease(String message) {
        synchronized (this) {
            if (reason != null) return false;

            leaseLost = true;
        }

        return trigger(JobAbortedException.Reason.CANCELLED, message);
    }

    synchronized String message() {
        return message;
    }

    /** Returns false if the job was already aborted. */
    boolean trigger(JobAbortedException.Reason reason, String message) {
        List<Runnable> toRun;

        synchronized (this) {
            if (this.reason != null) return false;

            this.reason = reason;
            this.message = message;
            toRun = new ArrayList<>(listeners);
        }

        toRun.forEach(Runnable::run);

        return true;
    }

    void onAbort(Runnable listener) {
        synchronized (this) {
            if (reason == null) {
                listeners.add(listener);
                return;
            }
        }

        listener.run();
    }
}
