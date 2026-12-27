using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Customize.Models;
using WinOptimizer.Core.Features.Optimize.Models;

namespace WinOptimizer.Core.Features.Common.Constants;

public static class FeatureDefinitions
{
    public static readonly IReadOnlyList<FeatureDefinition> All = new List<FeatureDefinition>()
    {
        // Customize
        new(FeatureIds.WindowsTheme, "Windows Theme", "Customize"),
        new(FeatureIds.Taskbar, "Taskbar", "Customize"),
        new(FeatureIds.StartMenu, "Start Menu", "Customize"),
        new(FeatureIds.ExplorerCustomization, "Explorer", "Customize"),

        // Optimize
        new(FeatureIds.Privacy, "Privacy & Security", "Optimize"),
        new(FeatureIds.Power, "Power", "Optimize"),
        new(FeatureIds.GamingPerformance, "Gaming & Performance", "Optimize"),
        new(FeatureIds.Update, "Windows Update", "Optimize"),
        new(FeatureIds.Notifications, "Notifications", "Optimize"),
        new(FeatureIds.Sound, "Sound", "Optimize"),

        // SoftwareApps
        new(FeatureIds.WindowsApps, "Windows Apps", "SoftwareApps"),
        new(FeatureIds.ExternalApps, "External Apps", "SoftwareApps")
    };

    public static readonly HashSet<string> OptimizeFeatures = All
        .Where(f => f.Category == "Optimize")
        .Select(f => f.Id)
        .ToHashSet();

    public static readonly HashSet<string> CustomizeFeatures = All
        .Where(f => f.Category == "Customize")
        .Select(f => f.Id)
        .ToHashSet();

    public static FeatureDefinition? Get(string id) => All.FirstOrDefault(f => f.Id == id);

    /// <summary>Lists the setting factories in registration order. Each call to a factory builds a fresh group.</summary>
    public static IReadOnlyDictionary<string, Func<SettingGroup>> SettingProviders { get; } =
        new Dictionary<string, Func<SettingGroup>>
        {
            // Customize features
            [FeatureIds.ExplorerCustomization] = ExplorerCustomizations.GetExplorerCustomizations,
            [FeatureIds.StartMenu] = StartMenuCustomizations.GetStartMenuCustomizations,
            [FeatureIds.Taskbar] = TaskbarCustomizations.GetTaskbarCustomizations,
            [FeatureIds.WindowsTheme] = WindowsThemeCustomizations.GetWindowsThemeCustomizations,

            // Optimize features
            [FeatureIds.Power] = PowerOptimizations.GetPowerOptimizations,
            [FeatureIds.GamingPerformance] = GamingAndPerformanceOptimizations.GetGamingAndPerformanceOptimizations,
            [FeatureIds.Notifications] = NotificationOptimizations.GetNotificationOptimizations,
            [FeatureIds.Privacy] = PrivacyAndSecurityOptimizations.GetPrivacyAndSecurityOptimizations,
            [FeatureIds.Sound] = SoundOptimizations.GetSoundOptimizations,
            [FeatureIds.Update] = UpdateOptimizations.GetUpdateOptimizations,
        }.AsReadOnly();
}
