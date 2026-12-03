import com.milvasoft.milvaion.worker.MilvaionWorker;
import com.milvasoft.milvaion.worker.TransportType;
import com.milvasoft.milvaion.worker.WorkerOptions;

import java.util.Map;

/**
 * Sample worker for the API's worker gateway (PostgreSQL-only mode): no RabbitMQ, Kafka or Redis.
 * It needs only MILVAION_BASE_URL, MILVAION_API_KEY and MILVAION_WORKER_ID. Build the SDK, then run:
 *
 * <pre>
 * mvn -q package dependency:copy-dependencies -DincludeScope=runtime -DoutputDirectory=target/lib
 * MILVAION_BASE_URL=http://localhost:5000 MILVAION_API_KEY=... MILVAION_WORKER_ID=java-http-worker \
 *   java -cp "target/milvaion-worker-1.3.0.jar:target/lib/*" examples/HttpWorker.java
 * </pre>
 */
public class HttpWorker {
    public static void main(String[] args) throws Exception {
        // Also reads the optional MILVAION_HTTP_* and MILVAION_MAX_PARALLEL_JOBS variables.
        WorkerOptions options = WorkerOptions.fromEnv().transport(TransportType.HTTP);
        MilvaionWorker worker = new MilvaionWorker(options);

        worker.job("SdkHttpJob", ctx -> {
            ctx.log("SdkHttpJob ran on the Java SDK over HTTP (occurrence " + ctx.occurrenceId() + ").");
            return Map.of("ok", true, "language", "java");
        });

        worker.run(); // blocks; Ctrl+C or SIGTERM shuts down gracefully
    }
}
