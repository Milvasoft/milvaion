using Milvaion.Application.Dtos.UIDtos.MenuItemDtos;
using Milvaion.Application.Dtos.UIDtos.PageDtos;
using Milvasoft.Attributes.Annotations;
using Milvasoft.Identity.Concrete;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Dtos.AccountDtos;

/// <summary>
/// Response object for login operation.
/// </summary>
[Translate]
[ExcludeFromMetadata]
public class LoginResponseDto : MilvaionBaseDto<int>
{
    /// <summary>
    /// Token information of the user.
    /// </summary>
    [LogMasked]
    public MilvaToken Token { get; set; }

    /// <summary>
    /// Accessible menu items of the user.
    /// </summary>
    public List<MenuItemDto> AccessibleMenuItems { get; set; }

    /// <summary>
    /// Page informations.
    /// </summary>
    public List<PageDto> PageInformations { get; set; }
}
