using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DeskMole.Application.AdvancedTools.Experimental;
using DeskMole.Core.Features.AdvancedTools.Experimental;
using DeskMole.Application.Configuration;
using DeskMole.Application.Updates;
using DeskMole.Core.Features.Common.Interfaces;

namespace DeskMole.Application.Extensions.DI;

/// <summary>Registers application workflows independently of Windows and UI implementations.</summary>
public static class ApplicationServicesExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddSingleton<IConfigExportService, ConfigExportService>();
        services.AddSingleton<IExperimentalFeatures, ExperimentalFeaturesService>();
        services.AddSingleton<IConfigLoadService, ConfigLoadService>();
        services.AddSingleton<IConfigApplicationExecutionService, ConfigApplicationExecutionService>();
        services.AddSingleton<IConfigReviewOrchestrationService, ConfigReviewOrchestrationService>();
        services.AddSingleton<IConfigurationService, ConfigurationService>();
        services.AddSingleton<IActivityJournalService, DeskMole.Application.Journal.ActivityJournalService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IBackgroundUpdateCheckService, BackgroundUpdateCheckService>();
        services.AddSingleton<DeskMole.Core.Features.SoftwareApps.Interfaces.IAppUninstallWorkflow,
            DeskMole.Application.SoftwareApps.AppUninstallWorkflow>();
        return services;
    }
}
