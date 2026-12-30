using System.Collections.ObjectModel;
using DeskMole.Core.Features.Common.Enums;
using DeskMole.Core.Features.Common.Events;
using DeskMole.Core.Features.Common.Events.UI;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Common.Models;
using DeskMole.UI.Features.Common.Interfaces;
using DeskMole.UI.Features.Optimize.ViewModels;

namespace DeskMole.UI.Features.Common.Services;

public class SettingsLoadingService : ISettingsLoadingService
{
    private readonly ISystemSettingsDiscoveryService _discoveryService;
    private readonly IEventBus _eventBus;
    private readonly ILogService _logService;
    private readonly IInitializationService _initializationService;
    private readonly IComboBoxResolver _comboBoxResolver;
    private readonly ISettingPreparationPipeline _preparationPipeline;
    private readonly ISettingViewModelFactory _viewModelFactory;

    public SettingsLoadingService(
        ISystemSettingsDiscoveryService discoveryService,
        IEventBus eventBus,
        ILogService logService,
        IInitializationService initializationService,
        IComboBoxResolver comboBoxResolver,
        ISettingPreparationPipeline preparationPipeline,
        ISettingViewModelFactory viewModelFactory)
    {
        _discoveryService = discoveryService;
        _eventBus = eventBus;
        _logService = logService;
        _initializationService = initializationService;
        _comboBoxResolver = comboBoxResolver;
        _preparationPipeline = preparationPipeline;
        _viewModelFactory = viewModelFactory;
    }

    public async Task<ObservableCollection<SettingItemViewModel>> LoadConfiguredSettingsAsync(
        string featureModuleId,
        string progressMessage,
        ISettingsFeatureViewModel? parentViewModel = null)
    {
        try
        {
            _logService.Log(LogLevel.Info, $"[SettingsLoadingService] Starting to load settings for '{featureModuleId}'");
            _initializationService.StartFeatureInitialization(featureModuleId);

            var settingsList = _preparationPipeline.PrepareSettings(featureModuleId);

            var settingViewModels = new ObservableCollection<SettingItemViewModel>();

            _logService.Log(LogLevel.Debug, $"Getting batch states for {settingsList.Count} settings in {featureModuleId}");
            // Registry batches can run synchronously before discovery reaches its first await.
            var batchStates = await Task.Run(() => _discoveryService.GetSettingStatesAsync(settingsList));

            // Resolve combo box values for Selection type settings
            await ResolveComboBoxStatesAsync(settingsList, batchStates);

            // Create ViewModels for all settings (skip settings whose backing resource doesn't exist)
            var createViewModel = _viewModelFactory.BeginPageLoad();
            foreach (var setting in settingsList)
            {
                if (batchStates.TryGetValue(setting.Id, out var settingState) && !settingState.Success)
                {
                    _logService.Log(LogLevel.Debug, $"Skipping setting '{setting.Id}': {settingState.ErrorMessage}");
                    continue;
                }

                var viewModel = await createViewModel(setting, settingState ?? new SettingStateResult(), parentViewModel);
                viewModel.UpdateVisibility(string.Empty);
                settingViewModels.Add(viewModel);
            }

            // Publish tooltip updates from the already-read state data (no second registry read)
            foreach (var kvp in batchStates)
            {
                if (kvp.Value.TooltipData != null)
                {
                    _eventBus.Publish(new TooltipUpdatedEvent(kvp.Key, kvp.Value.TooltipData));
                }
            }
            _logService.Log(LogLevel.Info, $"[SettingsLoadingService] Finished loading {settingViewModels.Count} settings for '{featureModuleId}'");
            _initializationService.CompleteFeatureInitialization(featureModuleId);

            return settingViewModels;
        }
        catch (Exception ex)
        {
            _initializationService.CompleteFeatureInitialization(featureModuleId);
            _logService.Log(LogLevel.Error, $"Error loading settings for {featureModuleId}: {ex.Message}");
            throw;
        }
    }

    public async Task<Dictionary<string, SettingStateResult>> RefreshSettingStatesAsync(
        IEnumerable<SettingItemViewModel> settings)
    {
        var settingsList = settings.ToList();
        var definitions = settingsList
            .Where(s => s.SettingDefinition != null)
            .Select(s => s.SettingDefinition!)
            .ToList();

        if (definitions.Count == 0)
            return new Dictionary<string, SettingStateResult>();

        var batchStates = await _discoveryService.GetSettingStatesAsync(definitions);

        // Resolve combo box values for Selection type settings
        await ResolveComboBoxStatesAsync(definitions, batchStates);

        return batchStates;
    }

    /// <summary>
    /// Resolves combo box values for all Selection-type settings in the batch.
    /// </summary>
    private async Task ResolveComboBoxStatesAsync(
        IEnumerable<SettingDefinition> settings,
        Dictionary<string, SettingStateResult> batchStates)
    {
        foreach (var setting in settings.Where(s => s.InputType == InputType.Selection))
        {
            if (batchStates.TryGetValue(setting.Id, out var state) && state.RawValues != null)
            {
                try
                {
                    var resolvedValue = await _comboBoxResolver.ResolveCurrentValueAsync(setting, state.RawValues as Dictionary<string, object?>);
                    batchStates[setting.Id] = state with { CurrentValue = resolvedValue };
                }
                catch (Exception ex)
                {
                    _logService.Log(LogLevel.Warning, $"Failed to resolve combo box value for '{setting.Id}': {ex.Message}");
                }
            }
        }
    }
}
