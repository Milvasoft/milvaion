package com.milvasoft.milvaion.worker;

import java.net.URI;
import java.time.Duration;
import java.util.Locale;
import java.util.Map;

/**
 * Connection to the API's worker gateway, used when the worker's transport is {@link TransportType#HTTP}
 * (the API runs with {@code MilvaionConfig:Transport:Type=Postgres}).
 */
public final class HttpOptions {
    static final int MAX_LEASE_WAIT_SECONDS = 30;

    private String baseUrl;
    private String apiKey;
    private Duration requestTimeout = Duration.ofSeconds(30);
    private Duration leaseWait = Duration.ofSeconds(20);

    /** Address of the API, with its base path if it has one, for example {@code https://milvaion.example.com}. */
    public HttpOptions baseUrl(String baseUrl) {
        this.baseUrl = baseUrl;
        return this;
    }

    /** API key with the {@code WorkerGateway.Connect} permission, sent in the {@code X-ApiKey} header. */
    public HttpOptions apiKey(String apiKey) {
        this.apiKey = apiKey;
        return this;
    }

    /** Timeout of one request, on top of the time a long poll waits. Default: 30 s. */
    public HttpOptions requestTimeout(Duration requestTimeout) {
        this.requestTimeout = requestTimeout;
        return this;
    }

    /** How long a request for jobs waits for one. Default: 20 s, at most 30 s. */
    public HttpOptions leaseWait(Duration leaseWait) {
        this.leaseWait = leaseWait;
        return this;
    }

    /**
     * Reads MILVAION_BASE_URL (or MILVAION_HTTP_BASE_URL), MILVAION_API_KEY (or MILVAION_HTTP_API_KEY),
     * MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS and MILVAION_HTTP_LEASE_WAIT_SECONDS.
     */
    public static HttpOptions fromEnv() {
        return fromEnv(System.getenv());
    }

    static HttpOptions fromEnv(Map<String, String> env) {
        HttpOptions options = new HttpOptions();
        String value;

        if (!(value = first(env, "MILVAION_BASE_URL", "MILVAION_HTTP_BASE_URL")).isEmpty()) options.baseUrl(value);
        if (!(value = first(env, "MILVAION_API_KEY", "MILVAION_HTTP_API_KEY")).isEmpty()) options.apiKey(value);
        if (!(value = get(env, "MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS")).isEmpty())
            options.requestTimeout(Duration.ofSeconds(integer("MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS", value)));
        if (!(value = get(env, "MILVAION_HTTP_LEASE_WAIT_SECONDS")).isEmpty())
            options.leaseWait(Duration.ofSeconds(integer("MILVAION_HTTP_LEASE_WAIT_SECONDS", value)));

        return options;
    }

    private static String first(Map<String, String> env, String key, String fallback) {
        String value = get(env, key);
        return value.isEmpty() ? get(env, fallback) : value;
    }

    private static String get(Map<String, String> env, String key) {
        String value = env.get(key);
        return value == null ? "" : value.trim();
    }

    private static int integer(String key, String value) {
        try {
            return Integer.parseInt(value);
        } catch (NumberFormatException e) {
            throw new IllegalArgumentException(key + " must be an integer, got '" + value + "'", e);
        }
    }

    /** Validates and normalizes the settings. */
    HttpOptions resolve() {
        baseUrl = baseUrl == null ? "" : baseUrl.trim();

        URI uri;

        try {
            uri = URI.create(baseUrl);
        } catch (IllegalArgumentException e) {
            uri = null;
        }

        String scheme = uri == null || uri.getScheme() == null ? "" : uri.getScheme().toLowerCase(Locale.ROOT);

        if (uri == null || !uri.isAbsolute() || uri.getHost() == null || !(scheme.equals("http") || scheme.equals("https")))
            throw new IllegalArgumentException("HTTP baseUrl must be the http(s) address of the Milvaion API, got '" + baseUrl + "'");

        while (baseUrl.endsWith("/")) baseUrl = baseUrl.substring(0, baseUrl.length() - 1);

        if (apiKey == null || apiKey.isBlank()) throw new IllegalArgumentException("HTTP apiKey is required");

        apiKey = apiKey.trim();

        if (requestTimeout == null || requestTimeout.compareTo(Duration.ofSeconds(1)) < 0) requestTimeout = Duration.ofSeconds(1);
        if (leaseWait == null || leaseWait.isNegative()) leaseWait = Duration.ZERO;
        if (leaseWait.toSeconds() > MAX_LEASE_WAIT_SECONDS) leaseWait = Duration.ofSeconds(MAX_LEASE_WAIT_SECONDS);

        return this;
    }

    String baseUrl() { return baseUrl; }
    String apiKey() { return apiKey; }
    Duration requestTimeout() { return requestTimeout; }
    int leaseWaitSeconds() { return (int) leaseWait.toSeconds(); }

    /** Never contains the API key. */
    @Override
    public String toString() {
        return "HttpOptions{baseUrl=" + baseUrl + ", apiKey=" + (apiKey == null || apiKey.isBlank() ? "<none>" : "<set>")
                + ", requestTimeout=" + requestTimeout + ", leaseWait=" + leaseWait + "}";
    }
}
