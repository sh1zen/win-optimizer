using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WeatherPath = Microsoft.UI.Xaml.Shapes.Path;

namespace WinOptimizer.UI.Features.Extensions.Notch;

internal enum NotchWeatherIconKind { Sun, Cloud, Drizzle, Rain, Snow, Fog, Storm, Unknown }

/// <summary>Renders the day and night weather artwork adapted from Astro's native WeatherSymbol.</summary>
internal static class NotchWeatherIcon
{
    internal static FrameworkElement Create(NotchWeatherIconKind kind, bool isDay, double size = 64)
    {
        var canvas = new Canvas { Width = 64, Height = 64, IsHitTestVisible = false };
        if (kind is NotchWeatherIconKind.Sun or NotchWeatherIconKind.Cloud)
        {
            if (isDay)
            {
                var sun = new Ellipse { Width = 42, Height = 42, Fill = Brush(255, 199, 61) };
                Canvas.SetLeft(sun, 11);
                Canvas.SetTop(sun, 8);
                canvas.Children.Add(sun);
            }
            else
            {
                var moon = Shape("M38 7A25 25 0 1 1 8 43A27 27 0 0 0 38 7Z");
                moon.Fill = Brush(224, 232, 255);
                canvas.Children.Add(moon);
            }
        }
        if (kind != NotchWeatherIconKind.Sun)
        {
            var cloud = Shape("M16 48C2 48 1 31 14 29C17 10 43 12 47 30C64 28 67 48 51 48Z");
            cloud.Fill = kind == NotchWeatherIconKind.Storm ? Brush(109, 125, 148) : Brush(162, 178, 198);
            canvas.Children.Add(cloud);
            var highlight = Shape("M12 48C7 40 14 34 21 36C24 25 41 26 44 38C55 35 62 45 54 49Z");
            highlight.Fill = kind == NotchWeatherIconKind.Storm ? Brush(189, 201, 216) : Brush(237, 243, 250);
            canvas.Children.Add(highlight);

            var marks = kind switch
            {
                NotchWeatherIconKind.Rain => "M18 52L14 60 M32 52L28 60 M46 52L42 60",
                NotchWeatherIconKind.Drizzle => "M18 54V57 M32 54V57 M46 54V57",
                NotchWeatherIconKind.Snow => "M17 51V61 M12 56H22 M13 52L21 60 M13 60L21 52 M43 51V61 M38 56H48 M39 52L47 60 M39 60L47 52",
                NotchWeatherIconKind.Fog => "M9 50H55 M15 56H49 M20 62H44",
                NotchWeatherIconKind.Storm => "M34 43L24 55H33L28 64L44 50H35L41 43Z",
                NotchWeatherIconKind.Unknown => "M27 30C27 21 43 22 40 31C39 35 33 34 33 39 M33 44V45",
                _ => null
            };
            if (marks is not null)
            {
                var mark = Shape(marks);
                if (kind == NotchWeatherIconKind.Storm) mark.Fill = Brush(255, 210, 62);
                else
                {
                    mark.Stroke = kind switch
                    {
                        NotchWeatherIconKind.Rain or NotchWeatherIconKind.Drizzle => Brush(91, 187, 255),
                        NotchWeatherIconKind.Snow => Brush(224, 248, 255),
                        NotchWeatherIconKind.Fog => Brush(190, 202, 215),
                        _ => Brush(54, 68, 87)
                    };
                    mark.StrokeThickness = 3;
                    mark.StrokeStartLineCap = PenLineCap.Round;
                    mark.StrokeEndLineCap = PenLineCap.Round;
                }
                canvas.Children.Add(mark);
            }
        }
        return new Viewbox { Child = canvas, Width = size, Height = size };
    }

    private static SolidColorBrush Brush(byte red, byte green, byte blue) =>
        new(Windows.UI.Color.FromArgb(255, red, green, blue));

    private static WeatherPath Shape(string geometry) => (WeatherPath)XamlReader.Load(
        $"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{geometry}' />");

}
