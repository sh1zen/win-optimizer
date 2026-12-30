using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.Extensions;

/// <summary>Reconciles the current user's Notch logon task.</summary>
public interface INotchStartupService
{
    Task<OperationResult> ApplyAsync(bool enabled);
}
