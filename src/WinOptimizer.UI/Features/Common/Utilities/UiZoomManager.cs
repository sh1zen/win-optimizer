using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Helpers;
using WinOptimizer.Core.Features.Common.Interfaces;

namespace WinOptimizer.UI.Features.Common.Utilities;

/// <summary>
/// Manages app-local UI zoom for the main content area. Emulates a LayoutTransform
/// (absent in WinUI 3) by inverse-sizing the zoom host (Width = viewport / factor)
/// and applying a ScaleTransform(factor), which produces DPI-like reflow without
/// nested scrollbars. Persists the factor via IUserPreferencesService, mirroring
/// WindowSizeManager.
/// </summary>
public class UiZoomManager
{
    private readonly FrameworkElement _viewport; // measures available space (row-4 cell)
    private readonly FrameworkElement _zoomHost; // inverse-sized + scaled content host
    private readonly ScaleTransform _scale;
    private readonly IUserPreferencesService _preferences;
    private readonly ILogService _logService;

    private double _factor = ZoomLevels.Default;

    public UiZoomManager(
        FrameworkElement viewport,
        FrameworkElement zoomHost,
        IUserPreferencesService preferences,
        ILogService logService)
    {
        _viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
        _zoomHost = zoomHost ?? throw new ArgumentNullException(nameof(zoomHost));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));

        _scale = new ScaleTransform();
        _zoomHost.RenderTransform = _scale;
        _zoomHost.RenderTransformOrigin = new Point(0, 0);
        _viewport.SizeChanged += (_, e) =>
        {
            if (_factor != ZoomLevels.Default) ResizeHost(e.NewSize);
        };
    }

    public double Factor => _factor;

    /// <summary>Notifies the shell when a zoom command changes the applied factor.</summary>
    internal event EventHandler? FactorChanged;

    /// <summary>Reads the persisted factor (sync, startup-safe) and applies it.</summary>
    public void Initialize()
    {
        try
        {
            var saved = _preferences.GetPreference(UserPreferenceKeys.UiZoomFactor, ZoomLevels.Default);
            _factor = ZoomLevels.SnapToStep(saved);
        }
        catch (Exception ex)
        {
            _logService.LogDebug($"UiZoomManager: failed to load saved zoom, using default. {ex.Message}");
            _factor = ZoomLevels.Default;
        }
        Apply();
    }

    public void StepUp() => SetFactor(ZoomLevels.Next(_factor));
    public void StepDown() => SetFactor(ZoomLevels.Previous(_factor));
    public void Reset() => SetFactor(ZoomLevels.Default);

    private void SetFactor(double factor)
    {
        var snapped = ZoomLevels.SnapToStep(factor);
        if (Math.Abs(snapped - _factor) < 0.0001)
        {
            Apply(); // no change in level, but keep transform/size correct
            return;
        }
        _factor = snapped;
        Apply();
        FactorChanged?.Invoke(this, EventArgs.Empty);
        Persist();
    }

    /// <summary>Inverse-sizes the host to the current viewport and applies the scale.</summary>
    public void Apply()
    {
        _scale.ScaleX = _factor;
        _scale.ScaleY = _factor;
        if (_factor == ZoomLevels.Default)
        {
            // Let Grid size the content in the same layout pass as its viewport.
            _zoomHost.Width = double.NaN;
            _zoomHost.Height = double.NaN;
            _zoomHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            _zoomHost.VerticalAlignment = VerticalAlignment.Stretch;
            return;
        }

        _zoomHost.HorizontalAlignment = HorizontalAlignment.Left;
        _zoomHost.VerticalAlignment = VerticalAlignment.Top;
        ResizeHost(new Size(_viewport.ActualWidth, _viewport.ActualHeight));
    }

    private void ResizeHost(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        _zoomHost.Width = size.Width / _factor;
        _zoomHost.Height = size.Height / _factor;
    }

    private async void Persist()
    {
        try
        {
            await _preferences.SetPreferenceAsync(UserPreferenceKeys.UiZoomFactor, _factor);
        }
        catch (Exception ex)
        {
            _logService.LogDebug($"UiZoomManager: failed to persist zoom. {ex.Message}");
        }
    }
}
