namespace DeskMole.Core.Features.Common.Interfaces;

public interface IGlobalSettingsPreloader
{
    Task PreloadAllSettingsAsync();
    bool IsPreloaded { get; }
}
