package com.milvasoft.milvaion.worker;

import com.fasterxml.jackson.core.type.TypeReference;

/** The outcome of {@link JobContext#waitForEvent}: whether the event arrived before the timeout, and its payload. */
public final class DurableEvent {
    private final String name;
    private final boolean received;
    private final String payload;

    DurableEvent(String name, boolean received, String payload) {
        this.name = name;
        this.received = received;
        this.payload = payload;
    }

    /** The event name the code waited for. */
    public String name() { return name; }

    /** True if the event arrived; false if the wait timed out. */
    public boolean received() { return received; }

    /** The payload the event carried, as JSON text, or {@code null}. */
    public String payload() { return payload; }

    /** The payload bound to {@code type}, or {@code null} when there is none. */
    public <T> T payload(Class<T> type) {
        if (payload == null || payload.isEmpty()) return null;

        try {
            return Json.MAPPER.readValue(payload, type);
        } catch (Exception e) {
            throw new IllegalArgumentException("The payload of event '" + name + "' cannot be read as " + type.getSimpleName() + ": " + e.getMessage(), e);
        }
    }

    /** The payload bound to a generic type, e.g. {@code new TypeReference<Map<String, String>>() {}}. */
    public <T> T payload(TypeReference<T> type) {
        if (payload == null || payload.isEmpty()) return null;

        try {
            return Json.MAPPER.readValue(payload, type);
        } catch (Exception e) {
            throw new IllegalArgumentException("The payload of event '" + name + "' cannot be read as " + type.getType().getTypeName() + ": " + e.getMessage(), e);
        }
    }
}
