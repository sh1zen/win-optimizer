using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Hardware.Acer;
using WinOptimizer.Infrastructure.Features.Hardware.Amd;
using WinOptimizer.Infrastructure.Features.Hardware.AsRock;
using WinOptimizer.Infrastructure.Features.Hardware.Asus;
using WinOptimizer.Infrastructure.Features.Hardware.Dell;
using WinOptimizer.Infrastructure.Features.Hardware.Gigabyte;
using WinOptimizer.Infrastructure.Features.Hardware.Hp;
using WinOptimizer.Infrastructure.Features.Hardware.Intel;
using WinOptimizer.Infrastructure.Features.Hardware.Lenovo;
using WinOptimizer.Infrastructure.Features.Hardware.Microsoft;
using WinOptimizer.Infrastructure.Features.Hardware.Msi;
using WinOptimizer.Infrastructure.Features.Hardware.Nvidia;
using WinOptimizer.Infrastructure.Features.Hardware.Realtek;

namespace WinOptimizer.Infrastructure.Features.Hardware;

/// <summary>Applies the transport policy supplied by each official driver source.</summary>
internal static class DriverDistributionPolicy
{
    private static readonly Dictionary<DriverSources, DriverDistributionRule> Rules = new()
    {
        [DriverSources.MicrosoftCatalog] = MicrosoftDriverCatalogSource.DistributionRule,
        [DriverSources.Nvidia] = NvidiaDriverSource.DistributionRule,
        [DriverSources.Amd] = AmdDriverSource.DistributionRule,
        [DriverSources.Intel] = IntelDriverSource.DistributionRule,
        [DriverSources.Realtek] = RealtekDriverSource.DistributionRule,
        [DriverSources.Asus] = AsusDriverSource.DistributionRule,
        [DriverSources.Msi] = MsiDriverSource.DistributionRule,
        [DriverSources.Gigabyte] = GigabyteDriverSource.DistributionRule,
        [DriverSources.AsRock] = AsRockDriverSource.DistributionRule,
        [DriverSources.Dell] = DellDriverSource.DistributionRule,
        [DriverSources.Hp] = HpDriverSource.DistributionRule,
        [DriverSources.Lenovo] = LenovoDriverSource.DistributionRule,
        [DriverSources.Acer] = AcerDriverSource.DistributionRule,
    };

    internal static bool Approved(DriverSources source, Uri url) =>
        url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && url.HostNameType == UriHostNameType.Dns &&
        Rules.GetValueOrDefault(source)?.ApprovesHost(url.IdnHost) == true;

    internal static Uri? Referrer(DriverSources source, Uri url) => Rules.GetValueOrDefault(source)?.Referrer?.Invoke(url);

    internal static (int Schema, NvidiaChannels Channels) CatalogIdentity(DriverSources source, DriverScanOptions options)
    {
        var rule = Rules.GetValueOrDefault(source);
        return (rule?.CacheSchema ?? 1, rule?.SelectsChannels == true ? options.NvidiaChannels : NvidiaChannels.Both);
    }
}

internal sealed record DriverDistributionRule(Func<string, bool> ApprovesHost, Func<Uri, Uri?>? Referrer = null,
    int CacheSchema = 1, bool SelectsChannels = false);
