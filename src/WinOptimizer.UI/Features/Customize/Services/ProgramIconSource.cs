using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Infrastructure.Features.SoftwareApps.Services;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Customize.Interfaces;

namespace WinOptimizer.UI.Features.Customize.Services;

/// <summary>Loads local shell artwork with bounded I/O and creates dispatcher-bound images on the UI thread.</summary>
public sealed class ProgramIconSource(IDesktopAppIconSource icons, IDispatcherService dispatcher, ILogService log) : IProgramIconSource
{
    private readonly SemaphoreSlim _gate = new(4, 4);

    public async Task<ImageSource?> LoadAsync(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var reference = await Task.Run(() => icons.Resolve(path)).ConfigureAwait(false);
            if (reference is null) return null;
            await using var artwork = await icons.GetIconStreamAsync(reference, CancellationToken.None).ConfigureAwait(false);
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
            log.LogDebug($"Context-menu program icon unavailable for '{path}': {ex.Message}");
            return null;
        }
        finally { _gate.Release(); }
    }
}
