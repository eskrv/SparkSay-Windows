using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.IO;
using System.Diagnostics;
using SparkSay;
internal static class OverlayQa
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly Type Effects = typeof(WordEffects);
    private static readonly Type Kind = Effects.GetNestedType("EffectKind", BindingFlags.NonPublic)!;
    private static readonly Type Flight = Effects.GetNestedType("Flight", BindingFlags.NonPublic)!;
    private static readonly Type Visual = Effects.GetNestedType("FlightVisual", BindingFlags.NonPublic)!;
    private static readonly ConstructorInfo FlightCtor = Flight.GetConstructors(All).Single();
    private static readonly Typeface LabelFace = new("Segoe UI");
    [STAThread]
    static void Main(string[] args)
    {
        string dest = Path.GetFullPath(args.Length > 0 ? args[0] : "artifacts");
        Directory.CreateDirectory(dest);
        CheckPalette();
        CheckPaths();
        CheckDisabled();
        CheckLifecycle();
        CheckPlacement();
        CheckHiddenWindow();
        CheckMeter();
        WaveBoard(dest);
        EffectsBoard(dest);
        VarietyBoard(dest);
        Benchmark();
        Console.WriteLine("OFFSCREEN QA PASS");
    }
    static object MakeFlight(string kind, int seed, double duration = .50, Point? from = null, Point? to = null, string text = "Слово")
        => FlightCtor.Invoke(new object[] { Enum.Parse(Kind, kind),
            from ?? new Point(170, 150),
            to ?? new Point(266, 44),
            text,
            0d,
            duration,
            kind == "Fire" ? .70 : .86,
            1d,
            seed });
    static FrameworkElement MakeVisual(IEnumerable<object> flights, double time)
    {
        var elements = flights.ToArray();
        var a = Array.CreateInstance(Flight, elements.Length);
        for (int i = 0; i < elements.Length; i++)
            a.SetValue(elements[i], i);
        var v = (FrameworkElement)Activator.CreateInstance(Visual, true)!;
        Visual.GetField("Flights", All)!.SetValue(v, a);
        Visual.GetField("Time", All)!.SetValue(v, time);
        return v;
    }
    static void CheckPalette()
    {
        var palette = Flight.GetField("Tint", All)!;
        var shade = Flight.GetField("Shade", All)!;
        var seenFire = new HashSet<double>();
        var seenLightning = new HashSet<double>();
        Color? prev = null;
        double largest = 0;
        for (int i = 0; i < 400; i++)
        {
            var a = MakeFlight("Lightning", i);
            var c = (Color)palette.GetValue(a)!;
            seenLightning.Add((double)shade.GetValue(a)!);
            seenFire.Add((double)shade.GetValue(MakeFlight("Fire", i))!);
            if (prev is Color p)
                largest = Math.Max(largest, Math.Sqrt(Math.Pow(c.R - p.R, 2) + Math.Pow(c.G - p.G, 2) + Math.Pow(c.B - p.B, 2)));
            prev = c;
        }
        if (seenFire.Count != 20 || seenLightning.Count != 50 || largest > 38)
            throw new Exception("Palette continuity invalid");
        Console.WriteLine($"Palette: {seenLightning.Count} lightning shades, {seenFire.Count} fire shades, max RGB jump {largest:F1}");
    }
    static void CheckPaths()
    {
        var c1 = Flight.GetField("C1", All)!;
        var c2 = Flight.GetField("C2", All)!;
        var bounds = Flight.GetProperty("Bounds", All)!;
        var point = Flight.GetMethod("Position", All)!;
        var silhouettes = new HashSet<string>();
        foreach (var dir in new[] { new Point(150, 25), new Point(100, 175), new Point(310, 90), new Point(10, 90) })
        {
            for (int seed = 0; seed < 20; seed++)
            {
                var f = MakeFlight("Lightning", seed, from: new Point(150, 90), to: dir);
                var b = (Rect)bounds.GetValue(f)!;
                var p1 = (Point)c1.GetValue(f)!;
                var p2 = (Point)c2.GetValue(f)!;
                silhouettes.Add(p1 + "|" + p2);
                for (int j = 0; j <= 100; j++)
                {
                    var p = (Point)point.Invoke(f, new object[] { j / 100d })!;
                    if (!b.Contains(p))
                        throw new Exception("Flight clipping");
                }
                if (Math.Abs(dir.Y - 90) > Math.Abs(dir.X - 150) * .92 && Math.Abs(p2.Y - dir.Y) > Math.Abs(dir.Y - 90) * .04)
                    throw new Exception("Vertical flight has wrong tangent");
            }
        }
        Console.WriteLine($"Path bounds: 80 trajectories × 101 samples, {silhouettes.Count} control shapes");
    }
    static void CheckDisabled()
    {
        var method = Effects.GetMethod("TryEffect", All)!;
        var values = new object[] { "none", Enum.ToObject(Kind, 0) };
        if ((bool)method.Invoke(null, values)!)
            throw new Exception("Disabled effect selected");
    }
    static void CheckLifecycle()
    {
        using var overlay = new DictationOverlay();
        overlay.End("test");
        var wave = typeof(DictationOverlay).GetField("wave", All)!.GetValue(overlay)!;
        var timer = (System.Windows.Threading.DispatcherTimer)typeof(WaveVisual).GetField("timer", All)!.GetValue(wave)!;
        if (timer.IsEnabled)
            throw new Exception("Wave timer still running");
        overlay.Dispose();
        overlay.Dispose();
    }
    static void CheckPlacement()
    {
        var areas = new[] { new ScreenRect(0, 0, 1920, 1040),
            new ScreenRect(-3440, 0, 0, 1400),
            new ScreenRect(0, -1500, 2600, -40),
            new ScreenRect(0, 0, 640, 120) };
        foreach (var area in areas)
            foreach (var dpi in new[] { 1d, 1.25d, 1.5d, 1.75d, 2d })
            {
                var top = OverlayWindow.CalculatePlacement(area, true, 476, 96, dpi);
                var bottom = OverlayWindow.CalculatePlacement(area, false, 476, 96, dpi);
                foreach (var p in new[] { top, bottom })
                    if (p.Left < area.Left
                        || p.Right > area.Right
                        || p.Top < area.Top
                        || p.Bottom > area.Bottom
                        || p.Width <= 0
                        || p.Height <= 0)
                        throw new Exception("DPI bounds");
                if (top.Left != bottom.Left || Math.Abs(top.Width - Math.Min(area.Width, Math.Round(476 * dpi))) > 1)
                    throw new Exception("DPI size/centering");
            }
        Console.WriteLine("40 DPI placements passed incl. negative monitor coordinates, 100–200% scale");
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    static void CheckHiddenWindow()
    {
        var w = new OverlayWindow { Width = 150, Height = 50 };
        try
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
            long ex = GetWindowLongPtr(h, -20).ToInt64();
            if (IsWindowVisible(h) || (ex & 0x080000a0) != 0x080000a0 || w.ShowActivated || w.ShowInTaskbar)
                throw new Exception("Overlay native nonactivating flags");
        }
        finally
        {
            w.Close();
        }
        Console.WriteLine("Hidden HWND verified: noactivate, transparent, tool-window flags; not shown");
    }
    static void WaitDispatcher(int ms)
    {
        var f = new System.Windows.Threading.DispatcherFrame();
        var done = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        done.Tick += (_, _) =>
        {
            done.Stop();
            f.Continue = false;
        };
        done.Start();
        System.Windows.Threading.Dispatcher.PushFrame(f);
    }
    static void CheckMeter()
    {
        var w = new WaveVisual();
        var smooth = typeof(WaveVisual).GetField("smoothLevel", All)!;
        w.Reset();
        w.Start();
        for (int i = 0; i < 5; i++)
        {
            w.Level = .2f;
            WaitDispatcher(55);
        }
        double peak = (double)smooth.GetValue(w)!;
        WaitDispatcher(800);
        double released = (double)smooth.GetValue(w)!;
        w.Stop();
        if (peak < .50 || released > peak * .2)
            throw new Exception($"Wave release {peak} -> {released}");
        Console.WriteLine($"Meter attack/release: {peak:F3} -> {released:F3} after missing samples");
    }
    static void WaveBoard(string dest)
    {
        using var overlay = new DictationOverlay();
        var wave = (WaveVisual)typeof(DictationOverlay).GetField("wave", All)!.GetValue(overlay)!;
        var waveBox = (FrameworkElement)typeof(DictationOverlay).GetField("waveBox", All)!.GetValue(overlay)!;
        var transcript = (System.Windows.Controls.TextBlock)typeof(DictationOverlay).GetField("transcript", All)!.GetValue(overlay)!;
        var textBox = (FrameworkElement)typeof(DictationOverlay).GetField("transcriptBox", All)!.GetValue(overlay)!;
        var panel = (Window)typeof(DictationOverlay).GetField("panel", All)!.GetValue(overlay)!;
        var body = (FrameworkElement)panel.Content;
        var level = typeof(WaveVisual).GetField("smoothLevel", All)!;
        var phase = typeof(WaveVisual).GetField("phase", All)!;
        var board = new DrawingVisual();
        using (var dc = board.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(22, 29, 40)), null, new Rect(0, 0, 680, 422));
            Label(dc, "Waveform · idle / medium / strong", 16, 20, 17);
            for (int i = 0; i < 3; i++)
            {
                level.SetValue(wave, i * .48);
                phase.SetValue(wave, .8 + i * .45);
                wave.InvalidateVisual();
                waveBox.InvalidateVisual();
                waveBox.UpdateLayout();
                var bit = Raster(waveBox, 156, 38);
                RequireAlpha(bit, $"wave {i}");
                dc.DrawImage(bit, new Rect(25 + 218 * i, 65, 156, 38));
            }
            Label(dc, "Separate transcript · changing width", 16, 126, 17);
            level.SetValue(wave, .75);
            phase.SetValue(wave, 3.4d);
            wave.InvalidateVisual();
            textBox.Visibility = Visibility.Visible;
            transcript.Text = "Слова оживают прямо на экране";
            dc.DrawImage(Raster(body, 476, 96), new Rect(102, 160, 476, 96));
            dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 270, 680, 152));
            dc.DrawImage(Raster(body, 476, 96), new Rect(102, 300, 476, 96));
        }
        Save(board, 680, 422, Path.Combine(dest, "waveform-review.png"));
    }
    static void EffectsBoard(string dest)
    {
        var board = new DrawingVisual();
        string[] names = { "Lightning", "Fire", "Ice", "Metal", "Stardust" };
        double[] frames = { .09, .24, .40, .57 };
        const int w = 320, h = 180, header = 42;
        using (var dc = board.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(18, 24, 34)), null, new Rect(0, 0, w * 4, h * 5 + header));
            for (int c = 0; c < 4; c++)
                Label(dc, new[] { "Launch", "Mid-flight", "Arrival", "Impact" }[c], 25 + c * w, 12, 15);
            for (int r = 0; r < names.Length; r++)
            {
                for (int c = 0; c < frames.Length; c++)
                {
                    var f = MakeFlight(names[r], 30 + r * 19);
                    var v = MakeVisual(new[] { f }, frames[c]);
                    var raster = Raster(v, w, h);
                    RequireAlpha(raster, $"{names[r]} {frames[c]}");
                    // Alternate dark and bright editor-like background to expose
                    // contrast, then composite exactly the real transparent bitmap.
                    var rect = new Rect(c * w, header + r * h, w, h);
                    var bg = new SolidColorBrush((r + c) % 2 == 0 ? Color.FromRgb(31, 39, 51) : Color.FromRgb(232, 237, 244));
                    dc.DrawRectangle(bg, new Pen(Brushes.Gray, .35), rect);
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(95, 130, 140, 150)), .7),
                        new Point(rect.Left + 208, rect.Top + 57), new Point(rect.Right - 12, rect.Top + 57));
                    dc.DrawImage(raster, rect);
                    var text = new FormattedText(names[r],
                        System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        LabelFace,
                        13,
                        (r + c) % 2 == 0 ? Brushes.White : Brushes.Black,
                        1);
                    dc.DrawText(text, new Point(rect.Left + 10, rect.Top + 7));
                }
            }
        }
        Save(board, w * 4, h * 5 + header, Path.Combine(dest, "effects-review.png"));
    }
    // One sheet per effect: five consecutive words (so neighbouring colours and
    // shapes can be compared) at six moments, the last being the landing.
    static void VarietyBoard(string dest)
    {
        string[] names = { "Lightning", "Fire", "Ice", "Metal", "Stardust" };
        string[] words = { "привет", "слово", "распознавание", "и", "анимация" };
        double[] ages = { .07, .17, .27, .37, .47, .58 };
        const int w = 280, h = 180, header = 30;
        int first = int.TryParse(Environment.GetEnvironmentVariable("QA_SEED"), out var chosen) ? chosen : 40;
        foreach (var name in names)
        {
            var board = new DrawingVisual();
            using (var dc = board.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(18, 24, 34)),
                    null,
                    new Rect(0, 0, w * ages.Length, h * words.Length + header));
                Label(dc, name + " · seeds " + first + "–" + (first + words.Length - 1) + " · launch to landing", 12, 6, 14);
                for (int r = 0; r < words.Length; r++)
                    for (int c = 0; c < ages.Length; c++)
                    {
                        var from = new Point(40 + (r % 2) * 26, 150 - (r % 3) * 14);
                        var to = new Point(236 - (r % 2) * 40, 44 + (r % 3) * 16);
                        var f = MakeFlight(name, first + r, .50, from, to, words[r]);
                        var raster = Raster(MakeVisual(new[] { f }, ages[c]), w, h);
                        RequireAlpha(raster, $"{name} seed {first + r} at {ages[c]}");
                        var rect = new Rect(c * w, header + r * h, w, h);
                        dc.DrawRectangle(new SolidColorBrush(r % 2 == 0 ? Color.FromRgb(31, 39, 51) : Color.FromRgb(236, 240, 246)),
                            new Pen(Brushes.Gray, .35),
                            rect);
                        dc.DrawImage(raster, rect);
                    }
            }
            Save(board, w * ages.Length, h * words.Length + header, Path.Combine(dest, "variety-" + name.ToLowerInvariant() + ".png"));
        }
    }
    static void Benchmark()
    {
        string[] kinds = { "Lightning", "Fire", "Ice", "Metal", "Stardust" };
        var flights = Enumerable.Range(0, 8).Select(i => MakeFlight(kinds[i % 5],
            i,
            from: new Point(480 + i * 5, 460),
            to: new Point(790 - i * 34, 170),
            text: "слово")).ToArray();
        var v = MakeVisual(flights, .1);
        var time = Visual.GetField("Time", All)!;
        var elapsed = new List<double>();
        for (int i = 0; i < 24; i++)
        {
            time.SetValue(v, .1 + i * .02);
            v.InvalidateVisual();
            v.UpdateLayout();
            var sw = Stopwatch.StartNew();
            Raster(v, 960, 540);
            sw.Stop();
            elapsed.Add(sw.Elapsed.TotalMilliseconds);
        }
        elapsed.Sort();
        Console.WriteLine($"8-flight cropped 960×540 raster: median {elapsed[12]:F1} ms, p95 {elapsed[22]:F1} ms (offscreen CPU; not actual desktop FPS)");
    }
    static BitmapSource Raster(FrameworkElement visual, int width, int height)
    {
        visual.Measure(new Size(width, height));
        visual.Arrange(new Rect(0, 0, width, height));
        visual.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }
    static void RequireAlpha(BitmapSource bitmap, string name)
    {
        byte[] data = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(data, bitmap.PixelWidth * 4, 0);
        var n = 0;
        for (int i = 3; i < data.Length; i += 4)
            if (data[i] > 0)
                n++;
        if (n == 0)
            throw new Exception("Empty visual: " + name);
    }
    static void Label(DrawingContext dc, string text, double x, double y, double size)
    {
        var t = new FormattedText(text,
            System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelFace,
            size,
            Brushes.White,
            1);
        dc.DrawText(t, new Point(x, y));
    }
    static void Save(DrawingVisual v, int width, int height, string path)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(v);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
        Console.WriteLine(path);
    }
}