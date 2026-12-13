using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Imaging;
using static ChojemaTickerBar.UiText;

namespace ChojemaTickerBar;

internal static class UsageDisplay
{
    private static BitmapImage LoadIcon(string asset)
    {
        var source = new BitmapImage();
        source.BeginInit();
        source.UriSource = new Uri($"pack://application:,,,/ChojemaTickerBar;component/Assets/{asset}.png");
        source.DecodePixelWidth = 192;
        source.EndInit();
        source.Freeze();
        return source;
    }

    private static ImageSource CodexMark()
    {
        // The standalone mark has a transparent silhouette, unlike the square app tile.
        var gradient = new LinearGradientBrush(Color.FromRgb(177, 167, 255), Color.FromRgb(57, 65, 255), 90);
        gradient.GradientStops.Add(new GradientStop(Color.FromRgb(122, 157, 255), 0.5));
        var drawing = new DrawingGroup { OpacityMask = new ImageBrush(LoadIcon("codex-mark")) };
        using (var context = drawing.Open())
            context.DrawRectangle(gradient, null, new Rect(0, 0, 1, 1));
        var layers = new DrawingGroup();
        using (var context = layers.Open())
        {
            // Keep the terminal glyph white on both light and dark surfaces.
            context.DrawRectangle(Brushes.White, null, new Rect(0.20, 0.25, 0.60, 0.5));
            context.DrawDrawing(drawing);
        }
        var mark = new DrawingImage(layers);
        mark.Freeze();
        return mark;
    }

    private static readonly ImageSource Codex = CodexMark();
    private static readonly BitmapImage ClaudeCode = LoadIcon("claudecode");
    private static readonly BitmapImage Antigravity = LoadIcon("antigravity");

    internal static Image Icon(string service, double size)
    {
        var source = service switch
        {
            "Codex" => Codex,
            "Claude Code" => ClaudeCode,
            "Antigravity" => Antigravity,
            _ => throw new ArgumentOutOfRangeException(nameof(service))
        };
        var image = new Image
        {
            Source = source,
            Width = size, Height = size, Margin = new Thickness(0, 0, size / 3, 0),
            ToolTip = service
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(image, service);
        return image;
    }

    internal static Inline Render(UsageLine line, double size)
    {
        var span = new Span();
        int start = 0;
        if (line.Service is { } service && line.Display != ServiceDisplay.Name)
        {
            span.Inlines.Add(new InlineUIContainer(Icon(service, size * 1.25)) { BaselineAlignment = BaselineAlignment.Center });
            if (line.Display == ServiceDisplay.Icon)
            {
                start = service.Length;
                while (start < line.Text.Length && line.Text[start] == ' ') start++;
            }
        }
        Add(line.Five);
        Add(line.Week);
        span.Inlines.Add(new Run(line.Text[start..]));
        return span;

        void Add(Gauge? gauge)
        {
            if (gauge is not { } g) return;
            span.Inlines.Add(new Run(line.Text[start..g.Offset]));
            start = g.Offset;
            var ring = new Grid { Width = size, Height = size, Margin = new Thickness(0, 0, size * .25, 0) };
            string label = T($"{g.Remaining:0.#}% 남음", $"{g.Remaining:0.#}% remaining");
            AutomationProperties.SetName(ring, label);
            ring.ToolTip = label;
            ring.Children.Add(new Ellipse { Stroke = Brushes.Gray, Opacity = .45, StrokeThickness = size / 5 });
            if (g.Remaining > 0)
            {
                // The centerline diameter is four stroke widths. Dash lengths use stroke widths.
                var arc = new Ellipse
                {
                    StrokeThickness = size / 5,
                    Stroke = g.Remaining <= 10 ? Brushes.DarkOrange : Brushes.LightSeaGreen,
                    RenderTransformOrigin = new Point(.5, .5),
                    RenderTransform = new RotateTransform(-90)
                };
                if (g.Remaining < 100)
                    arc.StrokeDashArray = new DoubleCollection { 4 * Math.PI * g.Remaining / 100, 4 * Math.PI };
                ring.Children.Add(arc);
            }
            span.Inlines.Add(new InlineUIContainer(ring) { BaselineAlignment = BaselineAlignment.Center });
        }
    }
}
