using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.SoftwareApps.Interfaces;
using WinOptimizer.Infrastructure.Features.SoftwareApps.Services;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Customize.Interfaces;

namespace WinOptimizer.UI.Features.Customize.Services;

/// <summary>Loads local shell artwork with bounded I/O and creates dispatcher-bound images on the UI thread.</summary>
public sealed class ProgramIconSource(IDesktopAppIconSource icons, IDispatcherService dispatcher, ILogService log,
    IAppxIconSource? packages = null) : IProgramIconSource
{
    private readonly SemaphoreSlim _gate = new(4, 4);

    public Task<ImageSource?> LoadAsync(string path) => LoadIconAsync(path, async () =>
    {
        var reference = await Task.Run(() => icons.Resolve(path)).ConfigureAwait(false);
        return reference is null ? null : await icons.GetIconStreamAsync(reference, CancellationToken.None).ConfigureAwait(false);
    });

    public Task<ImageSource?> LoadPackageAsync(string packageFullName) => packages is null
        ? Task.FromResult<ImageSource?>(null)
        : LoadIconAsync(packageFullName, () => packages.GetLogoStreamAsync(packageFullName, new(96, 96)));

    private async Task<ImageSource?> LoadIconAsync(string identity, Func<Task<Stream?>> read)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await using var artwork = await read().ConfigureAwait(false);
            if (artwork is null) return null;
            ImageSource? source = null;
            await dispatcher.RunOnUIThreadWithContextAsync(async () =>
            {
                using var stream = artwork.AsRandomAccessStream();
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                source = bitmap;
            }).ConfigureAwait(false);
            return source;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or COMException or Win32Exception)
        {
            log.LogDebug($"Program icon unavailable for '{identity}': {ex.Message}");
            return null;
        }
        finally { _gate.Release(); }
    }
}
