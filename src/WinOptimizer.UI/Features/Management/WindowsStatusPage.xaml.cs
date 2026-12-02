using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.UI.Features.Management.ViewModels;

namespace WinOptimizer.UI.Features.Management;

/// <summary>Shows servicing actions and retained results without starting maintenance on entry.</summary>
public sealed partial class WindowsStatusPage : Page
{
    public WindowsStatusViewModel ViewModel { get; }
    public WindowsStatusPage() : this(App.Services.GetRequiredService<WindowsStatusViewModel>()) { }
    public WindowsStatusPage(WindowsStatusViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        await ViewModel.ReadRepairVerificationAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        base.OnNavigatedFrom(e);
    }

    /// <summary>Opens Results when diagnosis starts or when another operation produces a report.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.IsDiagnosing) && ViewModel.IsDiagnosing ||
            e.PropertyName == nameof(ViewModel.Report) && ViewModel.Report is not
                { Request.Action: WindowsServicingAction.AnalyzeStore, State: WindowsServicingState.Completed })
            OpenReport();
    }

    private void ReviewReport_Click(object sender, RoutedEventArgs e) => OpenReport();

    private void OpenReport()
    {
        if ((ViewModel.IsDiagnosing || ViewModel.HasReport) && Frame is { } frame && ReferenceEquals(frame.Content, this))
            frame.Navigate(typeof(WindowsStatusResultsPage));
    }

    /// <summary>Places the Diagnose button alongside the introduction when there is enough space.</summary>
    private void LayoutRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 760;
        WideLayoutTrigger.IsActive = wide;
        CompactLayoutTrigger.IsActive = !wide;
    }
}
