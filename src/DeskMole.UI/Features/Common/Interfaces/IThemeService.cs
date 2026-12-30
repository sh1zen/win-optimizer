using Microsoft.UI.Xaml;
using DeskMole.Core.Features.Common.Models;

namespace DeskMole.UI.Features.Common.Interfaces;

/// <summary>
/// Defines the available theme options for DeskMole.
/// </summary>
public enum DeskMoleTheme
{
    /// <summary>Follow Windows system theme setting.</summary>
    System,
    /// <summary>WinUI 3 light mode using the application accent.</summary>
    LightNative,
    /// <summary>WinUI 3 dark mode using the application accent.</summary>
    DarkNative
}

/// <summary>
/// Service for managing application themes.
/// </summary>
public interface IThemeService
{
    /// <summary>
    /// Gets the currently applied theme.
    /// </summary>
    DeskMoleTheme CurrentTheme { get; }

    /// <summary>
    /// Raised when the theme changes.
    /// </summary>
    event EventHandler<DeskMoleTheme>? ThemeChanged;

    /// <summary>
    /// Sets and applies the specified theme.
    /// </summary>
    /// <param name="theme">The theme to apply.</param>
    void SetTheme(DeskMoleTheme theme);

    /// <summary>Applies the theme from the shared startup preference snapshot.</summary>
    void LoadSavedTheme(UserPreferencesSnapshot snapshot);

    /// <summary>
    /// Gets the actual effective theme (Light or Dark) accounting for System theme following Windows.
    /// </summary>
    ElementTheme GetEffectiveTheme();
}
