using System.Text.Json;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware;

/// <summary>Scopes manufacturer driver listings to the identified PC or motherboard.</summary>
internal abstract class BoardDriverSource(OfficialDriverHttp http, DriverSources source, string manufacturerToken, string? manufacturerAlias = null)
    : OfficialDriverSource(http, source)
{
    public override bool Supports(DriverInventory inventory) => GetTarget(inventory.System) is not null;

    protected override Task CollectAsync(Query query, DriverInventory inventory, DriverScanOptions options, CancellationToken ct)
    {
        var system = inventory.System;
        var target = GetTarget(system);
        if (target is null)
        {
            query.Unsupported("No supported model from this OEM was detected for the current Windows platform.");
            return Task.CompletedTask;
        }
        return CollectModelAsync(query, system, target.Model, target, ct);
    }

    private DriverTarget? GetTarget(DriverSystemContext system)
    {
        if (!X64Client(system)) return null;
        if (IsManufacturer(system.BoardManufacturer) && HasModel(system.BoardProduct))
            return ClientTarget(system, system.BoardManufacturer, system.BoardProduct);
        return IsManufacturer(system.Manufacturer) && HasModel(system.Model)
            ? ClientTarget(system, system.Manufacturer, system.Model) : null;
    }

    private bool IsManufacturer(string manufacturer) =>
        Contains(manufacturer, manufacturerToken) || manufacturerAlias is not null && Contains(manufacturer, manufacturerAlias);

    private static bool HasModel(string model) =>
        model.Trim().Length >= 3 && !Contains(model, "to be filled") && !Contains(model, "default string");

    protected abstract Task CollectModelAsync(Query query, DriverSystemContext system, string model, DriverTarget target, CancellationToken ct);
    protected static bool DriverCategory(string category) =>
        !Rx(@"bios|firmware|utility|utilities|software|manual|diagnostic|armoury|app shop").IsMatch(category);
    protected static string Silicon(string name) => Group(name, @"\b(Intel|AMD|NVIDIA|Realtek|MediaTek|Qualcomm|Broadcom|Marvell|Synaptics|ELAN|Killer)\b");
}
