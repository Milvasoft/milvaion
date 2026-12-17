using Milvasoft.Core.Helpers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;

namespace Fulow.Application.Utils.PermissionManager;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
public static partial class PermissionCatalog
{
    public static ConcurrentBag<Permission> Permissions { get; internal set; } = [];

    [Description("Application-wide permissions")]
    public static class App
    {
        [Description("Provides access to the entire system.")]
        public const string SuperAdmin = "App.SuperAdmin";
    }

    [Description("User Management")]
    public static class UserManagement
    {
        [Description("User list permission.")]
        public const string List = "UserManagement.List";

        [Description("User detail view permission")]
        public const string Detail = "UserManagement.Detail";

        [Description("User create permission")]
        public const string Create = "UserManagement.Create";

        [Description("User update permission")]
        public const string Update = "UserManagement.Update";

        [Description("User delete permission")]
        public const string Delete = "UserManagement.Delete";
    }

    [Description("Role Management")]
    public static class RoleManagement
    {
        [Description("Role list permission.")]
        public const string List = "RoleManagement.List";

        [Description("Role detail view permission")]
        public const string Detail = "RoleManagement.Detail";

        [Description("Role create permission")]
        public const string Create = "RoleManagement.Create";

        [Description("Role update permission")]
        public const string Update = "RoleManagement.Update";

        [Description("Role delete permission")]
        public const string Delete = "RoleManagement.Delete";
    }

    [Description("Content Management")]
    public static class ContentManagement
    {
        [Description("Content list permission.")]
        public const string List = "ContentManagement.List";

        [Description("Content detail view permission")]
        public const string Detail = "ContentManagement.Detail";

        [Description("Content create permission")]
        public const string Create = "ContentManagement.Create";

        [Description("Content update permission")]
        public const string Update = "ContentManagement.Update";

        [Description("Content delete permission")]
        public const string Delete = "ContentManagement.Delete";
    }

    [Description("Content Namespace Management")]
    public static class NamespaceManagement
    {
        [Description("Content Namespace list permission.")]
        public const string List = "NamespaceManagement.List";

        [Description("Content Namespace detail view permission")]
        public const string Detail = "NamespaceManagement.Detail";

        [Description("Content Namespace create permission")]
        public const string Create = "NamespaceManagement.Create";

        [Description("Content Namespace update permission")]
        public const string Update = "NamespaceManagement.Update";

        [Description("Content Namespace delete permission")]
        public const string Delete = "NamespaceManagement.Delete";
    }

    [Description("Content Resource Group Management")]
    public static class ResourceGroupManagement
    {
        [Description("Content Resource Group list permission.")]
        public const string List = "ResourceGroupManagement.List";

        [Description("Content Resource Group detail view permission")]
        public const string Detail = "ResourceGroupManagement.Detail";

        [Description("Content Resource Group create permission")]
        public const string Create = "ResourceGroupManagement.Create";

        [Description("Content Resource Group update permission")]
        public const string Update = "ResourceGroupManagement.Update";

        [Description("Content Resource Group delete permission")]
        public const string Delete = "ResourceGroupManagement.Delete";
    }

    [Description("Permission Management")]
    public static class PermissionManagement
    {
        [Description("Permission list permission.")]
        public const string List = "PermissionManagement.List";
    }

    [Description("Activity Log Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ActivityLogManagement
    {
        [Description("Activity Log list permission.")]
        public const string List = "ActivityLogManagement.List";
    }

    [Description("Language Management")]
    public static class LanguageManagement
    {
        [Description("Language list permission.")]
        public const string List = "LanguageManagement.List";

        [Description("Language update permission.")]
        public const string Update = "LanguageManagement.Update";
    }

    [Description("Internal Notification Management")]
    public static class InternalNotificationManagement
    {
        [Description("Internal Notification list permission.")]
        public const string List = "InternalNotificationManagement.List";

        [Description("Internal Notification detail view permission")]
        public const string Detail = "InternalNotificationManagement.Detail";

        [Description("Internal Notification create permission")]
        public const string Create = "InternalNotificationManagement.Create";

        [Description("Internal Notification update permission")]
        public const string Update = "InternalNotificationManagement.Update";

        [Description("Internal Notification delete permission")]
        public const string Delete = "InternalNotificationManagement.Delete";
    }

    [Description("Scheduled Job Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ScheduledJobManagement
    {
        [Description("Scheduled Job list permission.")]
        public const string List = "ScheduledJobManagement.List";

        [Description("Scheduled Job detail view permission")]
        public const string Detail = "ScheduledJobManagement.Detail";

        [Description("Scheduled Job create permission")]
        public const string Create = "ScheduledJobManagement.Create";

        [Description("Scheduled Job update permission")]
        public const string Update = "ScheduledJobManagement.Update";

        [Description("Scheduled Job delete permission")]
        public const string Delete = "ScheduledJobManagement.Delete";

        [Description("Scheduled Job cancel permission")]
        public const string Cancel = "ScheduledJobManagement.Cancel";

        [Description("Scheduled Job trigger permission")]
        public const string Trigger = "ScheduledJobManagement.Trigger";

        [Description("Switch many scheduled jobs on or off at once (selected, by tag, by worker or all)")]
        public const string BulkSetActive = "ScheduledJobManagement.BulkSetActive";
    }

    [Description("Exclusion Calendar Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ExclusionCalendarManagement
    {
        [Description("Exclusion calendar list permission.")]
        public const string List = "ExclusionCalendarManagement.List";

        [Description("Exclusion calendar detail view permission")]
        public const string Detail = "ExclusionCalendarManagement.Detail";

        [Description("Exclusion calendar create permission")]
        public const string Create = "ExclusionCalendarManagement.Create";

        [Description("Exclusion calendar update permission")]
        public const string Update = "ExclusionCalendarManagement.Update";

        [Description("Exclusion calendar delete permission")]
        public const string Delete = "ExclusionCalendarManagement.Delete";
    }

    [Description("Secret Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class SecretManagement
    {
        [Description("Secret list permission.")]
        public const string List = "SecretManagement.List";

        [Description("Secret create permission")]
        public const string Create = "SecretManagement.Create";

        [Description("Secret update permission")]
        public const string Update = "SecretManagement.Update";

        [Description("Secret delete permission")]
        public const string Delete = "SecretManagement.Delete";
    }

    [Description("Worker Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class WorkerManagement
    {
        [Description("Worker list permission.")]
        public const string List = "WorkerManagement.List";

        [Description("Worker detail view permission")]
        public const string Detail = "WorkerManagement.Detail";

        [Description("Worker delete permission")]
        public const string Delete = "WorkerManagement.Delete";
    }

    [Description("System Administration Management")]
    public static class SystemAdministration
    {
        [Description("System Administration list permission.")]
        public const string List = "SystemAdministration.List";

        [Description("System Administration detail view permission")]
        public const string Detail = "SystemAdministration.Detail";

        [Description("System Administration update permission")]
        public const string Update = "SystemAdministration.Update";

        [Description("System Administration delete permission")]
        public const string Delete = "SystemAdministration.Delete";
    }

    [Description("Failed Job Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class FailedOccurrenceManagement
    {
        [Description("Failed Job list permission.")]
        public const string List = "FailedOccurrenceManagement.List";

        [Description("Failed Job detail view permission")]
        public const string Detail = "FailedOccurrenceManagement.Detail";

        [Description("Failed Job create permission")]
        public const string Create = "FailedOccurrenceManagement.Create";

        [Description("Failed Job update permission")]
        public const string Update = "FailedOccurrenceManagement.Update";

        [Description("Failed Job delete permission")]
        public const string Delete = "FailedOccurrenceManagement.Delete";
    }

    [Description("Workflow Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class WorkflowManagement
    {
        [Description("Workflow list permission.")]
        public const string List = "WorkflowManagement.List";

        [Description("Workflow detail view permission")]
        public const string Detail = "WorkflowManagement.Detail";

        [Description("Workflow create permission")]
        public const string Create = "WorkflowManagement.Create";

        [Description("Workflow update permission")]
        public const string Update = "WorkflowManagement.Update";

        [Description("Workflow delete permission")]
        public const string Delete = "WorkflowManagement.Delete";

        [Description("Workflow trigger permission")]
        public const string Trigger = "WorkflowManagement.Trigger";
    }

    [Description("Api Key Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ApiKeyManagement
    {
        [Description("Api key list permission.")]
        public const string List = "ApiKeyManagement.List";

        [Description("Api key detail view permission")]
        public const string Detail = "ApiKeyManagement.Detail";

        [Description("Api key create permission")]
        public const string Create = "ApiKeyManagement.Create";

        [Description("Api key update permission")]
        public const string Update = "ApiKeyManagement.Update";

        [Description("Api key revoke permission")]
        public const string Revoke = "ApiKeyManagement.Revoke";

        [Description("Api key delete permission")]
        public const string Delete = "ApiKeyManagement.Delete";
    }

    // Read-only on purpose: a provider decides who can sign in, so only App.SuperAdmin may change one.
    [Description("Identity Provider Management")]
    public static class IdentityProviderManagement
    {
        [Description("Identity provider list permission.")]
        public const string List = "IdentityProviderManagement.List";
    }

    [Description("Notification Channel Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class NotificationChannelManagement
    {
        [Description("Notification channel list permission.")]
        public const string List = "NotificationChannelManagement.List";

        [Description("Notification channel create permission")]
        public const string Create = "NotificationChannelManagement.Create";

        [Description("Notification channel update and test permission")]
        public const string Update = "NotificationChannelManagement.Update";

        [Description("Notification channel delete permission")]
        public const string Delete = "NotificationChannelManagement.Delete";
    }

    [Description("Audit Forwarder Management")]
    [PermissionScope(PermissionScopeKind.Instance)]
    public static class AuditForwarderManagement
    {
        [Description("See the SIEM forwarders of the audit log and how far each has delivered. Secrets are never shown.")]
        public const string List = "AuditForwarderManagement.List";

        [Description("Add a SIEM forwarder of the audit log.")]
        public const string Create = "AuditForwarderManagement.Create";

        [Description("Change, pause and test a SIEM forwarder of the audit log.")]
        public const string Update = "AuditForwarderManagement.Update";

        [Description("Delete a SIEM forwarder of the audit log.")]
        public const string Delete = "AuditForwarderManagement.Delete";
    }

    [Description("AI Connection Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class AiConnectionManagement
    {
        [Description("AI connection list permission.")]
        public const string List = "AiConnectionManagement.List";

        [Description("AI connection create permission")]
        public const string Create = "AiConnectionManagement.Create";

        [Description("AI connection update and test permission")]
        public const string Update = "AiConnectionManagement.Update";

        [Description("AI connection delete permission")]
        public const string Delete = "AiConnectionManagement.Delete";
    }

    [Description("Connector Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ConnectorManagement
    {
        [Description("Connector list permission.")]
        public const string List = "ConnectorManagement.List";

        [Description("Connector import and connection create permission")]
        public const string Create = "ConnectorManagement.Create";

        [Description("Connector connection update and test permission")]
        public const string Update = "ConnectorManagement.Update";

        [Description("Connector and connection delete permission")]
        public const string Delete = "ConnectorManagement.Delete";
    }

    [Description("AI Budget Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class AiBudgetManagement
    {
        [Description("AI usage and budget list permission.")]
        public const string List = "AiBudgetManagement.List";

        [Description("AI budget create permission")]
        public const string Create = "AiBudgetManagement.Create";

        [Description("AI budget update permission")]
        public const string Update = "AiBudgetManagement.Update";

        [Description("AI budget delete permission")]
        public const string Delete = "AiBudgetManagement.Delete";
    }

    [Description("Knowledge Base Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class KnowledgeBaseManagement
    {
        [Description("Knowledge base list permission: see the bases, their documents and search them.")]
        public const string List = "KnowledgeBaseManagement.List";

        [Description("Knowledge base create permission")]
        public const string Create = "KnowledgeBaseManagement.Create";

        [Description("Knowledge base update permission: change bases, add and remove documents.")]
        public const string Update = "KnowledgeBaseManagement.Update";

        [Description("Knowledge base delete permission")]
        public const string Delete = "KnowledgeBaseManagement.Delete";
    }

    [Description("AI Assistant")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class AiAssistantManagement
    {
        [Description("Send data of the project to an AI connection, for example to analyse a failed execution")]
        public const string Use = "AiAssistantManagement.Use";

        [Description("Change what the assistant remembers for everybody in the project")]
        public const string ManageMemory = "AiAssistantManagement.ManageMemory";

        [Description("Turn the background agent on and off and change its rules")]
        public const string ManageAgent = "AiAssistantManagement.ManageAgent";
    }

    [Description("Worker Gateway")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class WorkerGateway
    {
        [Description("Connect workers over HTTP permission")]
        public const string Connect = "WorkerGateway.Connect";
    }

    [Description("AI Evaluation Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class AiEvalManagement
    {
        [Description("AI evaluation list permission")]
        public const string List = "AiEvalManagement.List";

        [Description("AI evaluation dataset create permission")]
        public const string Create = "AiEvalManagement.Create";

        [Description("AI evaluation dataset update permission")]
        public const string Update = "AiEvalManagement.Update";

        [Description("AI evaluation dataset and run delete permission")]
        public const string Delete = "AiEvalManagement.Delete";

        [Description("Start and cancel AI evaluation runs, which call AI connections")]
        public const string Run = "AiEvalManagement.Run";
    }

    [Description("Project Management")]
    public static class ProjectManagement
    {
        [Description("List every project, with its members and what it holds.")]
        public const string List = "ProjectManagement.List";

        [Description("Create projects.")]
        public const string Create = "ProjectManagement.Create";

        [Description("Change the name, description and color of any project, and its members.")]
        public const string Update = "ProjectManagement.Update";

        [Description("Archive and restore projects. An archived project is read-only and its schedules are paused.")]
        public const string Archive = "ProjectManagement.Archive";

        [Description("Delete projects. A project that holds data can be deleted only once it is archived, with its slug typed as confirmation.")]
        public const string Delete = "ProjectManagement.Delete";

        [Description("Move jobs and workflows, with their history, from one project to another.")]
        public const string Move = "ProjectManagement.Move";
    }

    [Description("Project Member Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ProjectMemberManagement
    {
        [Description("List the members of the project.")]
        public const string List = "ProjectMemberManagement.List";

        [Description("Add members to the project, change their project role and remove them. Only roles whose permissions the caller holds can be given.")]
        public const string Update = "ProjectMemberManagement.Update";
    }

    [Description("Worker Administration")]
    public static class WorkerAdministration
    {
        [Description("See the workers of every project at once, with the project each one serves.")]
        public const string List = "WorkerAdministration.List";
    }

    [Description("Import Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ImportManagement
    {
        [Description("See what earlier imports from other schedulers created in the project.")]
        public const string List = "ImportManagement.List";

        [Description("Read exports of other schedulers and workflow tools and see the plan of an import. Changes nothing.")]
        public const string Plan = "ImportManagement.Plan";

        [Description("Create the jobs and workflows of an import. Needs the permissions to create jobs and workflows as well.")]
        public const string Apply = "ImportManagement.Apply";
    }

    [Description("Key/Value Store Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class KvStoreManagement
    {
        [Description("List and read the key/value store of the project.")]
        public const string List = "KvStoreManagement.List";

        [Description("Set and increment key/value store entries.")]
        public const string Update = "KvStoreManagement.Update";

        [Description("Delete key/value store entries.")]
        public const string Delete = "KvStoreManagement.Delete";
    }

    [Description("Execution Limit Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class ExecutionLimitManagement
    {
        [Description("See the rate limits and concurrency groups of the project and how much of them is in use.")]
        public const string List = "ExecutionLimitManagement.List";

        [Description("Create and change rate limits and concurrency groups.")]
        public const string Update = "ExecutionLimitManagement.Update";

        [Description("Delete rate limits and concurrency groups.")]
        public const string Delete = "ExecutionLimitManagement.Delete";

        [Description("Spend rate limit units from worker code (the API key of a worker).")]
        public const string Consume = "ExecutionLimitManagement.Consume";
    }

    [Description("Git Sync Management")]
    [PermissionScope(PermissionScopeKind.Project)]
    public static class GitSyncManagement
    {
        [Description("See the Git connection of the project, its last sync and the plan of a pull. Changes nothing.")]
        public const string List = "GitSyncManagement.List";

        [Description("Connect the project to a Git repository, change or remove the connection.")]
        public const string Update = "GitSyncManagement.Update";

        [Description("Commit and push the jobs, workflows and calendars of the project to the repository.")]
        public const string Push = "GitSyncManagement.Push";

        [Description("Apply a pull: create, update and delete jobs, workflows and calendars from the repository.")]
        public const string Pull = "GitSyncManagement.Pull";
    }

    /// <summary>
    /// Gets all permissions in the system as grouped by permission group.
    /// </summary>
    /// <returns> Permission group and group's permissions pair. </returns>
    public static Dictionary<string, List<Permission>> GetPermissionsAndGroups()
    {
        var permissionGroups = new Dictionary<string, List<Permission>>();

        var permissionTypes = typeof(PermissionCatalog).GetNestedTypes().Where(t => !t.IsValueType);

        foreach (var permissionType in permissionTypes)
        {
            var permissions = PermissionBase.GetPermissions(permissionType).ToList();

            permissionGroups.Add(permissionType.Name, permissions);
        }

        return permissionGroups;
    }
}

public static class PermissionBase
{
    public static IEnumerable<Permission> Add<T>() => GetPermissions(typeof(T));

    public static IEnumerable<Permission> GetPermissions(Type type)
    {
        foreach (var field in type.GetFields())
        {
            var permission = new Permission
            {
                Name = field.Name,
                NormalizedName = field.Name.MilvaNormalize(),
                Description = field.GetCustomAttribute<DescriptionAttribute>()?.Description,
                PermissionGroup = type.Name,
                PermissionGroupDescription = type.GetCustomAttribute<DescriptionAttribute>()?.Description
            };

            yield return permission;
        }
    }
}
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member