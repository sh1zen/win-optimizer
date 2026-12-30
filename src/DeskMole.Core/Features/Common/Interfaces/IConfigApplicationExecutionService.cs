using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.Common.Interfaces;

public interface IConfigApplicationExecutionService
{
    Task ExecuteConfigImportAsync(UnifiedConfigurationFile config, ImportOptions options);
    Task ApplyConfigurationWithOptionsAsync(
        UnifiedConfigurationFile config,
        List<string> selectedSections,
        ImportOptions options);
}
