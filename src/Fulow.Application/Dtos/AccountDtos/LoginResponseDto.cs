using Fulow.Application.Dtos.UIDtos.MenuItemDtos;
using Fulow.Application.Dtos.UIDtos.PageDtos;
using Milvasoft.Attributes.Annotations;
using Milvasoft.Identity.Concrete;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Serialization;

namespace Fulow.Application.Dtos.AccountDtos;

/// <summary>
/// Response object for login operation.
/// </summary>
[Translate]
[ExcludeFromMetadata]
public class LoginResponseDto : FulowBaseDto<int>, IHasActiviyLogDecision
{
    /// <summary>
    /// Token information of the user.
    /// </summary>
    [LogMasked]
    public MilvaToken Token { get; set; }

    /// <summary>
    /// The password was right, and a code of the authenticator app is needed too. There is no token yet: send the login
    /// again with the code.
    /// </summary>
    public bool TwoFactorRequired { get; set; }

    /// <summary>
    /// Nobody signed in yet when a code is asked for.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public bool ShouldLogActivity { get => !TwoFactorRequired; set { } }

    /// <summary>
    /// Accessible menu items of the user.
    /// </summary>
    public List<MenuItemDto> AccessibleMenuItems { get; set; }

    /// <summary>
    /// Page informations.
    /// </summary>
    public List<PageDto> PageInformations { get; set; }
}
