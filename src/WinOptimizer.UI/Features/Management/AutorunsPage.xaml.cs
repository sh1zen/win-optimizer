using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using WinOptimizer.UI.Features.Common.Helpers;
using WinOptimizer.UI.Features.Customize.Interfaces;
using WinOptimizer.UI.Features.Management.ViewModels;

namespace WinOptimizer.UI.Features.Management;

/// <summary>Loads startup controls on entry and binds mode changes to consent-gated inventory loading.</summary>
public sealed partial class AutorunsPage : Page
{
    private readonly IProgramIconSource _icons;

    public AutorunsViewModel ViewModel { get; }
    public AutorunsPage() : this(App.Services.GetRequiredService<AutorunsViewModel>(), App.Services.GetRequiredService<IProgramIconSource>()) { }
    public AutorunsPage(AutorunsViewModel viewModel, IProgramIconSource icons)
    {
        ViewModel = viewModel;
        _icons = icons;
        InitializeComponent();
        PopupHandler.AttachMenu(ActionsButton, ["WindowsStartupSettings", "ClearStartupFilters"], FlyoutPlacementMode.Top);
        SizeChanged += (_, args) => UpdateViewport(args.NewSize.Width, args.NewSize.Height);
        Loaded += async (_, _) =>
        {
            UpdateViewport(ActualWidth, ActualHeight);
            await ViewModel.LoadAsync();
        };
    }

    private async void EntriesList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is AutorunRow row) await row.LoadAppIconAsync(_icons);
    }

    private async void EntriesList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (args.AddedItems.FirstOrDefault() is AutorunRow row) await row.LoadAppIconAsync(_icons);
    }

    /// <summary>Bounds the wide layout so the inventory and details can scroll within the window.</summary>
    private void UpdateViewport(double width, double height)
    {
        var wide = width >= 1000;
        // Keep the toolbar and a usable inventory on short windows via the outer scrollbar.
        PageRoot.Height = wide ? Math.Max(600, height) : double.NaN;
        VisualStateManager.GoToState(this, wide ? "Wide" : "Narrow", false);
    }

    /// <summary>Keeps the switch on the scanned state until the user confirms and the scan finishes.</summary>
    private async void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        var toggle = (ToggleSwitch)sender;
        var requested = toggle.IsOn;
        if (requested == ViewModel.SelectedEnabled) return;

        toggle.IsOn = ViewModel.SelectedEnabled;
        var action = requested ? ViewModel.EnableCommand : ViewModel.DisableCommand;
        if (action.CanExecute(null)) await action.ExecuteAsync(null);
    }
}
