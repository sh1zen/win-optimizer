using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Application.Configuration;

/// <summary>Captures app selection or installed state in the configuration boundary format.</summary>
public interface IConfigurationAppSource
{
    Task<ConfigSection> GetWindowsAppsAsync(bool useInstalledStatus);
    Task<ConfigSection> GetExternalAppsAsync();
}
