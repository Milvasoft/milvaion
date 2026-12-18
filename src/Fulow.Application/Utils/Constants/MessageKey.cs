namespace Fulow.Application.Utils.Constants;

/// <summary>
/// Represents a class that contains global constants for the application.
/// </summary>
public static class MessageKey
{
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
    public const string SessionTimeout = "SessionTimeout";
    public const string UserExists = "User.ExistWithSameUsername";
    public const string UserNotFound = "User.NotFound";
    public const string RoleNotFound = "Role.NotFound";
    public const string WrongPassword = "WrongPassword";
    public const string TwoFactorWrongCode = nameof(TwoFactorWrongCode);
    public const string TwoFactorWrongPassword = nameof(TwoFactorWrongPassword);
    public const string TwoFactorNotEnabled = nameof(TwoFactorNotEnabled);
    public const string TwoFactorAlreadyEnabled = nameof(TwoFactorAlreadyEnabled);
    public const string TwoFactorEncryptionKeyMissing = nameof(TwoFactorEncryptionKeyMissing);
    public const string TwoFactorSecretUnreadable = nameof(TwoFactorSecretUnreadable);
    public const string ExternalIdentityManaged = nameof(ExternalIdentityManaged);
    public const string ProjectMoveWorkerOfAnotherProject = nameof(ProjectMoveWorkerOfAnotherProject);
    public const string ProjectMoveWorkerNotRegistered = nameof(ProjectMoveWorkerNotRegistered);
    public const string ProjectMoveWorkersOnBroker = nameof(ProjectMoveWorkersOnBroker);
    public const string PossibleUIError = "PossibleUIError";
    public const string User = "Global.User";
    public const string Role = "Global.Role";
    public const string Page = "Global.Page";
    public const string PageNotFound = "Page.NotFound";
    public const string GlobalUsername = "Global.UserName";
    public const string Namespace = "Global.Namespace";
    public const string ResourceGroup = "Global.ResourceGroup";
    public const string Content = "Global.Content";
    public const string Media = "Global.Media";
    public const string Language = "Global.Language";
    public const string GlobalKey = "Global.Key";
    public const string GlobalValue = "Global.Value";
    public const string GlobalNameSurname = "Global.NameSurname";
    public const string GlobalName = "Global.Name";
    public const string GlobalDescription = "Global.Description";
    public const string GlobalPassword = "Global.Password";
    public const string GlobalEmail = "Global.Email";
    public const string InternalNotification = "Global.InternalNotification";
    public const string Job = "Global.Job";
    public const string ScheduledJob = "Global.ScheduledJob";
    public const string Worker = "Global.Worker";
    public const string FailedOccurrence = "Global.FailedOccurrence";
    public const string Occurrence = "Global.Occurrence";
    public const string SlugExplaniton = nameof(SlugExplaniton);
    public const string InvalidParameterException = nameof(InvalidParameterException);
    public const string UnhandledException = nameof(UnhandledException);
    public const string PostgreBasedException = nameof(PostgreBasedException);
    public const string Unauthorized = nameof(Unauthorized);
    public const string InvalidCredentials = nameof(InvalidCredentials);
    public const string Forbidden = nameof(Forbidden);
    public const string ProjectNotFound = nameof(ProjectNotFound);
    public const string ProjectNotMember = nameof(ProjectNotMember);
    public const string ProjectApiKeyMismatch = nameof(ProjectApiKeyMismatch);
    public const string AmbiguousCredentials = nameof(AmbiguousCredentials);
    public const string ProjectRequired = nameof(ProjectRequired);
    public const string ProjectArchived = nameof(ProjectArchived);
    public const string DefaultValueCannotModify = nameof(DefaultValueCannotModify);
    public const string PleaseSendCorrect = nameof(PleaseSendCorrect);
    public const string IdentityInvalidUsername = nameof(IdentityInvalidUsername);
    public const string CannotBeEmpty = nameof(CannotBeEmpty);
    public const string PostgreDuplicateDataException = nameof(PostgreDuplicateDataException);
    public const string Hours = nameof(Hours);
    public const string Minutes = nameof(Minutes);
    public const string Seconds = nameof(Seconds);
    public const string Locked = nameof(Locked);
    public const string LockWarning = nameof(LockWarning);
    public const string NamespaceNotFound = nameof(NamespaceNotFound);
    public const string ResourceGroupNotFound = nameof(ResourceGroupNotFound);
    public const string ContentNotFound = nameof(ContentNotFound);
    public const string MediaNotFound = nameof(MediaNotFound);
    public const string UnsupportedMediaType = nameof(UnsupportedMediaType);
    public const string OnlyImageFilesAccepted = nameof(OnlyImageFilesAccepted);
    public const string FileSizeMustLowerThan = nameof(FileSizeMustLowerThan);
    public const string Query = nameof(Query);
    public const string QueryType = nameof(QueryType);
    public const string MaxLengthReached = nameof(MaxLengthReached);
    public const string Translations = nameof(Translations);
    public const string InvalidPhoneNumber = nameof(InvalidPhoneNumber);
    public const string InvalidUrlAddress = nameof(InvalidUrlAddress);
    public const string NoDataToExport = nameof(NoDataToExport);
    public const string InternalNotificationNotFound = nameof(InternalNotificationNotFound);
    public const string UserActivityCreateMessage = nameof(UserActivityCreateMessage);
    public const string UserActivityUpdateMessage = nameof(UserActivityUpdateMessage);
    public const string UserActivityDeleteMessage = nameof(UserActivityDeleteMessage);
    public const string JobNotFound = nameof(JobNotFound);

    /// <summary>
    /// A bulk job switch needs selected jobs, a tag, a worker or all.
    /// </summary>
    public const string BulkJobFilterRequired = nameof(BulkJobFilterRequired);

    /// <summary>
    /// "All" cannot be combined with another filter.
    /// </summary>
    public const string BulkJobAllWithFilter = nameof(BulkJobAllWithFilter);

    /// <summary>
    /// Too many job ids in one bulk switch.
    /// </summary>
    public const string BulkJobTooManyIds = nameof(BulkJobTooManyIds);
    public const string JobType = nameof(JobType);
    public const string WorkerNotFound = nameof(WorkerNotFound);
    public const string CronOrExecuteAtRequired = nameof(CronOrExecuteAtRequired);
    public const string InvalidCronExpression = nameof(InvalidCronExpression);
    public const string ExecuteAtMustBeInFuture = nameof(ExecuteAtMustBeInFuture);
    public const string InvalidJobData = nameof(InvalidJobData);
    public const string WorkerId = nameof(WorkerId);
    public const string OccurrenceId = nameof(OccurrenceId);
    public const string FailedOccurrenceNotFound = nameof(FailedOccurrenceNotFound);
    public const string JobId = nameof(JobId);
    public const string ExternalJobCannotBeModified = nameof(ExternalJobCannotBeModified);
    public const string ExternalJobCannotBeTriggered = nameof(ExternalJobCannotBeTriggered);
    public const string ExternalJobCannotBeCancelled = nameof(ExternalJobCannotBeCancelled);
    public const string ApiKeyNotFound = nameof(ApiKeyNotFound);
    public const string ApiKeyAlreadyRevoked = nameof(ApiKeyAlreadyRevoked);
    public const string ApiKeySuperAdminNotAllowed = nameof(ApiKeySuperAdminNotAllowed);
    public const string ApiKey = nameof(ApiKey);
    public const string IdentityProviderNotFound = nameof(IdentityProviderNotFound);
    public const string IdentityProviderNameTaken = nameof(IdentityProviderNameTaken);
    public const string IdentityProviderInvalidName = nameof(IdentityProviderInvalidName);
    public const string IdentityProviderInvalidType = nameof(IdentityProviderInvalidType);
    public const string IdentityProviderSettingsRequired = nameof(IdentityProviderSettingsRequired);
    public const string IdentityProviderInvalidAuthority = nameof(IdentityProviderInvalidAuthority);
    public const string IdentityProviderClientIdRequired = nameof(IdentityProviderClientIdRequired);
    public const string IdentityProviderInvalidIssuers = nameof(IdentityProviderInvalidIssuers);
    public const string IdentityProviderAudienceRequired = nameof(IdentityProviderAudienceRequired);
    public const string IdentityProviderInvalidLdapHost = nameof(IdentityProviderInvalidLdapHost);
    public const string IdentityProviderInvalidLdapPort = nameof(IdentityProviderInvalidLdapPort);
    public const string IdentityProviderInvalidLdapFormat = nameof(IdentityProviderInvalidLdapFormat);
    public const string IdentityProviderInvalidRoleMapping = nameof(IdentityProviderInvalidRoleMapping);
    public const string IdentityProviderUnknownLocalRole = nameof(IdentityProviderUnknownLocalRole);
    public const string IdentityProviderEncryptionKeyMissing = nameof(IdentityProviderEncryptionKeyMissing);
    public const string IdentityProviderBindPasswordRequired = nameof(IdentityProviderBindPasswordRequired);
    public const string IdentityProviderIssuerInUse = nameof(IdentityProviderIssuerInUse);
    public const string IdentityProviderIssuerIsLocal = nameof(IdentityProviderIssuerIsLocal);
    public const string IdentityProviderLdapAlreadyEnabled = nameof(IdentityProviderLdapAlreadyEnabled);
    public const string NotificationChannelNotFound = nameof(NotificationChannelNotFound);
    public const string NotificationChannelNameTaken = nameof(NotificationChannelNameTaken);
    public const string NotificationChannelNameReserved = nameof(NotificationChannelNameReserved);
    public const string NotificationChannelInvalidName = nameof(NotificationChannelInvalidName);
    public const string NotificationChannelInvalidType = nameof(NotificationChannelInvalidType);
    public const string NotificationChannelSettingsRequired = nameof(NotificationChannelSettingsRequired);
    public const string NotificationChannelInvalidWebhook = nameof(NotificationChannelInvalidWebhook);
    public const string NotificationChannelInvalidTelegram = nameof(NotificationChannelInvalidTelegram);
    public const string NotificationChannelInvalidEmail = nameof(NotificationChannelInvalidEmail);
    public const string NotificationChannelInvalidNotifike = nameof(NotificationChannelInvalidNotifike);
    public const string NotificationChannelPasswordRequired = nameof(NotificationChannelPasswordRequired);
    public const string NotificationChannelProjectNotFound = nameof(NotificationChannelProjectNotFound);
    public const string NotificationChannelProjectNotAllowed = nameof(NotificationChannelProjectNotAllowed);
    public const string NotificationChannelEncryptionKeyMissing = nameof(NotificationChannelEncryptionKeyMissing);
    public const string AuditForwarderNotFound = nameof(AuditForwarderNotFound);
    public const string AuditForwarderNameTaken = nameof(AuditForwarderNameTaken);
    public const string AuditForwarderInvalidName = nameof(AuditForwarderInvalidName);
    public const string AuditForwarderInvalidType = nameof(AuditForwarderInvalidType);
    public const string AuditForwarderSettingsRequired = nameof(AuditForwarderSettingsRequired);
    public const string AuditForwarderInvalidSyslog = nameof(AuditForwarderInvalidSyslog);
    public const string AuditForwarderInvalidUrl = nameof(AuditForwarderInvalidUrl);
    public const string AuditForwarderInvalidHeader = nameof(AuditForwarderInvalidHeader);
    public const string AuditForwarderEncryptionKeyMissing = nameof(AuditForwarderEncryptionKeyMissing);
    public const string ApprovalLinkUnusable = nameof(ApprovalLinkUnusable);
    public const string ApprovalLinkNotAllowed = nameof(ApprovalLinkNotAllowed);
    public const string ApprovalLinkSignInRequired = nameof(ApprovalLinkSignInRequired);
    public const string SetupTokenInvalid = nameof(SetupTokenInvalid);
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
}
