using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Fulow.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace Fulow.Domain;

/// <summary>
/// An app: a page built from components (texts, forms, buttons, tables, charts, key/value values, run lists) that start
/// workflows of the project and show their results. Published at <c>/a/{token}</c>; the token is kept as a hash and, encrypted, for the dashboard.
/// </summary>
[Table(TableName)]
[Index(nameof(TokenHash), IsUnique = true)]
[Index(nameof(ProjectId), nameof(Name), IsUnique = true)]
public class FulowApp : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>Name of the table.</summary>
    public const string TableName = "Apps";

    /// <summary>Id of the owning project.</summary>
    public int ProjectId { get; set; }

    /// <summary>Name, unique in the project.</summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>What the app is for.</summary>
    [MaxLength(1000)]
    public string Description { get; set; }

    /// <summary>The components and their settings, as JSON.</summary>
    [Column(TypeName = "jsonb")]
    public string Definition { get; set; }

    /// <summary>Who may open it, and from which sites it may be embedded, as JSON.</summary>
    [Column(TypeName = "jsonb")]
    public string Settings { get; set; }

    /// <summary>Who may open the published app.</summary>
    public AppAccess Access { get; set; } = AppAccess.Public;

    /// <summary>Whether the address answers. An app that is not published is seen only in the dashboard.</summary>
    public bool IsPublished { get; set; }

    /// <summary>SHA-256 of the token of its address, in hex. The address is found by it.</summary>
    [MaxLength(64)]
    public string TokenHash { get; set; }

    /// <summary>
    /// The token, encrypted with the database secret key, so that the dashboard can show the address again. Empty when
    /// no key is configured or the app was made before addresses were kept; a new address fills it.
    /// </summary>
    public string TokenCipher { get; set; }

    /// <summary>Id of the key that encrypted <see cref="TokenCipher"/>.</summary>
    [MaxLength(100)]
    public string TokenKeyId { get; set; }

    /// <summary>When it was last published.</summary>
    public DateTime? PublishedAt { get; set; }
}

/// <summary>
/// Who may open a published app.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppAccess
{
    /// <summary>Anyone with the address.</summary>
    Public = 0,

    /// <summary>Users signed in to this Fulow.</summary>
    SignedIn = 1,

    /// <summary>Signed-in users with one of the app's roles, in the whole instance or in the app's project.</summary>
    Roles = 2,
}
