using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Navigation;
using WinOptimizer.UI.Features.Drivers.ViewModels;
using WinOptimizer.UI.Helpers;

namespace WinOptimizer.UI.Features.Drivers;

/// <summary>Hosts driver review and cancels work when navigation leaves.</summary>
public sealed partial class DriversPage : Page
{
    public DriversViewModel ViewModel { get; }

    public DriversPage() : this(App.Services.GetRequiredService<DriversViewModel>()) { }

    internal DriversPage(DriversViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += Page_Loaded;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnReportChanged;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnReportChanged;
        EnsureResultsView();
        try { await StartupUiCoordinator.RunAfterFirstRenderAsync(this, ViewModel.InitializeAsync); }
        catch (OperationCanceledException) { }
    }

    private void OnReportChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DriversViewModel.HasReport)) EnsureResultsView();
    }

    private void EnsureResultsView()
    {
        if (ViewModel.HasReport && ResultsPanel.Child is null)
            ResultsPanel.Child = new DriverResultsView(ViewModel);
    }

    /// <summary>Adapts actions and category navigation to the available page width.</summary>
    private void LayoutRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 860;
        WideLayoutTrigger.IsActive = wide;
        CompactLayoutTrigger.IsActive = !wide;
        CoverageToggleLabel.Visibility = e.NewSize.Width >= 590 ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) { ViewModel.Dispose(); base.OnNavigatedFrom(e); }
}
