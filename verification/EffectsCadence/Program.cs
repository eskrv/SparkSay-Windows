using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SparkSay;

static class Cadence
{
    [STAThread]
    static void Main(string[] args)
    {
        // Transparent, click-through visual over a small area; no input is sent.
        var area = OverlayWindow.ForegroundWorkArea();
        var x = area.Left + area.Width * .70;
        var y = area.Top + area.Height * .78;
        using var effects = new WordEffects();
        var visual = typeof(WordEffects).GetField("visual", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(effects)!;
        var time = visual.GetType().GetField("Time", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        var sw = Stopwatch.StartNew();
        double prior = 0, priorEffect = 0, oldTime = -1;
        int sampled = 0;
        var frames = new List<double>();
        var changes = new List<double>();
        EventHandler render = (_, _) =>
        {
            double now = sw.Elapsed.TotalMilliseconds;
            if (now < 400)
            {
                prior = priorEffect = now;
                oldTime = (double)time.GetValue(visual)!;
                return;
            }
            if (prior > 0)
                frames.Add(now - prior);
            prior = now;
            double tick = (double)time.GetValue(visual)!;
            if (oldTime != tick)
            {
                if (priorEffect > 0)
                    changes.Add(now - priorEffect);
                priorEffect = now;
                oldTime = tick;
            }
            sampled++;
        };
        var pump = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(80) };
        int seed = 0;
        string[] kinds = args.Length > 0 ? args : new[] { "lightning" };
        pump.Tick += (_, _) =>
        {
            effects.Fly(area, new Point(x, y), new Point(x + 120 + (seed % 4) * 24, y - 165), "sample", kinds[seed % kinds.Length], .8, 1);
            seed++;
        };
        var frame = new DispatcherFrame();
        var done = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(3) };
        done.Tick += (_, _) =>
        {
            done.Stop();
            pump.Stop();
            frame.Continue = false;
        };
        CompositionTarget.Rendering += render;
        pump.Start();
        done.Start();
        Dispatcher.PushFrame(frame);
        CompositionTarget.Rendering -= render;
        effects.Clear();
        static string Report(List<double> a)
        {
            a.Sort();
            return a.Count == 0
                ? "n/a"
                : $"{a.Count} samples median={a[a.Count / 2]:F1}ms p95={a[(int)((a.Count - 1) * .95)]:F1}ms max={a[^1]:F1}ms";
        }
        Console.WriteLine($"WPF tier {RenderCapability.Tier >> 16}; actual render-event intervals: {Report(frames)}");
        Console.WriteLine($"Effect state-change intervals observed at render: {Report(changes)}");
        if (sampled < 10 || changes.Count < 10)
            throw new Exception("Not enough rendering samples");
    }
}
