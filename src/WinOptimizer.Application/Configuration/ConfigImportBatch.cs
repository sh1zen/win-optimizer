using WinOptimizer.Core.Features.Common.Interfaces;

namespace WinOptimizer.Application.Configuration;

/// <summary>Groups direct and reviewed imports into a single change history entry.</summary>
internal sealed class ConfigImportBatch : IDisposable
{
    private readonly IConfigImportState _state;
    private readonly IConfigImportOverlayService _overlay;
    private readonly IDisposable _batch;

    public ConfigImportBatch(IConfigImportState state, IConfigImportOverlayService overlay,
        ILocalizationService localization, IChangeHistoryService history)
    {
        _state = state;
        _overlay = overlay;
        overlay.ShowOverlay(localization.GetString("Config_Import_Status_Applying")
            ?? "Sit back, relax and watch while win-optimizer enhances Windows with your desired settings...");

        state.IsActive = true;
        state.ImportSuppliesPowerValues = false;
        var label = localization.GetString("ChangeHistory_ConfigImport");
        var source = state.SourceName;
        _batch = history.BeginBatch(string.IsNullOrEmpty(source) ? label : $"{label} ({source})");
    }

    public void Dispose()
    {
        _state.IsActive = false;
        _state.ImportSuppliesPowerValues = false;
        _batch.Dispose();
        _overlay.HideOverlay();
    }
}
