using Microsoft.Extensions.DependencyInjection;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Hardware.Acer;
using WinOptimizer.Infrastructure.Features.Hardware.Asus;
using WinOptimizer.Infrastructure.Features.Hardware.Dell;
using WinOptimizer.Infrastructure.Features.Hardware.Dynabook;
using WinOptimizer.Infrastructure.Features.Hardware.Framework;
using WinOptimizer.Infrastructure.Features.Hardware.Hp;
using WinOptimizer.Infrastructure.Features.Hardware.Lenovo;
using WinOptimizer.Infrastructure.Features.Hardware.Lg;
using WinOptimizer.Infrastructure.Features.Hardware.Microsoft;
using WinOptimizer.Infrastructure.Features.Hardware.Msi;
using WinOptimizer.Infrastructure.Features.Hardware.Samsung;

namespace WinOptimizer.Infrastructure.Features.Hardware;

internal enum BatteryManufacturer { Asus, Acer, Dell, Hp, Lenovo, Msi, Framework, Lg, Dynabook, Surface }

/// <summary>Resolves both the firmware provider and official support for a Windows-reported computer.</summary>
internal sealed class BatteryModelCatalog(IEnumerable<IBatteryFirmwareProvider> providers)
{
    private readonly Dictionary<BatteryManufacturer, IBatteryFirmwareProvider> _providers =
        providers.ToDictionary(provider => provider.Manufacturer);

    private static readonly BatteryManufacturerRule[] Rules =
    [
        AsusBatteryFirmware.Support,
        AcerBatteryFirmware.Support,
        DellBatteryFirmware.Support,
        HpBatteryFirmware.Support,
        LenovoBatteryFirmware.Support,
        MsiBatteryFirmware.Support,
        FrameworkBatteryFirmware.Support,
        SamsungBatterySupport.Support,
        LgBatteryFirmware.Support,
        DynabookBatteryFirmware.Support,
        SurfaceBatteryFirmware.Support
    ];

    internal (IBatteryFirmwareProvider? Firmware, BatterySupportSetup? Setup) Resolve(string manufacturer, string model)
    {
        var name = manufacturer.Trim().ToUpperInvariant();
        IBatteryFirmwareProvider? firmware = null;
        BatterySupportSetup? setup = null;
        foreach (var rule in Rules)
        {
            if (!rule.Matches(name)) continue;
            if (rule.SetupModel?.Invoke(model) != false) setup ??= rule.Setup;
            if (rule.Manufacturer is not { } id || !_providers.TryGetValue(id, out var candidate) ||
                rule.DirectMatch?.Invoke(manufacturer) == false) continue;
            if (firmware != null) throw new InvalidOperationException("Multiple battery firmware providers match this computer.");
            firmware = candidate;
        }
        return (firmware, setup);
    }

    internal static void AddServices(IServiceCollection services)
    {
        services.AddSingleton<IAsusChargeDevice, AsusChargeDevice>();
        services.AddSingleton<ILenovoChargeDriver, LenovoChargeDriver>();
        services.AddSingleton<IFrameworkChargeDevice, FrameworkChargeDevice>();
        services.AddSingleton<ISurfaceChargeDevice, SurfaceChargeDevice>();
        services.AddSingleton<IBatteryFirmwareProvider, DellBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, HpBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, AsusBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, AcerBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, LenovoBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, MsiBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, FrameworkBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, LgBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, SurfaceBatteryFirmware>();
        services.AddSingleton<IBatteryFirmwareProvider, DynabookBatteryFirmware>();
        services.AddSingleton<BatteryModelCatalog>();
    }
}

internal sealed record BatteryManufacturerRule(BatteryManufacturer? Manufacturer, Func<string, bool> Matches,
    BatterySupportSetup Setup, Func<string, bool>? DirectMatch = null, Func<string, bool>? SetupModel = null);
