using LibreHardwareMonitor.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Amd;
using WinOptimizer.Infrastructure.Features.Hardware.Intel;

namespace WinOptimizer.Infrastructure.Features.Hardware;

/// <summary>Classifies Windows inventory and monitor device types for hardware-neutral consumers.</summary>
internal static class ComputerHardware
{
    private const int DesktopSystemType = 1;
    private const int MobileSystemType = 2;

    private static readonly string[] VirtualMachineIndicators =
    [
        "virtual", "vmware", "virtualbox", "vbox", "hyper-v",
        "qemu", "kvm", "xen", "parallels", "bhyve"
    ];

    internal static bool IsLaptopChassis(int type) => type is 3 or 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32;

    internal static bool? HasLidFromSystemType(int type) => type switch
    {
        DesktopSystemType => false,
        MobileSystemType => true,
        _ => null
    };

    internal static string DescribeSystemType(int type) => type switch
    {
        DesktopSystemType => "Desktop",
        MobileSystemType => "Laptop",
        3 => "Workstation",
        4 => "Enterprise Server",
        5 => "SOHO Server",
        7 => "Performance Server",
        8 => "Slate",
        _ => $"Other ({type})"
    };

    internal static bool IsVirtualMachine(string model, string manufacturer)
    {
        var identity = $"{model} {manufacturer}".ToLowerInvariant();
        return VirtualMachineIndicators.Any(identity.Contains);
    }

    internal static bool IsIntegratedGraphics(string name, string dacType)
    {
        if (dacType.Equals("Internal", StringComparison.OrdinalIgnoreCase)) return true;

        var adapter = name.ToLowerInvariant();
        return IntelGraphics.IsIntegrated(adapter) || AmdGraphics.IsIntegrated(adapter);
    }

    internal static bool IsGraphicsAdapter(HardwareType type) =>
        type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
}
