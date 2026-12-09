using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace WinOptimizer.UI.Features.Common.Controls;

/// <summary>Displays packaged banner artwork with the active theme's accent hue.</summary>
public sealed partial class ScanBannerArtwork : UserControl
{
    public static readonly DependencyProperty AssetNameProperty = DependencyProperty.Register(
        nameof(AssetName), typeof(string), typeof(ScanBannerArtwork), new PropertyMetadata(null, OnAssetChanged));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(SolidColorBrush), typeof(ScanBannerArtwork), new PropertyMetadata(null, OnAccentChanged));

    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private Task<ArtworkPixels>? _load;
    private SolidColorBrush? _observedBrush;
    private long _colorToken;

    public string? AssetName { get => (string?)GetValue(AssetNameProperty); set => SetValue(AssetNameProperty, value); }
    public SolidColorBrush? AccentBrush { get => (SolidColorBrush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    public ScanBannerArtwork()
    {
        Content = _image;
        Loaded += async (_, _) =>
        {
            ObserveAccent(AccentBrush);
            await LoadArtworkAsync();
        };
        Unloaded += (_, _) => ObserveAccent(null);
    }

    private static async void OnAssetChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var artwork = (ScanBannerArtwork)sender;
        artwork._load = null;
        artwork._image.Source = null;
        if (artwork.IsLoaded) await artwork.LoadArtworkAsync();
    }

    private static void OnAccentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var artwork = (ScanBannerArtwork)sender;
        if (!artwork.IsLoaded) return;
        artwork.ObserveAccent((SolidColorBrush?)args.NewValue);
        artwork.RefreshColor();
    }

    private void ObserveAccent(SolidColorBrush? brush)
    {
        _observedBrush?.UnregisterPropertyChangedCallback(SolidColorBrush.ColorProperty, _colorToken);
        _observedBrush = brush;
        if (brush != null)
            _colorToken = brush.RegisterPropertyChangedCallback(SolidColorBrush.ColorProperty, (_, _) => RefreshColor());
    }

    private async Task LoadArtworkAsync()
    {
        if (AssetName is not { } asset) return;
        var load = _load ??= Task.Run(() => DecodeAsync(asset));
        try
        {
            await load;
            if (IsLoaded && ReferenceEquals(_load, load)) RefreshColor();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            if (!ReferenceEquals(_load, load)) return;
            _load = null;
            Trace.TraceWarning("Could not load scan banner artwork {0}: {1}", asset, error);
        }
    }

    private static async Task<ArtworkPixels> DecodeAsync(string asset)
    {
        if (asset.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !asset.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a PNG file name from Assets/Scan.", nameof(asset));

        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Scan", asset);
        using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        // Bound decoding to the size needed for the banner at high display scaling.
        var scale = Math.Min(1, Math.Min(720d / decoder.PixelWidth, 480d / decoder.PixelHeight));
        var width = (uint)Math.Round(decoder.PixelWidth * scale);
        var height = (uint)Math.Round(decoder.PixelHeight * scale);
        var transform = new BitmapTransform { ScaledWidth = width, ScaledHeight = height };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
        return new((int)width, (int)height, pixels.DetachPixelData());
    }

    private void RefreshColor()
    {
        if (_load is not { IsCompletedSuccessfully: true } load) return;
        var pixels = load.Result;
        var bitmap = _image.Source as WriteableBitmap ?? new WriteableBitmap(pixels.Width, pixels.Height);
        var data = (byte[])pixels.Bgra.Clone();
        if (AccentBrush is { } brush) Recolor(data, brush.Color);
        using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(data);
        bitmap.Invalidate();
        if (_image.Source == null) _image.Source = bitmap;
    }

    private static void Recolor(Span<byte> pixels, Color accent)
    {
        var baseChannel = Math.Min(accent.R, Math.Min(accent.G, accent.B));
        var chroma = Math.Max(accent.R, Math.Max(accent.G, accent.B)) - baseChannel;
        // Keep the tonal range and alpha of the premultiplied source. An achromatic
        // high-contrast accent uses the midpoint of the source range for each channel.
        var blue = chroma == 0 ? 128 : (accent.B - baseChannel) * 255 / chroma;
        var green = chroma == 0 ? 128 : (accent.G - baseChannel) * 255 / chroma;
        var red = chroma == 0 ? 128 : (accent.R - baseChannel) * 255 / chroma;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var minimum = Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
            var range = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) - minimum;
            pixels[i] = (byte)(minimum + (range * blue + 127) / 255);
            pixels[i + 1] = (byte)(minimum + (range * green + 127) / 255);
            pixels[i + 2] = (byte)(minimum + (range * red + 127) / 255);
        }
    }

    private sealed record ArtworkPixels(int Width, int Height, byte[] Bgra);
}
