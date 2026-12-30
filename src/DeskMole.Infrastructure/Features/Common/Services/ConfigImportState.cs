using DeskMole.Core.Features.Common.Interfaces;

namespace DeskMole.Infrastructure.Features.Common.Services;

public class ConfigImportState : IConfigImportState
{
    public bool IsActive { get; set; }
    public string? SourceName { get; set; }
    public bool ImportSuppliesPowerValues { get; set; }
}
