using DeskMole.Core.Features.Common.Constants;
using DeskMole.Core.Features.Common.Events;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.UI.Features.Common.Interfaces;
using DeskMole.UI.Features.Customize.Interfaces;
using DeskMole.UI.Features.Optimize.ViewModels;
using ISettingsLoadingService = DeskMole.UI.Features.Common.Interfaces.ISettingsLoadingService;

namespace DeskMole.UI.Features.Customize.ViewModels;

public partial class ExplorerCustomizationsViewModel : BaseSettingsFeatureViewModel, ICustomizationFeatureViewModel
{
    public ExplorerCustomizationsViewModel(
        ISettingsLoadingService settingsLoadingService,
        ILogService logService,
        ILocalizationService localizationService,
        IDispatcherService dispatcherService,
        IEventBus eventBus,
        IApplicationModeService applicationModeService)
        : base(settingsLoadingService, logService, localizationService, dispatcherService, eventBus, applicationModeService)
    {
    }

    public override string ModuleId => FeatureIds.ExplorerCustomization;

    protected override string GetDisplayNameKey() => "Feature_Explorer_Name";
}
