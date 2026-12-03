package com.milvasoft.milvaion.worker;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.node.ArrayNode;
import com.fasterxml.jackson.databind.node.ObjectNode;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.io.IOException;
import java.net.URI;
import java.net.URLEncoder;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.net.http.HttpTimeoutException;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Iterator;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;

/**
 * Talks to the API's {@code /api/v1/worker-gateway}, as described in docs/portaldocs/37-worker-gateway.md.
 * Bodies are JSON with camelCase names; enums are numbers.
 */
final class GatewayClient {
    private static final Logger LOG = LoggerFactory.getLogger(GatewayClient.class);
    private static final int ATTEMPTS = 3;

    static final int ACK = 0;
    static final int REQUEUE = 1;
    static final int RETRY = 2;
    static final int DEAD_LETTER = 3;

    /** The gateway answered with an error status. */
    static final class GatewayException extends IOException {
        private final int statusCode;

        GatewayException(int statusCode, String message) {
            super(message);
            this.statusCode = statusCode;
        }

        int statusCode() { return statusCode; }

        boolean isTransient() { return statusCode >= 500 || statusCode == 429; }
    }

    private final URI base;
    private final String apiKey;
    private final String workerId;
    private final String instanceId;
    private final Duration requestTimeout;
    private final int leaseWaitSeconds;
    private final HttpClient http;

    GatewayClient(HttpOptions options, String workerId, String instanceId) {
        this.base = URI.create(options.baseUrl() + "/api/v1/worker-gateway/");
        this.apiKey = options.apiKey();
        this.workerId = workerId;
        this.instanceId = instanceId;
        this.requestTimeout = options.requestTimeout();
        this.leaseWaitSeconds = options.leaseWaitSeconds();
        // Redirects are refused: they would send the API key to another address.
        this.http = HttpClient.newBuilder()
                .followRedirects(HttpClient.Redirect.NEVER)
                .connectTimeout(requestTimeout)
                .build();
    }

    int leaseWaitSeconds() { return leaseWaitSeconds; }

    String baseAddress() { return base.toString(); }

    /** Checks that the gateway answers and accepts the key. */
    void ping() throws IOException, InterruptedException {
        send("GET", "ping", null, Duration.ZERO);
    }

    void register(byte[] body) throws IOException, InterruptedException {
        postWithRetry("register", body, ATTEMPTS);
    }

    /** A late heartbeat is worthless, the next one replaces it, so it is sent once. */
    void heartbeat(byte[] body) throws IOException, InterruptedException {
        postWithRetry("heartbeat", body, 1);
    }

    void status(byte[] body) throws IOException, InterruptedException {
        postWithRetry("status", body, ATTEMPTS);
    }

    /** {@code body} is a log batch: {@code {"logs": [...]}}, at most 1000 entries. */
    void logs(byte[] body) throws IOException, InterruptedException {
        postWithRetry("logs?workerId=" + URLEncoder.encode(workerId, StandardCharsets.UTF_8), body, ATTEMPTS);
    }

    /** Asks for up to {@code maxJobs} jobs, waiting up to the lease wait for one. */
    JsonNode lease(int maxJobs, Collection<String> excludedJobTypes) throws IOException, InterruptedException {
        ObjectNode request = Json.object();
        request.put("workerId", workerId);
        // The lease holder: the API refuses settles and status updates for a lease another instance took over.
        request.put("instanceId", instanceId);
        request.put("maxJobs", maxJobs);
        request.put("waitSeconds", leaseWaitSeconds);
        ArrayNode excluded = request.putArray("excludedJobTypes");
        excludedJobTypes.forEach(excluded::add);

        return parse(send("POST", "lease", Json.bytes(request), Duration.ofSeconds(leaseWaitSeconds)));
    }

    /**
     * The answer to a renewal: how many leases were still held, and the message ids of those that were not
     * (taken over by another instance, or expired). APIs from before lease fencing do not send {@code lost}.
     */
    record Renewal(int renewed, List<Long> lost) {
    }

    /** Renews leases given as {@code id -> leaseId}. */
    Renewal renew(Map<Long, String> leases) throws IOException, InterruptedException {
        ObjectNode request = Json.object();
        request.put("workerId", workerId);
        ArrayNode array = request.putArray("leases");

        leases.forEach((id, leaseId) -> {
            ObjectNode lease = array.addObject();
            lease.put("id", id);
            lease.put("leaseId", leaseId);
        });

        JsonNode answer = parse(send("POST", "renew", Json.bytes(request), Duration.ZERO));
        JsonNode lostNode = field(answer, "lost");
        List<Long> lost = new ArrayList<>();

        if (lostNode.isArray()) {
            for (JsonNode id : lostNode) {
                if (id.canConvertToLong()) lost.add(id.asLong());
                else if (id.isTextual() && id.asText().trim().matches("-?\\d+")) lost.add(Long.parseLong(id.asText().trim()));
            }
        }

        return new Renewal(field(answer, "renewed").asInt(0), lost);
    }

    /** Settles a job. Returns false when the lease is not held any more (409): the job is delivered again. */
    boolean settle(ObjectNode request) throws IOException, InterruptedException {
        request.put("workerId", workerId);

        try {
            postWithRetry("settle", Json.bytes(request), ATTEMPTS);
            return true;
        } catch (GatewayException e) {
            if (e.statusCode() == 409) return false;

            throw e;
        }
    }

    /** Returns the occurrences to stop, waiting up to {@code waitSeconds} for one. */
    List<String> cancellations(Collection<String> occurrenceIds, int waitSeconds) throws IOException, InterruptedException {
        ObjectNode request = Json.object();
        request.put("workerId", workerId);
        ArrayNode ids = request.putArray("occurrenceIds");
        occurrenceIds.forEach(ids::add);
        request.put("waitSeconds", waitSeconds);

        JsonNode answer = field(parse(send("POST", "cancellations", Json.bytes(request), Duration.ofSeconds(waitSeconds))), "occurrenceIds");
        List<String> result = new ArrayList<>();

        if (answer.isArray()) answer.forEach(id -> { if (id.isTextual()) result.add(id.asText()); });

        return result;
    }

    private void postWithRetry(String path, byte[] body, int attempts) throws IOException, InterruptedException {
        for (int attempt = 1; ; attempt++) {
            try {
                send("POST", path, body, Duration.ZERO);
                return;
            } catch (IOException e) {
                if (attempt >= attempts || !isTransient(e)) throw e;

                LOG.debug("Gateway request {} failed (attempt {}/{}): {}", endpoint(path), attempt, attempts, e.getMessage());
                Thread.sleep(attempt * 1000L);
            }
        }
    }

    static boolean isTransient(Exception e) {
        return e instanceof GatewayException gateway ? gateway.isTransient() : e instanceof IOException;
    }

    private byte[] send(String method, String path, byte[] body, Duration wait) throws IOException, InterruptedException {
        HttpRequest.Builder builder = HttpRequest.newBuilder(base.resolve(path))
                .timeout(wait.plus(requestTimeout))
                .header("X-ApiKey", apiKey)
                .header("Accept", "application/json");

        if (body == null) {
            builder.method(method, HttpRequest.BodyPublishers.noBody());
        } else {
            builder.header("Content-Type", "application/json; charset=utf-8");
            builder.method(method, HttpRequest.BodyPublishers.ofByteArray(body));
        }

        CompletableFuture<HttpResponse<byte[]>> future = http.sendAsync(builder.build(), HttpResponse.BodyHandlers.ofByteArray());
        HttpResponse<byte[]> response;

        try {
            response = future.get();
        } catch (InterruptedException e) {
            future.cancel(true);
            throw e;
        } catch (ExecutionException e) {
            Throwable cause = e.getCause();

            if (cause instanceof HttpTimeoutException) throw new HttpTimeoutException("The worker gateway did not answer " + endpoint(path) + " in time.");
            if (cause instanceof IOException io && io.getMessage() != null && !io.getMessage().isBlank()) throw io;
            if (cause instanceof IOException io) throw new IOException("Could not reach the worker gateway (" + io.getClass().getSimpleName() + ").", io);

            throw new IOException("Request " + endpoint(path) + " to the worker gateway failed: " + cause, cause);
        }

        if (response.statusCode() < 200 || response.statusCode() > 299) {
            String message = readMessage(response.body());
            throw new GatewayException(response.statusCode(), "The worker gateway answered " + response.statusCode() + " to " + endpoint(path)
                    + (message.isEmpty() ? "" : ": " + message));
        }

        return response.body();
    }

    /** The endpoint without its query string. */
    private static String endpoint(String path) {
        int query = path.indexOf('?');
        return query < 0 ? path : path.substring(0, query);
    }

    private static JsonNode parse(byte[] body) throws IOException {
        JsonNode node = Json.parse(body);

        if (node == null || !node.isObject()) throw new IOException("The worker gateway answered with something that is not a JSON object.");

        return node;
    }

    /** A property read case-insensitively, like the API's own JSON settings. */
    static JsonNode field(JsonNode node, String name) {
        JsonNode exact = node.get(name);

        if (exact != null) return exact;

        for (Iterator<Map.Entry<String, JsonNode>> it = node.fields(); it.hasNext(); ) {
            Map.Entry<String, JsonNode> entry = it.next();

            if (entry.getKey().toLowerCase(Locale.ROOT).equals(name.toLowerCase(Locale.ROOT))) return entry.getValue();
        }

        return com.fasterxml.jackson.databind.node.MissingNode.getInstance();
    }

    private static String readMessage(byte[] body) {
        JsonNode node = Json.parse(body);

        if (node == null || !node.isObject()) return "";

        JsonNode message = field(node, "message");

        return message.isTextual() ? message.asText() : "";
    }
}
