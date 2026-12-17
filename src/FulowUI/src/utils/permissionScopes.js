/**
 * The permission groups that apply inside a project, as PermissionCatalog marks them with
 * [PermissionScope(Project)]. A project role holds only these; the API checks it as well.
 */
export const PROJECT_PERMISSION_GROUPS = new Set([
  'ActivityLogManagement',
  'ScheduledJobManagement',
  'ExclusionCalendarManagement',
  'SecretManagement',
  'WorkerManagement',
  'FailedOccurrenceManagement',
  'WorkflowManagement',
  'ApiKeyManagement',
  'NotificationChannelManagement',
  'AiConnectionManagement',
  'ConnectorManagement',
  'AiBudgetManagement',
  'KnowledgeBaseManagement',
  'AiAssistantManagement',
  'WorkerGateway',
  'AiEvalManagement',
  'ProjectMemberManagement',
  'ImportManagement',
  'KvStoreManagement',
  'ExecutionLimitManagement',
  'GitSyncManagement',
])

export const ROLE_SCOPES = { instance: 0, project: 1 }

export const isProjectPermissionGroup = (group) => PROJECT_PERMISSION_GROUPS.has(group)
