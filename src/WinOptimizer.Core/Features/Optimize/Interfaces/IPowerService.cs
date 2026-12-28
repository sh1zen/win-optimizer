using WinOptimizer.Core.Features.Optimize.Models;

namespace WinOptimizer.Core.Features.Optimize.Interfaces;

public interface IPowerService
{
    Task<PowerPlan?> GetActivePowerPlanAsync();
    Task<bool> DeletePowerPlanAsync(string powerPlanGuid);
}
