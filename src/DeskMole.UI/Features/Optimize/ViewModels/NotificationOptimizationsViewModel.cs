using DeskMole.Core.Features.Common.Constants;
using DeskMole.Core.Features.Common.Events;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.UI.Features.Common.Interfaces;
using DeskMole.UI.Features.Optimize.Interfaces;
namespace DeskMole.UI.Features.Optimize.ViewModels;

public partial class NotificationOptimizationsViewModel : BaseSettingsFeatureViewModel, IOptimizationFeatureViewModel
{
    public override string ModuleId => FeatureIds.Notifications;

    protected override string GetDisplayNameKey() => "Feature_Notifications_Name";

    public NotificationOptimizationsViewModel(
        ISettingsLoadingService settingsLoadingService,
        ILogService logService,
        ILocalizationService localizationService,
        IDispatcherService dispatcherService,
        IEventBus eventBus,
        IApplicationModeService applicationModeService)
        : base(settingsLoadingService, logService, localizationService, dispatcherService, eventBus, applicationModeService)
    {
    }
}
