using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Companion.Core;

namespace Companion.App;

public sealed class NetworkChart : FrameworkElement
{
    private const double Left = 45, Right = 8;
    private const double MaximumGapSeconds = 1.5;
    private static readonly Brush Background = FrozenBrush(17, 26, 38);
    private static readonly Brush Muted = FrozenBrush(142, 158, 180);
    private static readonly Pen Grid = new Pen(FrozenBrush(43, 56, 75), 1);
    private static readonly Brush Ping = FrozenBrush(118, 169, 255);
    private static readonly Brush Loss = FrozenBrush(247, 199, 125);
    private static readonly Brush Jitter = FrozenBrush(209, 167, 250);
    private IReadOnlyList<NetworkSample> samples = [];
    private double start, end = 1;
    private double? selected;

    internal void SetSamples(IReadOnlyList<NetworkSample> value)
    {
        samples = value;
        selected = null;
        ToolTip = null;
        InvalidateVisual();
    }

    internal void SetViewport(double from, double to)
    {
        start = from;
        end = to;
        ToolTip = null;
        InvalidateVisual();
    }

    internal string SelectTime(double seconds)
    {
        selected = seconds;
        InvalidateVisual();
        return Describe(Nearest(seconds));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth, height = ActualHeight;
        if (width < 120 || height < 140) return;
        dc.DrawRoundedRectangle(Background, null, new Rect(0, 0, width, height), 8, 8);
        NetworkSample[] visible = samples.Where(s => s.Seconds >= start && s.Seconds <= end).ToArray();
        double laneHeight = (height - 26) / 3;
        DrawSeries("Ping (ms)", 0, Ping, s => s.PingMs, 10);
        DrawSeries("Packet loss (%)", 1, Loss, s => s.PacketLossPercent, 1);
        DrawSeries("Peak jitter (ms)", 2, Jitter, s => s.PeakJitterMs, 1);
        DrawText(dc, start.ToString("F1") + " s", Left, height - 19, Muted);
        DrawText(dc, end.ToString("F1") + " s", width - 60, height - 19, Muted);
        if (selected is double cursor && cursor >= start && cursor <= end)
            dc.DrawLine(new Pen(Brushes.White, 1), new Point(X(cursor), 8), new Point(X(cursor), height - 26));

        void DrawSeries(string name, int lane, Brush brush, Func<NetworkSample, double?> value, double minimumScale)
        {
            double top = lane * laneHeight + 25, bottom = (lane + 1) * laneHeight - 4;
            double maximum = Math.Max(minimumScale, visible.Select(s => value(s) ?? 0).DefaultIfEmpty().Max());
            dc.DrawLine(Grid, new Point(Left, top), new Point(width - Right, top));
            dc.DrawLine(Grid, new Point(Left, bottom), new Point(width - Right, bottom));
            DrawText(dc, name, Left, top - 18, brush);
            DrawText(dc, maximum.ToString("0.##"), 5, top - 7, Muted);
            DrawText(dc, "0", 5, bottom - 7, Muted);
            var pen = new Pen(brush, 1.5);
            NetworkSample? previous = null;
            Point previousPoint = default;
            foreach (NetworkSample sample in visible)
            {
                if (value(sample) is not double amount) { previous = null; continue; }
                var point = new Point(X(sample.Seconds), bottom - (bottom - top) * amount / maximum);
                if (previous is not null && sample.Connection == previous.Connection
                    && sample.Seconds - previous.Seconds <= MaximumGapSeconds)
                    dc.DrawLine(pen, previousPoint, point);
                dc.DrawEllipse(brush, null, point, 1.8, 1.8);
                previous = sample;
                previousPoint = point;
            }
            if (!visible.Any(s => value(s).HasValue)) DrawText(dc, "No readings in view", Left + 12, (top + bottom) / 2 - 7, Muted);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double seconds = start + Math.Clamp((e.GetPosition(this).X - Left) / Math.Max(1, ActualWidth - Left - Right), 0, 1) * (end - start);
        ToolTip = Describe(Nearest(seconds));
    }

    private NetworkSample? Nearest(double seconds) => samples
        .Where(s => Math.Abs(s.Seconds - seconds) <= MaximumGapSeconds / 2)
        .MinBy(s => Math.Abs(s.Seconds - seconds));

    internal static string Describe(NetworkSample? sample, bool includeTime = true)
    {
        if (sample is null) return "No network sample near this time.";
        string prefix = includeTime ? $"{sample.Seconds:F3} s · " : "";
        if (sample.Source == "Offline") return prefix + "No remote server connection.";
        if (sample.Source != "Steam") return prefix + "Network statistics unavailable.";
        return $"{prefix}Ping {Measure(sample.PingMs, " ms")} · Packet loss {Measure(sample.PacketLossPercent, "%")} · Peak jitter {Measure(sample.PeakJitterMs, " ms")}";
    }

    private static string Measure(double? value, string unit) => value is double amount ? amount.ToString("0.##") + unit : "unavailable";
    private double X(double seconds) => Left + (ActualWidth - Left - Right) * (seconds - start) / (end - start);
    private void DrawText(DrawingContext dc, string text, double x, double y, Brush brush) =>
        dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 11, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(x, y));
    private static Brush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
