package com.milvasoft.milvaion.worker;

import java.util.Locale;

/**
 * How a worker talks to the API. RabbitMQ and Kafka are message brokers; the API and all workers of a deployment must use
 * the same one. {@link #HTTP} talks to the API's worker gateway instead, when the API runs in PostgreSQL-only mode.
 */
public enum TransportType {
    RABBITMQ,
    KAFKA,
    /** The API's worker gateway over HTTP with an API key. No broker and no Redis. */
    HTTP;

    /** Accepts "rabbitmq", "RabbitMQ", "kafka", "http" and so on. */
    public static TransportType parse(String value) {
        String normalized = value == null ? "" : value.trim().toLowerCase(Locale.ROOT).replace("_", "").replace("-", "");

        return switch (normalized) {
            case "", "rabbitmq", "rabbit", "amqp" -> RABBITMQ;
            case "kafka" -> KAFKA;
            case "http" -> HTTP;
            default -> throw new IllegalArgumentException("transport must be \"rabbitmq\", \"kafka\" or \"http\", got '" + value + "'");
        };
    }
}
