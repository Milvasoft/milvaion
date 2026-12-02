using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Attributes.Annotations;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// Entity of the Roles table.
/// </summary>
[Table(TableNames.Roles)]
[Index(nameof(Name), nameof(IsDeleted), nameof(DeletionDate), IsUnique = true)]
[DontIndexCreationDate]
public class Role : FullAuditableEntity<int>
{
    /// <summary>
    /// Name of the role.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// Where this role is owned. <see cref="ExternalProvider.Local"/> roles are managed entirely in
    /// Milvaion. Roles provisioned from an identity provider are owned there: their name mirrors the
    /// external group and cannot be renamed here, but their permission set is assigned in Milvaion.
    /// </summary>
    public ExternalProvider Provider { get; set; } = ExternalProvider.Local;

    /// <summary>
    /// The provider a mirrored role belongs to: the authority of an OIDC provider, or the host of a directory. A group of
    /// the same name at another provider is another group and does not get this role. Null for local roles, and for roles
    /// mirrored before there could be several providers, which belong to the configured one.
    /// </summary>
    [MaxLength(512)]
    public string ExternalOwner { get; set; }

    /// <summary>
    /// Where the role applies. Instance roles are assigned to users directly; project roles are assigned through
    /// <see cref="ProjectMembership"/> and apply only in that project.
    /// </summary>
    public RoleScope Scope { get; set; } = RoleScope.Instance;

    /// <summary>
    /// Navigation property of users relation.
    /// </summary>
    [CascadeOnDelete]
    public virtual List<UserRoleRelation> UserRoleRelations { get; set; }

    /// <summary>
    /// Navigation property of permission relation.
    /// </summary>
    [CascadeOnDelete]
    public virtual List<RolePermissionRelation> RolePermissionRelations { get; set; }
}
