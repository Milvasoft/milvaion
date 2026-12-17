import com.milvasoft.fulow.worker.FulowWorker;
import com.milvasoft.fulow.worker.TransportType;
import com.milvasoft.fulow.worker.WorkerOptions;

import java.util.Map;

/**
 * Sample worker for the API's worker gateway (PostgreSQL-only mode): no RabbitMQ, Kafka or Redis.
 * It needs only FULOW_BASE_URL, FULOW_API_KEY and FULOW_WORKER_ID. Build the SDK, then run:
 *
 * <pre>
 * mvn -q package dependency:copy-dependencies -DincludeScope=runtime -DoutputDirectory=target/lib
 * FULOW_BASE_URL=http://localhost:5000 FULOW_API_KEY=... FULOW_WORKER_ID=java-http-worker \
 *   java -cp "target/fulow-worker-1.3.2.jar:target/lib/*" examples/HttpWorker.java
 * </pre>
 */
public class HttpWorker {
    public static void main(String[] args) throws Exception {
        // Also reads the optional FULOW_HTTP_* and FULOW_MAX_PARALLEL_JOBS variables.
        WorkerOptions options = WorkerOptions.fromEnv().transport(TransportType.HTTP);
        FulowWorker worker = new FulowWorker(options);

        worker.job("SdkHttpJob", ctx -> {
            ctx.log("SdkHttpJob ran on the Java SDK over HTTP (occurrence " + ctx.occurrenceId() + ").");
            return Map.of("ok", true, "language", "java");
        });

        worker.run(); // blocks; Ctrl+C or SIGTERM shuts down gracefully
    }
}
