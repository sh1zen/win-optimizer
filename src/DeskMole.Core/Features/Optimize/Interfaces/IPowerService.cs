using DeskMole.Core.Features.Optimize.Models;

namespace DeskMole.Core.Features.Optimize.Interfaces;

public interface IPowerService
{
    Task<PowerPlan?> GetActivePowerPlanAsync();
    Task<bool> DeletePowerPlanAsync(string powerPlanGuid);
}
