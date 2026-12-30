using Microsoft.Extensions.DependencyInjection;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Drivers.Interfaces;
using DeskMole.Infrastructure.Features.Drivers;
using DeskMole.Infrastructure.Features.Hardware.Acer;
using DeskMole.Infrastructure.Features.Hardware.Amd;
using DeskMole.Infrastructure.Features.Hardware.AsRock;
using DeskMole.Infrastructure.Features.Hardware.Asus;
using DeskMole.Infrastructure.Features.Hardware.Dell;
using DeskMole.Infrastructure.Features.Hardware.Drivers;
using DeskMole.Infrastructure.Features.Hardware.Gigabyte;
using DeskMole.Infrastructure.Features.Hardware.Hp;
using DeskMole.Infrastructure.Features.Hardware.Intel;
using DeskMole.Infrastructure.Features.Hardware.Lenovo;
using DeskMole.Infrastructure.Features.Hardware.Microsoft;
using DeskMole.Infrastructure.Features.Hardware.Msi;
using DeskMole.Infrastructure.Features.Hardware.Nvidia;
using DeskMole.Infrastructure.Features.Hardware.Realtek;

namespace DeskMole.Infrastructure.Features.Hardware;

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
