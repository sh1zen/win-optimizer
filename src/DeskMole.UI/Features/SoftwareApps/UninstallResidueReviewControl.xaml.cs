using Microsoft.UI.Xaml.Controls;
using DeskMole.UI.Features.SoftwareApps.ViewModels;

namespace DeskMole.UI.Features.SoftwareApps;

/// <summary>Hierarchical registry/path review with a lifetime guard during selected-resource mutations.</summary>
public sealed partial class UninstallResidueReviewControl : UserControl
{
    public UninstallResidueViewModel ViewModel { get; }
    public UninstallResidueReviewControl(UninstallResidueViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }
}
