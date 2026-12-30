using DeskMole.UI.Features.Common.Interfaces;

namespace DeskMole.UI.Features.Customize.Interfaces;

/// <summary>
/// Marker interface identifying a feature ViewModel that belongs to the Customize page.
/// Enables <see cref="IEnumerable{ICustomizationFeatureViewModel}"/> injection via DI.
/// </summary>
public interface ICustomizationFeatureViewModel : ISettingsFeatureViewModel
{
}
