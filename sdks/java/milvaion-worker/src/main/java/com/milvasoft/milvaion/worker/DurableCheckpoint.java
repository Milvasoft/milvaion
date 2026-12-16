package com.milvasoft.milvaion.worker;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.node.ObjectNode;

import java.time.Instant;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/** What the worker records for one durable call (see "Durable execution" in the worker protocol). */
final class DurableCheckpoint {
    /** The protocol version this SDK speaks. */
    static final int VERSION = 1;
    /** A step result may be at most this many characters as JSON. */
    static final int MAX_RESULT_LENGTH = 256 * 1024;
    /** An occurrence may make at most this many durable calls. */
    static final int MAX_CHECKPOINTS = 1000;
    /** Sleeps up to this long wait in the worker; longer ones suspend the occurrence. */
    static final java.time.Duration INLINE_SLEEP_LIMIT = java.time.Duration.ofSeconds(10);

    static final int STEP = 0;
    static final int SLEEP = 1;
    static final int EVENT = 2;

    int seq;
    int kind;
    String name;
    String result;
    Instant until;
    String correlation;
    boolean done;
    boolean timedOut;
    Instant createdAt;
    Instant doneAt;

    DurableCheckpoint() {
    }

    DurableCheckpoint(int seq, int kind, String name, Instant createdAt) {
        this.seq = seq;
        this.kind = kind;
        this.name = name;
        this.createdAt = createdAt;
    }

    /** A done copy of this checkpoint, finished at {@code now}. */
    DurableCheckpoint finished(Instant now) {
        DurableCheckpoint copy = new DurableCheckpoint(seq, kind, name, createdAt);
        copy.result = result;
        copy.until = until;
        copy.correlation = correlation;
        copy.done = true;
        copy.timedOut = timedOut;
        copy.doneAt = now;
        return copy;
    }

    ObjectNode toJson() {
        ObjectNode node = Json.object();
        node.put("seq", seq);
        node.put("kind", kind);
        node.put("name", name);
        if (result != null) node.put("result", result);
        if (until != null) node.put("until", Json.time(until));
        if (correlation != null) node.put("correlation", correlation);
        node.put("done", done);
        node.put("timedOut", timedOut);
        node.put("createdAt", Json.time(createdAt == null ? Instant.EPOCH : createdAt));
        if (doneAt != null) node.put("doneAt", Json.time(doneAt));
        return node;
    }

    static DurableCheckpoint fromJson(JsonNode node) {
        if (node == null || !node.isObject()) return null;

        DurableCheckpoint checkpoint = new DurableCheckpoint();
        checkpoint.seq = field(node, "seq").asInt(-1);
        checkpoint.kind = kind(field(node, "kind"));
        checkpoint.name = text(field(node, "name"));
        checkpoint.result = text(field(node, "result"));
        checkpoint.until = time(field(node, "until"));
        checkpoint.correlation = text(field(node, "correlation"));
        checkpoint.done = field(node, "done").asBoolean(false);
        checkpoint.timedOut = field(node, "timedOut").asBoolean(false);
        checkpoint.createdAt = time(field(node, "createdAt"));
        checkpoint.doneAt = time(field(node, "doneAt"));

        return checkpoint.seq < 0 ? null : checkpoint;
    }

    /** The {@code durable} object of a job body, or null when the body has none. Property names are case-insensitive. */
    static State state(JsonNode job) {
        JsonNode durable = field(job, "durable");

        if (!durable.isObject()) return null;

        List<DurableCheckpoint> checkpoints = new ArrayList<>();

        for (JsonNode item : field(durable, "checkpoints")) {
            DurableCheckpoint checkpoint = fromJson(item);

            if (checkpoint != null) checkpoints.add(checkpoint);
        }

        JsonNode version = field(durable, "version");

        return new State(version.isNumber() ? version.asInt() : VERSION, Math.max(0, field(durable, "resume").asInt(0)), checkpoints);
    }

    /** What earlier runs of the occurrence recorded. */
    record State(int version, int resume, List<DurableCheckpoint> checkpoints) {
    }

    /** The property {@code name} of {@code node}, matched case-insensitively; a missing node when absent. */
    static JsonNode field(JsonNode node, String name) {
        if (node == null || !node.isObject()) return com.fasterxml.jackson.databind.node.MissingNode.getInstance();

        JsonNode exact = node.get(name);

        if (exact != null) return exact;

        for (Map.Entry<String, JsonNode> entry : node.properties()) {
            if (entry.getKey().equalsIgnoreCase(name)) return entry.getValue();
        }

        return com.fasterxml.jackson.databind.node.MissingNode.getInstance();
    }

    private static String text(JsonNode node) {
        return node == null || node.isNull() || node.isMissingNode() ? null : node.isTextual() ? node.asText() : node.toString();
    }

    private static int kind(JsonNode node) {
        if (node.isNumber()) return node.asInt();

        return switch (node.asText("").toLowerCase(Locale.ROOT)) {
            case "sleep" -> SLEEP;
            case "event" -> EVENT;
            case "step" -> STEP;
            default -> -1;
        };
    }

    static Instant time(JsonNode node) {
        if (node == null || !node.isTextual() || node.asText().isBlank()) return null;

        String text = node.asText().trim();

        try {
            return Instant.parse(text);
        } catch (RuntimeException ignored) {
            // Not in the UTC "Z" form
        }

        try {
            return OffsetDateTime.parse(text).toInstant();
        } catch (RuntimeException ignored) {
            // No offset at all: the API's times are UTC
        }

        try {
            return LocalDateTime.parse(text).toInstant(ZoneOffset.UTC);
        } catch (RuntimeException ignored) {
            return null;
        }
    }

    static String describe(int kind, String name) {
        return switch (kind) {
            case STEP -> "step '" + name + "'";
            case SLEEP -> "a sleep";
            default -> "a wait for event '" + name + "'";
        };
    }
}
