using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Companion.App;
using Companion.Core;
using System.Reflection;
using System.Text.Json;

internal static class NetworkTimelineTests
{
    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var window = new MainWindow(rendering: true)
        {
            ShowInTaskbar = false, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual, Height = 970
        };
        var mode = (ComboBox)window.FindName("Mode");
        if ((mode.SelectedItem as ComboBoxItem)?.Content as string != "Deep")
            throw new InvalidOperationException("Deep must be preselected.");

        string frames = Path.Combine(root, "frames.csv");
        await File.WriteAllTextAsync(frames,
            "UtcTimestamp,ElapsedMs,FrameIntervalMs,NetworkSource,NetworkConnection,NetworkPingMs,NetworkPacketLossPercent,NetworkPeakJitterMs\n"
            + "2026-09-27T12:00:00Z,0,0,Steam,1,25,0,0\n"
            + "2026-09-27T12:00:01Z,1000,20,Steam,1,25,0,0\n"
            + "2026-09-27T12:00:02Z,2000,20,Offline,0,,,\n"
            + "2026-09-27T12:00:03Z,3000,100,Steam,2,140,8,12\n"
            + "2026-09-27T12:00:04Z,4000,20,Steam,2,140,8,12\n");
        window.Show();
        await window.LoadCaptureAsync(frames, remember: false, restoreComparison: false);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var graph = (NetworkChart)window.FindName("NetworkTimeline");
        var selected = (TextBlock)window.FindName("SelectedFrame");
        if (graph.Visibility != Visibility.Visible || !selected.Text.Contains("Ping 140 ms", StringComparison.Ordinal))
            throw new InvalidOperationException("Selecting a frame spike did not expose its aligned network observation.");

        int width = (int)graph.ActualWidth, height = (int)graph.ActualHeight, stride = width * 4;
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
            context.DrawRectangle(new VisualBrush(graph), null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var pixels = new byte[height * stride];
        bitmap.CopyPixels(pixels, stride, 0);
        bool HasSeriesColor(int xStart, int xEnd, int yStart, int yEnd, byte r, byte g, byte b)
        {
            for (int y = yStart; y < yEnd; y++)
            for (int x = xStart; x < xEnd; x++)
            {
                int i = y * stride + x * 4;
                // A 1.5-DIP stroke can straddle rows. Accept its antialiased
                // pixels while keeping the tolerance below the grid/background contrast.
                if (Math.Abs(pixels[i] - b) <= 64 && Math.Abs(pixels[i + 1] - g) <= 64 && Math.Abs(pixels[i + 2] - r) <= 64)
                    return true;
            }
            return false;
        }
        int X(double fraction) => (int)(45 + (width - 53) * fraction);
        bool ping = HasSeriesColor(X(.80), X(.95), 21, 45, 118, 169, 255);
        bool loss = HasSeriesColor(X(.80), X(.95), 86, 108, 247, 199, 125);
        bool jitter = HasSeriesColor(X(.80), X(.95), 151, 175, 209, 167, 250);
        bool gap = !HasSeriesColor(X(.43), X(.57), 21, 65, 118, 169, 255);
        if (!ping || !loss || !jitter || !gap)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var image = File.Create(Path.Combine(root, "timeline-failure.png"));
            encoder.Save(image);
            throw new InvalidOperationException($"Rendered timeline at {graph.ActualWidth}x{graph.ActualHeight}: ping={ping}, loss={loss}, jitter={jitter}, disconnect gap={gap}. Evidence in {root}.");
        }
        var chartType = typeof(NetworkChart);
        const System.Reflection.BindingFlags chartMethods = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        chartType.GetMethod("SetViewport", chartMethods)!.Invoke(graph, [3.3, 3.5]);
        var zoomed = (string)chartType.GetMethod("SelectTime", chartMethods)!.Invoke(graph, [3.4])!;
        if (!zoomed.Contains("3.000 s", StringComparison.Ordinal) || !zoomed.Contains("Ping 140 ms", StringComparison.Ordinal))
            throw new InvalidOperationException("Zoom hid the nearest valid network reading.");

        await VerifyRecordTabAsync(window, root);
        window.Close();
        Console.WriteLine("PASS Deep is preselected and the Results network graph renders three aligned series with a disconnect gap.");
    }

    private static async Task VerifyRecordTabAsync(MainWindow window, string root)
    {
        const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
        var reset = typeof(MainWindow).GetMethod("ResetLiveNetwork", methods)!;
        var update = typeof(MainWindow).GetMethod("UpdateLiveNetwork", methods)!;
        var chart = (NetworkChart)window.FindName("LiveNetworkTimeline");
        var label = (TextBlock)window.FindName("LiveNetworkStatus");
        var tabs = (TabControl)window.FindName("Tabs");
        tabs.SelectedIndex = 0;
        var legacy = JsonSerializer.Deserialize<RecorderStatus>("""{ "SupportsNetworkTelemetry": true }""")!;
        reset.Invoke(window, [legacy, "legacy"]);
        if (chart.Visibility != Visibility.Collapsed || !label.Text.Contains("updated recorder", StringComparison.Ordinal))
            throw new InvalidOperationException("Older recorders must explain why live network readings are unavailable.");

        var status = JsonSerializer.Deserialize<RecorderStatus>("""
            {
                "SupportsLiveNetworkTelemetry": true,
                "ElapsedSeconds": 4,
                "RecentNetwork": [
                    { "Seconds": 0.5, "Source": "Steam", "Connection": 1, "PingMs": 1, "PacketLossPercent": 0, "PeakJitterMs": 0 },
                    { "Seconds": 1.5, "Source": "Steam", "Connection": 1, "PingMs": 1, "PacketLossPercent": 0, "PeakJitterMs": 0 }
                ]
            }
            """)!;
        reset.Invoke(window, [status, "active"]);
        update.Invoke(window, [status]);
        var frames = (FrameChart)window.FindName("LiveChart");
        frames.SetFrames([new(0, 16, DateTimeOffset.UnixEpoch), new(4, 16, DateTimeOffset.UnixEpoch.AddSeconds(4))]);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (chart.Visibility != Visibility.Visible || !label.Text.Contains("Ping 1 ms · Packet loss 0% · Peak jitter 0 ms", StringComparison.Ordinal))
            throw new InvalidOperationException("The Record tab lost zero loss or zero jitter from the live reply.");
        int width = (int)chart.ActualWidth, height = (int)chart.ActualHeight;
        if (width < 120 || height < 140) throw new InvalidOperationException("The Record tab network graph did not arrange.");
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
            context.DrawRectangle(new VisualBrush(chart), null, new Rect(0, 0, width, height));
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        var pixels = new byte[height * width * 4];
        image.CopyPixels(pixels, width * 4, 0);
        int x = (int)(45 + (width - 53) / 4.0);
        int baseline = height - 30;
        bool flat = Enumerable.Range(x - 5, 11).All(column =>
            Enumerable.Range(baseline - 2, 5).Any(row =>
            {
                int i = (row * width + column) * 4;
                return pixels[i] > 180 && pixels[i + 1] > 100 && pixels[i + 2] > 150 && pixels[i] - pixels[i + 1] > 37;
            }));
        if (!flat)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(root, "record-zero-jitter-failure.png"));
            encoder.Save(file);
            throw new InvalidOperationException($"Measured zero jitter did not draw a flat line at ({x}, {baseline}) in the {width} by {height} Record chart.");
        }

        status.RecentNetwork = [status.RecentNetwork[1], new(2.5, "Steam", 1, 1, 0, null)];
        update.Invoke(window, [status]);
        if (!label.Text.Contains("Peak jitter unavailable", StringComparison.Ordinal))
            throw new InvalidOperationException("An unavailable reading was shown as zero or backfilled with the previous reading.");
        reset.Invoke(window, [status, "next"]);
        if (!label.Text.Contains("first Steam network reading", StringComparison.Ordinal))
            throw new InvalidOperationException("The previous capture leaked live readings into a new capture.");
        Console.WriteLine("PASS Record shows live ping and loss, plots measured zero jitter flat, labels unavailable jitter, and resets between sessions.");
    }
}
