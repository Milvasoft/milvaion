using Milvasoft.Components.CQRS.Command;

namespace Milvaion.Application.Features.Account.UpdateLanguage;

/// <summary>
/// Saves the panel language of the signed-in user.
/// </summary>
public record UpdateAccountLanguageCommand : ICommand
{
    /// <summary>
    /// One of the supported cultures (en-US, tr-TR, ja-JP, zh-CN, fr-FR).
    /// </summary>
    public string Language { get; set; }
}
