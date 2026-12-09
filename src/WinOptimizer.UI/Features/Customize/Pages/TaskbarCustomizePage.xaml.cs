using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WinOptimizer.UI.Features.Customize.ViewModels;

namespace WinOptimizer.UI.Features.Customize.Pages;

/// <summary>
/// Detail page for Taskbar customization settings.
/// </summary>
public sealed partial class TaskbarCustomizePage : Page
{
    private Window? _window;

    public CustomizeViewModel ViewModel { get; }

    public TaskbarCustomizePage()
    {
        this.InitializeComponent();
        ViewModel = App.Services.GetRequiredService<CustomizeViewModel>();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // Apply search filter if passed as parameter
        if (e.Parameter is string searchText && !string.IsNullOrWhiteSpace(searchText))
        {
            ViewModel.SearchText = searchText;
        }

        // Lightweight refresh: re-read setting states from the system
        _ = ViewModel.TaskbarViewModel.RefreshSettingStatesAsync();
        _window = App.MainWindow;
        if (_window is not null) _window.Activated += OnWindowActivated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_window is not null) _window.Activated -= OnWindowActivated;
        _window = null;
        base.OnNavigatedFrom(e);
    }

    private async void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
            await ViewModel.TaskbarViewModel.RefreshSettingStatesAsync();
    }
}
