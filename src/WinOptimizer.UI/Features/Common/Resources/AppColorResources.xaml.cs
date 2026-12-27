using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Models;
using Windows.UI;

namespace WinOptimizer.UI.Features.Common.Resources;

/// <summary>Supported application accents, independent of the Windows accent preference.</summary>
public enum AppColor { Blue, Teal, Green, Purple, Pink, Orange }

/// <summary>Owns shared accent brushes; updating them recolors existing controls without recreating pages.</summary>
public sealed partial class AppColorResources : ResourceDictionary
{
    public AppColorResources()
    {
        InitializeComponent();
        var interactionPalette = new ResourceDictionary
        {
            Source = new Uri("ms-appx:///Features/Common/Resources/InteractiveSurfaceResources.xaml")
        };
        // WinUI control templates look up these aliases rather than the base accent brushes.
        foreach (var theme in new[] { "Light", "Default", "HighContrast" })
        {
            var dictionary = (ResourceDictionary)ThemeDictionaries[theme];
            var interactionTheme = (ResourceDictionary)interactionPalette.ThemeDictionaries[theme];
            var hoveredSurface = interactionTheme["SettingsCardBackgroundPointerOver"];
            var pressedSurface = interactionTheme["SettingsCardBackgroundPressed"];
            dictionary["AppSurfacePointerOverBrush"] = hoveredSurface;
            dictionary["AppSurfacePressedBrush"] = pressedSurface;
            if (theme == "HighContrast") continue;

            dictionary["AccentSelectionForegroundBrush"] = dictionary["AccentTextFillColorPrimaryBrush"];
            dictionary["ScanArtworkAccentBrush"] = dictionary["AccentFillColorDefaultBrush"];

            // Give native transitions opaque endpoints to avoid flashing as both color and opacity change.
            var surface = dictionary["AppSurfaceBrush"];
            foreach (var key in new[] { "ButtonBackground", "ComboBoxBackground" })
            {
                dictionary[key] = surface;
                dictionary[key + "PointerOver"] = hoveredSurface;
                dictionary[key + "Pressed"] = pressedSurface;
            }
            dictionary["TextControlBackground"] = surface;
            dictionary["TextControlBackgroundPointerOver"] = hoveredSurface;

            foreach (var key in new[] { "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "ToggleButtonBackgroundChecked",
                "AccentButtonBackground", "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillIndeterminate",
                "CheckBoxCheckBackgroundStrokeChecked", "CheckBoxCheckBackgroundStrokeIndeterminate",
                "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "SliderThumbBackground", "SliderTrackValueFill" })
            {
                dictionary[key] = dictionary["AccentFillColorDefaultBrush"];
                dictionary[key + "PointerOver"] = dictionary["AccentFillColorSecondaryBrush"];
                dictionary[key + "Pressed"] = dictionary["AccentFillColorTertiaryBrush"];
            }
            foreach (var key in new[] { "HyperlinkForeground", "HyperlinkButtonForeground" })
            {
                dictionary[key] = dictionary["AccentTextFillColorPrimaryBrush"];
                dictionary[key + "PointerOver"] = dictionary["AccentTextFillColorSecondaryBrush"];
                dictionary[key + "Pressed"] = dictionary["AccentTextFillColorTertiaryBrush"];
            }
            foreach (var key in new[] { "ProgressBarForeground", "ProgressRingForegroundThemeBrush", "ComboBoxItemPillFillBrush",
                "ListViewItemCheckBoxSelectedBrush", "ListViewItemSelectionIndicatorBrush", "ListViewItemSelectionIndicatorPointerOverBrush",
                "ListViewItemSelectionIndicatorPressedBrush", "NavigationViewSelectionIndicatorForeground", "PivotHeaderItemSelectedPipeFill",
                "InfoBadgeBackground", "SelectorBarItemPillFill", "ItemContainerSelectionVisualBackground",
                "ItemContainerSelectionVisualPointerOverBackground", "ItemContainerSelectionVisualPressedBackground",
                "TreeViewItemSelectionIndicatorForeground", "TreeViewItemSelectionIndicatorForegroundPointerOver",
                "TreeViewItemSelectionIndicatorForegroundPressed", "GridViewItemCheckBoxSelectedBrush", "GridViewItemSelectedBorderBrush",
                "CalendarViewTodayBackground", "CalendarViewSelectedBorderBrush" })
                dictionary[key] = dictionary["AccentFillColorDefaultBrush"];
            foreach (var key in new[] { "ListViewItemCheckBoxSelectedPointerOverBrush", "GridViewItemCheckBoxSelectedPointerOverBrush",
                "GridViewItemSelectedPointerOverBorderBrush", "CalendarViewTodayHoverBackground",
                "CalendarViewFocusBorderBrush", "CalendarViewSelectedHoverBorderBrush" })
                dictionary[key] = dictionary["AccentFillColorSecondaryBrush"];
            foreach (var key in new[] { "ListViewItemCheckBoxSelectedPressedBrush", "GridViewItemCheckBoxSelectedPressedBrush",
                "GridViewItemSelectedPressedBorderBrush", "CalendarViewTodayPressedBackground", "CalendarViewTodayBlackoutBackground" })
                dictionary[key] = dictionary["AccentFillColorTertiaryBrush"];
            foreach (var key in new[] { "CalendarViewSelectedForeground", "CalendarViewSelectedHoverForeground",
                "CalendarViewSelectedPressedForeground", "InfoBarHyperlinkButtonForeground" })
                dictionary[key] = dictionary["AccentTextFillColorPrimaryBrush"];
            dictionary["AccentFillColorSelectedTextBackgroundBrush"] = dictionary["AccentFillColorDefaultBrush"];
            foreach (var key in new[] { "SystemFillColorAttentionBrush", "SystemFillColorSuccessBrush",
                "SystemFillColorCautionBrush", "SystemFillColorCriticalBrush" })
                dictionary[key] = dictionary["AccentTextFillColorPrimaryBrush"];
            foreach (var key in new[] { "SystemFillColorAttentionBackgroundBrush", "SystemFillColorSuccessBackgroundBrush",
                "SystemFillColorCautionBackgroundBrush", "SystemFillColorCriticalBackgroundBrush" })
                dictionary[key] = dictionary["AccentSelectionBackgroundBrush"];
            foreach (var severity in new[] { "Informational", "Success", "Warning", "Error" })
            {
                dictionary["InfoBar" + severity + "SeverityIconBackground"] = dictionary["AccentFillColorDefaultBrush"];
                dictionary["InfoBar" + severity + "SeverityBackgroundBrush"] = dictionary["AccentSelectionBackgroundBrush"];
            }
        }
        Apply(AppColor.Blue);
    }

    /// <summary>Returns readable accent variants for light and dark surfaces.</summary>
    public static (Color Light, Color Dark) ColorsFor(AppColor color) => color switch
    {
        AppColor.Blue => (Color.FromArgb(255, 36, 102, 217), Color.FromArgb(255, 141, 180, 255)),
        AppColor.Teal => (Color.FromArgb(255, 0, 117, 117), Color.FromArgb(255, 78, 214, 205)),
        AppColor.Green => (Color.FromArgb(255, 16, 124, 16), Color.FromArgb(255, 108, 211, 108)),
        AppColor.Purple => (Color.FromArgb(255, 116, 71, 190), Color.FromArgb(255, 194, 166, 255)),
        AppColor.Pink => (Color.FromArgb(255, 176, 31, 106), Color.FromArgb(255, 255, 153, 204)),
        AppColor.Orange => (Color.FromArgb(255, 167, 63, 0), Color.FromArgb(255, 255, 180, 112)),
        _ => throw new ArgumentOutOfRangeException(nameof(color))
    };

    /// <summary>Mutates the shared brushes while retaining theme bindings and Windows high-contrast resources.</summary>
    public void Apply(AppColor color)
    {
        var (light, dark) = ColorsFor(color);
        foreach (var theme in new[] { "Light", "Default" })
        {
            var dictionary = (ResourceDictionary)ThemeDictionaries[theme];
            var accent = theme == "Light" ? light : dark;
            // Blend the selection tint onto its surface before the template animates it.
            var surface = ((SolidColorBrush)dictionary["AppSurfaceBrush"]).Color;
            ((SolidColorBrush)dictionary["AccentSelectionBackgroundBrush"]).Color = Tint(surface, accent, 26);

            var bannerBase = theme == "Light" ? surface : ((SolidColorBrush)dictionary["AppCanvasBrush"]).Color;
            var stops = ((LinearGradientBrush)dictionary["ScanIllustratedHeroBrush"]).GradientStops;
            stops[0].Color = Tint(bannerBase, accent, 10);
            stops[1].Color = Tint(bannerBase, accent, 26);
            stops[2].Color = Tint(bannerBase, accent, 61);
            var outline = ((SolidColorBrush)dictionary["AppSurfaceStrokeBrush"]).Color;
            ((SolidColorBrush)dictionary["ScanIllustratedHeroStroke"]).Color = Tint(outline, accent, 51);

            // Solid, deeper tiles keep white glyphs readable in both application themes.
            ((SolidColorBrush)dictionary["PageIconBackgroundBrush"]).Color = light;
            foreach (var (key, alpha) in new (string, byte)[]
            {
                ("AccentFillColorDefaultBrush", 255), ("AccentFillColorSecondaryBrush", 230), ("AccentFillColorTertiaryBrush", 204),
                ("AccentTextFillColorPrimaryBrush", 255), ("AccentTextFillColorSecondaryBrush", 255), ("AccentTextFillColorTertiaryBrush", 255)
            })
            {
                var brush = (SolidColorBrush)dictionary[key];
                brush.Color = Color.FromArgb(alpha, accent.R, accent.G, accent.B);
            }
        }
    }

    internal void ApplySavedColor(UserPreferencesSnapshot snapshot)
    {
        var saved = snapshot.Get(UserPreferenceKeys.AppColor, nameof(AppColor.Blue));
        if (Enum.TryParse<AppColor>(saved, out var color) && Enum.IsDefined(color)) Apply(color);
    }

    internal SolidColorBrush DarkAccentBrush =>
        (SolidColorBrush)((ResourceDictionary)ThemeDictionaries["Default"])["AccentTextFillColorPrimaryBrush"];

    /// <summary>Mixes an opaque surface with the given accent opacity, expressed on a 0 to 255 scale.</summary>
    private static Color Tint(Color surface, Color accent, int accentWeight)
    {
        static byte Mix(byte surface, byte accent, int weight) =>
            (byte)((surface * (255 - weight) + accent * weight + 127) / 255);

        return Color.FromArgb(255, Mix(surface.R, accent.R, accentWeight),
            Mix(surface.G, accent.G, accentWeight), Mix(surface.B, accent.B, accentWeight));
    }
}
