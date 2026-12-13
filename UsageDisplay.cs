using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using static ChojemaTickerBar.UiText;

namespace ChojemaTickerBar;

internal static class UsageDisplay
{
    internal static Inline Render(UsageLine line, double size)
    {
        var span = new Span();
        int start = 0;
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
            string label = T($"잔여량 {g.Remaining:0.#}%", $"{g.Remaining:0.#}% remaining");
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
