using Microsoft.UI.Xaml.Controls;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.UI.Features.SoftwareApps.ViewModels;

namespace DeskMole.UI.Features.SoftwareApps;

/// <summary>Persistent selected-backup recovery with an explicit confirmation and mutation close guard.</summary>
public sealed partial class UninstallBackupsControl : UserControl, ICustomDialogContentState
{
    public UninstallBackupsViewModel ViewModel { get; }
    public bool CanClose => ViewModel.CanClose;
    public UninstallBackupsControl(UninstallBackupsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }
}
