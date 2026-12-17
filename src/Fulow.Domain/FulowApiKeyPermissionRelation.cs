using Milvasoft.Core.EntityBases.Concrete;
using System.ComponentModel.DataAnnotations.Schema;

namespace Fulow.Domain;

/// <summary>
/// Entity of the FulowApiKeyPermissionRelations table.
/// </summary>
[Table(TableNames.FulowApiKeyPermissionRelations)]
public class FulowApiKeyPermissionRelation : BaseEntity<int>
{
    /// <summary>
    /// ID of the api key.
    /// </summary>
    [ForeignKey(nameof(FulowApiKey))]
    public int FulowApiKeyId { get; set; }

    /// <summary>
    /// ID of the permission.
    /// </summary>
    [ForeignKey(nameof(Permission))]
    public int PermissionId { get; set; }

    /// <summary>
    /// Navigation property of api key relation.
    /// </summary>
    public virtual FulowApiKey FulowApiKey { get; set; }

    /// <summary>
    /// Navigation property of Permission relation.
    /// </summary>
    public virtual Permission Permission { get; set; }
}
