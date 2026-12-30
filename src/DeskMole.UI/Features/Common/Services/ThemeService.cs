using Microsoft.UI.Xaml;
using DeskMole.Core.Features.Common.Constants;
using DeskMole.Core.Features.Common.Events;
using DeskMole.Core.Features.Common.Events.Settings;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Common.Models;
using DeskMole.UI.Features.Common.Interfaces;
using Windows.UI.ViewManagement;


namespace DeskMole.UI.Features.Common.Services;

/// <summary>
/// Service for managing application themes in WinUI 3.
/// </summary>
public class ThemeService : IThemeService
{
    private readonly IUserPreferencesService _userPreferences;
    private readonly IWindowsRegistryService _registryService;
    private readonly IInteractiveUserService _interactiveUserService;
    private readonly IMainWindowProvider _mainWindowProvider;
    private readonly UISettings _uiSettings;
    private DeskMoleTheme _currentTheme = DeskMoleTheme.System;

    /// <inheritdoc />
    public DeskMoleTheme CurrentTheme => _currentTheme;

    /// <inheritdoc />
    public event EventHandler<DeskMoleTheme>? ThemeChanged;

    public ThemeService(
        IUserPreferencesService userPreferences,
        IWindowsRegistryService registryService,
        IInteractiveUserService interactiveUserService,
        IEventBus eventBus,
        IMainWindowProvider mainWindowProvider)
    {
        _userPreferences = userPreferences;
        _registryService = registryService;
        _interactiveUserService = interactiveUserService;
        _mainWindowProvider = mainWindowProvider;
        _uiSettings = new UISettings();

        // Listen for Windows theme changes to update System theme followers
        _uiSettings.ColorValuesChanged += OnWindowsThemeChanged;

        // Under OTS, UISettings.ColorValuesChanged tracks the admin's theme.
        // Listen for the theme setting being applied so we can update the window.
        if (_interactiveUserService.IsOtsElevation)
        {
            eventBus.Subscribe<SettingAppliedEvent>(OnSettingApplied);
        }
    }

    /// <inheritdoc />
    public void SetTheme(DeskMoleTheme theme)
    {
        _currentTheme = theme;
        ApplyTheme(theme);

        // Save preference asynchronously (fire and forget since UI has already updated)
        _ = SaveThemePreferenceAsync(theme);

        ThemeChanged?.Invoke(this, theme);
    }

    public void LoadSavedTheme(UserPreferencesSnapshot snapshot)
    {
        var saved = snapshot.Get("Theme", string.Empty);
        _currentTheme = Enum.TryParse<DeskMoleTheme>(saved, out var theme) ? theme : DeskMoleTheme.System;
        ApplyTheme(_currentTheme);
    }

    /// <inheritdoc />
    public ElementTheme GetEffectiveTheme()
    {
        return _currentTheme switch
        {
            DeskMoleTheme.System => IsWindowsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            DeskMoleTheme.LightNative => ElementTheme.Light,
            DeskMoleTheme.DarkNative => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void ApplyTheme(DeskMoleTheme theme)
    {
        if (_mainWindowProvider.MainWindow?.Content is not FrameworkElement rootElement)
            return;

        switch (theme)
        {
            case DeskMoleTheme.System:
                // Under OTS, ElementTheme.Default follows the admin's theme.
                // Explicitly set based on the interactive user's registry instead.
                if (_interactiveUserService.IsOtsElevation)
                    rootElement.RequestedTheme = IsWindowsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light;
                else
                    rootElement.RequestedTheme = ElementTheme.Default;
                break;

            case DeskMoleTheme.LightNative:
                rootElement.RequestedTheme = ElementTheme.Light;
                break;

            case DeskMoleTheme.DarkNative:
                rootElement.RequestedTheme = ElementTheme.Dark;
                break;
        }
    }

    private async Task SaveThemePreferenceAsync(DeskMoleTheme theme)
    {
        try
        {
            await _userPreferences.SetPreferenceAsync("Theme", theme.ToString());
        }
        catch
        {
            // Silently ignore save failures - theme is already applied in memory
        }
    }

    private bool IsWindowsDarkTheme()
    {
        if (_interactiveUserService.IsOtsElevation)
        {
            // Under OTS elevation, UISettings reflects the admin's theme.
            // Read from the interactive user's registry hive instead.
            var value = _registryService.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme");
            if (value is int intVal)
                return intVal == 0;
        }

        var foreground = _uiSettings.GetColorValue(UIColorType.Foreground);
        return foreground.R > 128 && foreground.G > 128 && foreground.B > 128;
    }

    private void OnSettingApplied(SettingAppliedEvent evt)
    {
        if (evt.SettingId != SettingIds.ThemeModeWindows || _currentTheme != DeskMoleTheme.System)
            return;

        _mainWindowProvider.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            ApplyTheme(DeskMoleTheme.System);
            ThemeChanged?.Invoke(this, DeskMoleTheme.System);
        });
    }

    private void OnWindowsThemeChanged(UISettings sender, object args)
    {
        // Only react if we're following system theme
        if (_currentTheme == DeskMoleTheme.System)
        {
            // Must dispatch to UI thread
            _mainWindowProvider.MainWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                // Under OTS, re-apply explicitly since ElementTheme.Default tracks the admin
                if (_interactiveUserService.IsOtsElevation)
                    ApplyTheme(DeskMoleTheme.System);

                ThemeChanged?.Invoke(this, DeskMoleTheme.System);
            });
        }
    }
}
