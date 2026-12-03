using Microsoft.EntityFrameworkCore;
using Milvasoft.Attributes.Annotations;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Domain;

/// <summary>
/// Entity of the Users table.
/// </summary>
[Table(TableNames.UserSessions)]
[Index(nameof(UserName), nameof(DeviceId))]
[DontIndexCreationDate]
public class UserSession : AuditableEntity<long>
{
    /// <summary>
    /// Gets or sets the user name.
    /// </summary>
    public string UserName { get; set; }

    /// <summary>
    /// SHA-256 hash (lower case hex) of the access token. The token itself is never stored, see <see cref="HashToken"/>.
    /// </summary>
    public string AccessToken { get; set; }

    /// <summary>
    /// SHA-256 hash (lower case hex) of the refresh token. The token itself is never stored, see <see cref="HashToken"/>.
    /// </summary>
    public string RefreshToken { get; set; }

    /// <summary>
    /// Gets or sets the expiry date.
    /// </summary>
    public DateTime ExpiryDate { get; set; }

    /// <summary>
    /// Gets or sets the device ID.
    /// </summary>
    public string DeviceId { get; set; }

    /// <summary>
    /// Gets or sets the Ip address.
    /// </summary>
    public string IpAddress { get; set; }

    /// <summary>
    /// Related user id.
    /// </summary>
    [ForeignKey(nameof(User))]
    public int UserId { get; set; }

    /// <summary>
    /// Navigation property of user relation.
    /// </summary>
    public virtual User User { get; set; }

    /// <summary>
    /// Hashes a session token for storage and lookup. A database read must not hand out working tokens.
    /// </summary>
    /// <param name="token"></param>
    /// <returns>SHA-256 of the UTF-8 bytes as lower case hex, or null for an empty token.</returns>
    public static string HashToken(string token) => string.IsNullOrEmpty(token) ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// Whether <paramref name="token"/> is the token whose hash is <paramref name="storedHash"/>. False when either is empty.
    /// </summary>
    /// <param name="storedHash"></param>
    /// <param name="token"></param>
    public static bool TokenMatches(string storedHash, string token) => !string.IsNullOrEmpty(storedHash) && storedHash == HashToken(token);

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
    public static class Conditions
    {
        public static Expression<Func<UserSession, bool>> CurrentSession(string userName, string deviceId) => s => s.UserName == userName && s.DeviceId == deviceId;
        public static Expression<Func<UserSession, bool>> DeleteAllSessions(string userName) => s => s.UserName == userName;
    }

    public static class Projections
    {
        public static Expression<Func<UserSession, UserSession>> CurrentSession { get; } = s => new UserSession
        {
            Id = s.Id,
            AccessToken = s.AccessToken,
            RefreshToken = s.RefreshToken,
            UserName = s.UserName,
            UserId = s.UserId,
            DeviceId = s.DeviceId,
            CreationDate = s.CreationDate,
            ExpiryDate = s.ExpiryDate,
            IpAddress = s.IpAddress,
        };
    }
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
}
