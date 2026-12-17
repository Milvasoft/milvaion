/**
 * Kafka topic and consumer group names. They must be identical in every SDK and in the API;
 * see docs/githubdocs/KAFKA-TRANSPORT.md.
 */

export interface KafkaTopicNames {
  /** `{prefix}fulow.jobs.{worker}`: jobs from the API. */
  jobs: string;
  /** `{prefix}fulow.jobs.{worker}.retry`: retries waiting for their due time. */
  retry: string;
  status: string;
  logs: string;
  heartbeats: string;
  registrations: string;
  dlq: string;
  /** `{prefix}fulow.worker.{worker}`: shared by every instance of the worker. */
  group: string;
}

/** The worker id as it appears in topic names: lower case, every character outside `a-z 0-9 . _ -` replaced by `_`. */
export function kafkaWorkerSegment(workerId: string): string {
  return workerId.toLowerCase().replace(/[^a-z0-9._-]/g, '_');
}

export function kafkaTopicNames(workerId: string, prefix = ''): KafkaTopicNames {
  const worker = kafkaWorkerSegment(workerId);

  return {
    jobs: `${prefix}fulow.jobs.${worker}`,
    retry: `${prefix}fulow.jobs.${worker}.retry`,
    status: `${prefix}fulow.status`,
    logs: `${prefix}fulow.logs`,
    heartbeats: `${prefix}fulow.heartbeats`,
    registrations: `${prefix}fulow.registrations`,
    dlq: `${prefix}fulow.dlq`,
    group: `${prefix}fulow.worker.${worker}`,
  };
}
