using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// How a project uses a connector: where it goes and which secrets it sends. Jobs use it by name.
/// </summary>
/// <remarks>
/// No secret is stored here: <see cref="Secrets"/> names the <see cref="ProjectSecret"/>s of the same project.
/// </remarks>
[Table(TableNames.ConnectorConnections)]
[Index(nameof(ProjectId), nameof(Name), IsUnique = true)]
public class ConnectorConnection : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project. Connection names are unique within a project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name jobs use. Stored lower case, so it is case-insensitive. Cannot change.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// What the connection is for.
    /// </summary>
    [MaxLength(500)]
    public string Description { get; set; }

    /// <summary>
    /// Key of the connector, built-in or imported. Cannot change.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string ConnectorKey { get; set; }

    /// <summary>
    /// Where requests go. Empty uses the address of a built-in connector.
    /// </summary>
    [MaxLength(500)]
    public string BaseUrl { get; set; }

    /// <summary>
    /// Key of the authentication scheme.
    /// </summary>
    [MaxLength(100)]
    public string Auth { get; set; }

    /// <summary>
    /// Settings by name.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public Dictionary<string, string> Settings { get; set; } = [];

    /// <summary>
    /// Names of project secrets by slot.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public Dictionary<string, string> Secrets { get; set; } = [];

    /// <summary>
    /// A disabled connection is refused wherever it is used.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// For an OAuth 2 sign-in: the account that signed in, such as an e-mail address or a page name.
    /// </summary>
    [MaxLength(200)]
    public string AccountName { get; set; }

    /// <summary>
    /// For an OAuth 2 sign-in: why the token could not be refreshed, until someone signs in again. Null when it works.
    /// </summary>
    [MaxLength(500)]
    public string SignInError { get; set; }
}
