using Microsoft.Extensions.DependencyInjection;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Drivers.Interfaces;
using WinOptimizer.Infrastructure.Features.Drivers;
using WinOptimizer.Infrastructure.Features.Hardware.Acer;
using WinOptimizer.Infrastructure.Features.Hardware.Amd;
using WinOptimizer.Infrastructure.Features.Hardware.AsRock;
using WinOptimizer.Infrastructure.Features.Hardware.Asus;
using WinOptimizer.Infrastructure.Features.Hardware.Dell;
using WinOptimizer.Infrastructure.Features.Hardware.Drivers;
using WinOptimizer.Infrastructure.Features.Hardware.Gigabyte;
using WinOptimizer.Infrastructure.Features.Hardware.Hp;
using WinOptimizer.Infrastructure.Features.Hardware.Intel;
using WinOptimizer.Infrastructure.Features.Hardware.Lenovo;
using WinOptimizer.Infrastructure.Features.Hardware.Microsoft;
using WinOptimizer.Infrastructure.Features.Hardware.Msi;
using WinOptimizer.Infrastructure.Features.Hardware.Nvidia;
using WinOptimizer.Infrastructure.Features.Hardware.Realtek;

namespace WinOptimizer.Infrastructure.Features.Hardware;

internal static class HardwareServices
{
    internal static void AddServices(IServiceCollection services)
    {
        BatteryModelCatalog.AddServices(services);

        services.AddSingleton<WindowsDriverUpdateSource>();
        services.AddSingleton<IDriverUpdateSource>(sp => sp.GetRequiredService<WindowsDriverUpdateSource>());
        services.AddSingleton(sp => new OfficialDriverHttp(new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            MaxConnectionsPerServer = 3
        }) { Timeout = Timeout.InfiniteTimeSpan }, sp.GetRequiredService<IProcessExecutor>()));
        services.AddSingleton<IDriverUpdateSource, MicrosoftDriverCatalogSource>();
        services.AddSingleton<IDriverUpdateSource, NvidiaDriverSource>();
        services.AddSingleton<IDriverUpdateSource, AmdDriverSource>();
        services.AddSingleton<IDriverUpdateSource, IntelDriverSource>();
        services.AddSingleton<IDriverUpdateSource, RealtekDriverSource>();
        services.AddSingleton<IDriverUpdateSource, AsusDriverSource>();
        services.AddSingleton<IDriverUpdateSource, MsiDriverSource>();
        services.AddSingleton<IDriverUpdateSource, GigabyteDriverSource>();
        services.AddSingleton<IDriverUpdateSource, AsRockDriverSource>();
        services.AddSingleton<IDriverUpdateSource, DellDriverSource>();
        services.AddSingleton<IDriverUpdateSource, HpDriverSource>();
        services.AddSingleton<IDriverUpdateSource, LenovoDriverSource>();
        services.AddSingleton<IDriverUpdateSource, AcerDriverSource>();
    }
}
