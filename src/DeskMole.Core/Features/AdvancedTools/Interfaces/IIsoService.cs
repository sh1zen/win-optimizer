using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.AdvancedTools.Interfaces;

public interface IIsoService
{
    Task<bool> ValidateIsoFileAsync(string isoPath);

    Task<bool> ExtractIsoAsync(
        string isoPath,
        string workingDirectory,
        IProgress<TaskProgressDetail>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Builds and checks a temporary ISO before publishing it; failures and cancellation preserve the destination.</summary>
    Task<bool> CreateIsoAsync(
        string workingDirectory,
        string outputPath,
        IProgress<TaskProgressDetail>? progress = null,
        CancellationToken cancellationToken = default);

}
