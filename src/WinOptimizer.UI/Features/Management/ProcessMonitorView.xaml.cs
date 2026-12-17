using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinOptimizer.UI.Features.Common.Controls;
using WinOptimizer.UI.Features.Management.ViewModels;

namespace WinOptimizer.UI.Features.Management;

/// <summary>Hosts process sampling and ETW observation while the Task Manager tab is attached.</summary>
public sealed partial class ProcessMonitorView : UserControl
{
    public ProcessMonitorViewModel ViewModel { get; }
    public TaskManagerPerformance Performance { get; }
    internal bool FocusSearchOnLoad { get; set; }

    public ProcessMonitorView(ProcessMonitorViewModel viewModel, TaskManagerPerformance performance)
    {
        ViewModel = viewModel;
        Performance = performance;
        InitializeComponent();
        DetailsTabs.SelectionChanged += async (_, _) =>
            await ViewModel.SetFilesTabActiveAsync(ReferenceEquals(DetailsTabs.SelectedItem, OpenFilesTab));
        PageRoot.Height = 1200;
        SizeChanged += (_, args) => UpdateViewport(args.NewSize.Width, args.NewSize.Height);
        PerformanceStrip.SizeChanged += (_, _) => UpdateViewport(ActualWidth, ActualHeight);
        Loaded += async (_, _) =>
        {
            UpdateViewport(ActualWidth, ActualHeight);
            if (FocusSearchOnLoad)
            {
                FocusSearchOnLoad = false;
                SearchBox.Focus(FocusState.Programmatic);
            }
            await ViewModel.ActivateAsync();
        };
        Unloaded += async (_, _) => await ViewModel.DeactivateAsync();
    }
    private Visibility ShowText(string text) => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Uses the actual content width, including the space consumed by the application sidebar.</summary>
    private void UpdateViewport(double width, double height)
    {
        var wide = width >= 1000;
        if (PerformanceStrip.ItemsPanelRoot is UniformWrapPanel cards)
            cards.MaxColumns = wide ? 5 : width >= 620 ? 3 : 2;
        PageRoot.Height = Math.Max((wide ? 650 : 1120) + PerformanceStrip.ActualHeight, height);
        Inspector.Height = wide ? double.NaN : 600;
        VisualStateManager.GoToState(this, wide ? "Wide" : "Narrow", false);
    }

    private void ProcessListSizeChanged(object sender, SizeChangedEventArgs e) =>
        ProcessTable.Width = Math.Max(ProcessTable.MinWidth, e.NewSize.Width);

    private async void ProcessesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (e.AddedItems.FirstOrDefault() is ProcessDisplayRow row) await ViewModel.SelectAsync(row); }

    private async void ProcessesList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ProcessDisplayRow row)
            await ViewModel.LoadAppIconAsync(row);
    }

    private void ExpandProcess_Click(object sender, RoutedEventArgs e)
    { if (sender is FrameworkElement { DataContext: ProcessDisplayRow row }) ViewModel.ToggleExpanded(row); }
}
