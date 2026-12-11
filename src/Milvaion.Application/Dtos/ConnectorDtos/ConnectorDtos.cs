using Milvaion.Application.Connectors;
using Milvasoft.Attributes.Annotations;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.ConnectorDtos;

/// <summary>
/// A connector of the catalog.
/// </summary>
[ExcludeFromMetadata]
public class ConnectorDto
{
    /// <summary>Whether it comes with Milvaion.</summary>
    public bool IsBuiltIn { get; set; }

    /// <summary>Every version there is, newest first.</summary>
    public List<int> Versions { get; set; }

    /// <summary>The newest version.</summary>
    public ConnectorDefinition Definition { get; set; }
}

/// <summary>
/// A connection as listed. Holds the names of secrets, never their values.
/// </summary>
[Translate]
[ExcludeFromMetadata]
public class ConnectorConnectionListDto : MilvaionBaseDto<Guid>
{
    /// <summary>Name jobs use.</summary>
    public string Name { get; set; }

    /// <summary>What the connection is for.</summary>
    public string Description { get; set; }

    /// <summary>Key of the connector.</summary>
    public string ConnectorKey { get; set; }

    /// <summary>Where requests go. Empty uses the address of a built-in connector.</summary>
    public string BaseUrl { get; set; }

    /// <summary>Key of the authentication scheme.</summary>
    public string Auth { get; set; }

    /// <summary>Settings by name.</summary>
    public Dictionary<string, string> Settings { get; set; }

    /// <summary>Names of project secrets by slot.</summary>
    public Dictionary<string, string> Secrets { get; set; }

    /// <summary>Whether the connection can be used.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>For an OAuth 2 sign-in: the account that signed in.</summary>
    public string AccountName { get; set; }

    /// <summary>For an OAuth 2 sign-in: why the token cannot be refreshed. Null when it works.</summary>
    public string SignInError { get; set; }

    /// <summary>Who created and last changed the connection, and when.</summary>
    public AuditDto<Guid> AuditInfo { get; set; }

    /// <summary>Projection from the entity.</summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<ConnectorConnection, ConnectorConnectionListDto>> Projection { get; } = c => new ConnectorConnectionListDto
    {
        Id = c.Id,
        Name = c.Name,
        Description = c.Description,
        ConnectorKey = c.ConnectorKey,
        BaseUrl = c.BaseUrl,
        Auth = c.Auth,
        Settings = c.Settings,
        Secrets = c.Secrets,
        IsEnabled = c.IsEnabled,
        AccountName = c.AccountName,
        SignInError = c.SignInError,
        AuditInfo = new AuditDto<Guid>(c)
    };
}

/// <summary>
/// What the caller may do on the connectors page.
/// </summary>
public class ConnectorSettingsDto
{
    /// <summary>Whether the caller may decide which secret goes where.</summary>
    public bool CanChooseSecretTarget { get; set; }

    /// <summary>The OAuth providers this server has a client for, such as google and meta.</summary>
    public List<string> OAuthProviders { get; set; } = [];

    /// <summary>The address to register at an OAuth provider; null when it is the address the sign-in starts on.</summary>
    public string OAuthCallbackUrl { get; set; }
}
