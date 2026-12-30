using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Common.Models;
using DeskMole.UI.Features.SoftwareApps.ViewModels;

namespace DeskMole.UI.Features.SoftwareApps.Services;

/// <summary>
/// Provides the current Windows app selection to Autounattend and the WIM workflow.
/// </summary>
public class SelectedAppsProvider : ISelectedAppsProvider
{
    private readonly WindowsAppsViewModel _windowsAppsViewModel;

    public SelectedAppsProvider(WindowsAppsViewModel windowsAppsViewModel)
    {
        _windowsAppsViewModel = windowsAppsViewModel;
    }

    public async Task<IReadOnlyList<ConfigurationItem>> GetSelectedWindowsAppsAsync()
    {
        if (!_windowsAppsViewModel.IsInitialized)
            await _windowsAppsViewModel.LoadItemsAsync();

        return _windowsAppsViewModel.Items
            .Where(item => item.IsSelected)
            .Select(WindowsAppConfigurationMapper.CreateItem).ToList();
    }
}
