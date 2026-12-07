using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SparkSay;

static class AnimPerf
{
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE dm);
    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X, Y;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int a, b, c, d, e, f, g, h;
    }

    [STAThread]
    static void Main(string[] args)
    {
        var area = OverlayWindow.ForegroundWorkArea();
        var dm = new DEVMODE();
        dm.dmSize = (short)Marshal.SizeOf<DEVMODE>();
        EnumDisplaySettings(null, -1, ref dm);
        var origin = new Point(area.Left + area.Width / 2.0, area.Bottom - 70);
        GetDpiForMonitor(MonitorFromPoint(new POINT { X = (int)origin.X, Y = (int)origin.Y }, 2), 0, out uint dx, out _);
        double dpi = dx / 96.0;
        double hz = dm.dmDisplayFrequency > 1 ? dm.dmDisplayFrequency : 60;
        double vsync = 1000.0 / hz;
        Console.WriteLine($"work area {area.Width}x{area.Height} px, scale {dpi:P0}, refresh {hz} Hz ({vsync:F1} ms), WPF tier {RenderCapability.Tier >> 16}");
        var scenarios = new (string Name, Vector Offset)[]
        {
            ("near", new Vector(-170, -210)),
            ("mid", new Vector(-area.Width * .22, -area.Height * .42)),
            ("far", new Vector(-area.Width * .40, -area.Height * .78)),
        };
        string[] kinds = args.Length > 0 ? args : new[] { "Lightning", "Fire", "Ice", "Metal", "Stardust" };
        string[] words = { "привет", "как", "дела", "сегодня", "распознавание", "и", "анимация", "слов" };
        using var effects = new WordEffects();
        if (Environment.GetEnvironmentVariable("ANIM_WARM") == "1")
        {
            var w0 = Stopwatch.StartNew();
            effects.Warm();
            Console.WriteLine($"warm-up took {w0.ElapsedMilliseconds} ms");
        }
        Console.WriteLine($"{"effect",-10}{"path",-6}{"frames",7}{"median",8}{"p95",7}{"p99",7}{"max",7}{"dropped",9}{"ui p95",8}{"ui max",8}");
        foreach (var kind in kinds)
            foreach (var (name, offset) in scenarios)
            {
                var dest = origin + offset;
                var intervals = new List<double>();
                var uiWork = new List<double>();
                TimeSpan last = TimeSpan.MinValue;
                long began = Stopwatch.GetTimestamp();
                int index = 0;
                bool burst = false;
                EventHandler render = (_, e) =>
                {
                    var time = ((RenderingEventArgs)e).RenderingTime;
                    if (time == last)
                        return;
                    if (last != TimeSpan.MinValue && Stopwatch.GetElapsedTime(began).TotalMilliseconds > 350)
                        intervals.Add((time - last).TotalMilliseconds);
                    last = time;
                    long t0 = Stopwatch.GetTimestamp();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded,
                        new Action(() => uiWork.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds)));
                };
                void Launch()
                {
                    var w = words[index % words.Length];
                    effects.Fly(area, origin, dest + new Vector((index % 5) * 46, (index % 3) * 9), w, kind, .8, 1, dpi);
                    index++;
                }
                int gap = int.TryParse(Environment.GetEnvironmentVariable("ANIM_GAP"), out var g) ? g : 300;
                bool noBurst = Environment.GetEnvironmentVariable("ANIM_NOBURST") == "1";
                burst = noBurst;
                var pump = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(gap) };
                pump.Tick += (_, _) =>
                {
                    Launch();
                    if (!burst && Stopwatch.GetElapsedTime(began).TotalMilliseconds > 1400)
                    {
                        burst = true;
                        for (int i = 0; i < 5; i++)
                            Launch();
                    }
                };
                var frame = new DispatcherFrame();
                var done = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(2800) };
                done.Tick += (_, _) =>
                {
                    done.Stop();
                    pump.Stop();
                    frame.Continue = false;
                };
                CompositionTarget.Rendering += render;
                Launch();
                pump.Start();
                done.Start();
                Dispatcher.PushFrame(frame);
                CompositionTarget.Rendering -= render;
                effects.Clear();
                intervals.Sort();
                uiWork.Sort();
                double P(List<double> a, double p) => a.Count == 0 ? 0 : a[(int)((a.Count - 1) * p)];
                int dropped = intervals.Count(v => v > vsync * 1.5);
                Console.WriteLine($"{kind,-10}{name,-6}{intervals.Count,7}{P(intervals, .5),8:F1}{P(intervals, .95),7:F1}{P(intervals, .99),7:F1}{P(intervals, 1),7:F1}{dropped,6} {100.0 * dropped / Math.Max(1, intervals.Count),2:F0}%{P(uiWork, .95),8:F1}{P(uiWork, 1),8:F1}");
                var pause = new DispatcherFrame();
                var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                wait.Tick += (_, _) =>
                {
                    wait.Stop();
                    pause.Continue = false;
                };
                wait.Start();
                Dispatcher.PushFrame(pause);
            }
    }
}
