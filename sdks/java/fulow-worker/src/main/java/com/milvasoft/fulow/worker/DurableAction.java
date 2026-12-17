package com.milvasoft.fulow.worker;

/** The body of a durable step that returns nothing, see {@link JobContext#step(String, DurableAction)}. */
@FunctionalInterface
public interface DurableAction {
    void run() throws Exception;
}
