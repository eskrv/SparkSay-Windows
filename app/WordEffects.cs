using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SparkSay;

/// <summary>
/// Independent renderer for word-flight feedback. The clock is time-based
/// rather than frame based; overload drops visual flights, never text.
/// </summary>
internal sealed class WordEffects : IDisposable
{
    private readonly OverlayWindow window = new();
    private readonly FlightVisual visual = new();
    private bool rendering;
    private TimeSpan lastRenderTime = TimeSpan.MinValue;
    private readonly Stopwatch clock = new();
    private ScreenRect workArea;
    private ScreenRect stage;
    private int serial;
    private bool disposed;
    private readonly List<Flight> flights = new(8);

    internal WordEffects()
    {
        window.Content = visual;

    }

    internal void Fly(ScreenRect work, Point originPixels, Point destinationPixels, string word, string effect,
        double opacity, double size, double dpi = 1)
    {
        if (disposed || !TryEffect(effect, out var kind) || !double.IsFinite(opacity)
            || opacity <= 0 || !work.Contains(destinationPixels) || !SystemParameters.ClientAreaAnimation) return;
        if (word.Length > 48) word = word[..48] + "…";
        if (!double.IsFinite(size)) size = 1;
        if (!double.IsFinite(dpi) || dpi <= 0) return;

        // Keep positions in the monitor's DIP coordinate space, independent of
        // the cropped transparent surface. No full-monitor bitmap per frame.
        Point a = new((originPixels.X - work.Left) / dpi, (originPixels.Y - work.Top) / dpi);
        Point b = new((destinationPixels.X - work.Left) / dpi, (destinationPixels.Y - work.Top) / dpi);
        if (!double.IsFinite(a.X + a.Y + b.X + b.Y) || (b - a).Length < 3) return;
        if (!window.IsVisible || work != workArea)
        {
            Clear();
            workArea = work;
            clock.Restart();
        }
        if (flights.Count >= 48) flights.RemoveAt(0);
        serial = (serial + 1) % 1000000;
        var seed = serial;
        a += new Vector((Noise((uint)seed, 6) - .5) * 24, (Noise((uint)seed, 10) - .5) * 10);
        var flight = new Flight(kind, a, b, word, clock.Elapsed.TotalSeconds,
            0.37 + 0.13 * Noise((uint)seed, 1),
            Math.Clamp(opacity, 0.05, 1), Math.Clamp(size, 0.35, 1.7), seed);
        flights.Add(flight);
        var bounds = flight.Bounds;
        if (stage.Width <= 0) bounds.Inflate(72, 72);
        // Retain an existing stage while active flights fit. Expand at most
        // when required; clipping outside the monitor is intentional.
        var next = new ScreenRect(
            Math.Max(work.Left, work.Left + (int)Math.Floor(bounds.Left * dpi)),
            Math.Max(work.Top, work.Top + (int)Math.Floor(bounds.Top * dpi)),
            Math.Min(work.Right, work.Left + (int)Math.Ceiling(bounds.Right * dpi)),
            Math.Min(work.Bottom, work.Top + (int)Math.Ceiling(bounds.Bottom * dpi)));
        if (stage.Width > 0)
            next = new ScreenRect(Math.Min(stage.Left, next.Left), Math.Min(stage.Top, next.Top), Math.Max(stage.Right, next.Right), Math.Max(stage.Bottom, next.Bottom));
        if (next.Width <= 0 || next.Height <= 0) { flights.Remove(flight); return; }
        if (!window.IsVisible || next != stage)
        {
            stage = next;
            visual.Origin = new Point((stage.Left - work.Left) / dpi, (stage.Top - work.Top) / dpi);
            window.Cover(stage);
        }
        flight.Start = clock.Elapsed.TotalSeconds + Math.Min(0.60, flights.Count * 0.025);
        visual.Flights = flights;
        visual.Time = clock.Elapsed.TotalSeconds;
        visual.InvalidateVisual();
        StartRendering();
    }

    internal void Clear()
    {
        StopRendering();
        clock.Stop();
        flights.Clear();
        stage = default;
        window.Hide();
        visual.InvalidateVisual();
    }

    private static bool TryEffect(string? name, out EffectKind kind)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "lightning": case "молния": case "молнии": kind = EffectKind.Lightning; return true;
            case "fire": case "огонь": kind = EffectKind.Fire; return true;
            case "ice": case "лёд": case "лед": kind = EffectKind.Ice; return true;
            case "metal": case "liquidmetal": case "liquid metal": case "жидкий металл": kind = EffectKind.Metal; return true;
            case "stardust": case "star dust": case "звёздная пыль": case "звездная пыль": kind = EffectKind.Stardust; return true;
            default: kind = default; return false;
        }
    }

    private void StartRendering()
    {
        if (rendering) return;
        rendering = true; lastRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
    }
    private void StopRendering()
    {
        if (!rendering) return;
        CompositionTarget.Rendering -= OnRendering;
        rendering = false;
    }
    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs frame)
        {
            if (frame.RenderingTime == lastRenderTime) return;
            lastRenderTime = frame.RenderingTime;
        }
        Tick();
    }

    private void Tick()
    {
        var now = clock.Elapsed.TotalSeconds;
        flights.RemoveAll(f => now >= f.Start + f.Duration + 0.25);
        if (flights.Count == 0)
        {
            Clear();
        }
        visual.Time = now;
        visual.InvalidateVisual();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        StopRendering();
        flights.Clear();
        window.Close();
    }

    private enum EffectKind { Lightning, Fire, Ice, Metal, Stardust }

    private sealed class Flight
    {
        internal readonly EffectKind Kind;
        internal readonly Point A, B, C1, C2;
        internal readonly string Text;
        internal double Start;
        internal readonly double Duration, Opacity, Size;
        internal Geometry? Glyph;
        internal double GlyphDpi;
        internal System.Windows.Size GlyphSize;
        internal readonly uint Seed;
        internal readonly Color Tint;
        internal readonly double Variation;
        internal readonly double Shade;
        internal readonly int Variant;
        internal Rect Bounds
        {
            get
            {
                var r = new Rect(A, B); r.Union(C1); r.Union(C2);
                r.Inflate(Math.Max(90, Text.Length * 7 * Math.Sqrt(Size)) + 35 * Size, 55 * Math.Max(1, Size));
                return r;
            }
        }
        internal Flight(EffectKind kind, Point a, Point b, string text, double start, double duration,
            double opacity, double size, int seed)
        {
            Kind = kind; A = a; B = b; Text = text; Start = start; Duration = duration;
            Opacity = opacity; Size = size; Seed = (uint)seed;
            Variation = Noise(Seed, 5);
            Variant = (seed * 3 + seed / 4) % 4;
            var delta = b - a;
            double distance = Math.Max(1, delta.Length);
            Vector tangent = delta; tangent.Normalize();
            Vector n = new(-tangent.Y, tangent.X);
            double side = seed / 5 % 2 == 0 ? 1 : -1;
            double extent = Math.Min(116, distance * .28) * (.66 + Noise(Seed, 2) * .34);
            int trajectory = seed % 5;
            var (first, second) = trajectory switch
            {
                0 => (side * extent, side * extent * .65),
                1 => (-side * extent, -side * extent * .37),
                2 => (side * extent * 1.18, -side * extent * .8),
                3 => (side * extent * .12, -side * extent * 1.15),
                _ => (-side * extent * .48, side * extent * .14)
            };
            C1 = a + delta * (trajectory == 3 ? .45 : .27) + n * first;
            bool vertical = Math.Abs(delta.Y) > Math.Abs(delta.X) * .92;
            double arrivalSide = seed % 2 == 0 ? 1 : -1;
            C2 = vertical
                ? new Point(b.X - arrivalSide * Math.Min(76, Math.Max(22, distance * .18)), b.Y - delta.Y * .035)
                : a + delta * .78 + n * second;
            Shade = kind switch { EffectKind.Lightning => Reflected(seed, 50, 3) / 49d, EffectKind.Fire => Reflected(seed, 20, 3) / 19d, _ => Reflected(seed, 64, 3) / 63d };
            double violet = Math.Max(0, (3 - Math.Abs(seed % 197 - 98)) / 3d) * .23;
            Tint = kind switch
            {
                EffectKind.Lightning => Blend(Blend(Color.FromRgb(59, 176, 255), Color.FromRgb(214, 242, 255), Shade), Color.FromRgb(166, 138, 255), violet),
                EffectKind.Fire => Blend(Color.FromRgb(255, 79, 17), Color.FromRgb(255, 173, 41), Shade),
                EffectKind.Ice => Blend(Color.FromRgb(97, 201, 255), Color.FromRgb(148, 222, 255), Shade),
                EffectKind.Metal => Blend(Color.FromRgb(158, 191, 214), Color.FromRgb(212, 191, 189), Shade),
                _ => Blend(Color.FromRgb(242, 165, 40), Color.FromRgb(255, 229, 148), Shade)
            };
        }

        internal Point Position(double t)
        {
            t = Math.Clamp(t, 0, 1);
            double u = 1 - t;
            return new Point(
                u * u * u * A.X + 3 * u * u * t * C1.X + 3 * u * t * t * C2.X + t * t * t * B.X,
                u * u * u * A.Y + 3 * u * u * t * C1.Y + 3 * u * t * t * C2.Y + t * t * t * B.Y);
        }
    }

    private sealed class FlightVisual : FrameworkElement
    {
        internal IReadOnlyList<Flight> Flights = Array.Empty<Flight>();
        internal double Time;
        internal Point Origin;
        private static readonly Typeface WordTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal,
            FontWeights.SemiBold, FontStretches.Normal);

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.PushTransform(new TranslateTransform(-Origin.X, -Origin.Y));
            foreach (var flight in Flights)
            {
                double age = Time - flight.Start;
                if (age < 0) continue; if (age < flight.Duration) RenderFlight(dc, flight, age);
                else RenderImpact(dc, flight, (age - flight.Duration) / 0.25);
            }
            dc.Pop();
        }

        private void RenderFlight(DrawingContext dc, Flight f, double age)
        {
            double raw = Math.Clamp(age / f.Duration, 0, 1);
            // Smooth deceleration into the insertion caret, without tying the
            // actual insertion timing to the animation.
            double ease = f.Seed % 5 == 4 ? 3.15 : 1.35 + Noise(f.Seed, 4) * 1.15;
            double ramp = raw * raw * (3 - 2 * raw);
            double t = .44 * (1 - Math.Pow(1 - raw, ease)) + .56 * ramp;
            Point head = f.Position(t);
            double fade = f.Opacity * Math.Min(1, raw * 8 + .05) * Math.Min(1, (1 - raw) * 8 + 0.10);
            double tail = f.Kind == EffectKind.Lightning ? 0.08 + f.Variation * .08 : 0.20 + f.Variation * .10;
            double from = Math.Max(0, t - tail);
            switch (f.Kind)
            {
                case EffectKind.Lightning: RenderLightning(dc, f, from, t, age, fade); break;
                case EffectKind.Fire: RenderFire(dc, f, from, t, age, fade); break;
                case EffectKind.Ice: RenderIce(dc, f, from, t, age, fade); break;
                case EffectKind.Metal: RenderMetal(dc, f, from, t, age, fade); break;
                case EffectKind.Stardust: RenderDust(dc, f, from, t, age, fade); break;
            }
            // Animated perspective: words arrive settled at baseline rather
            // than a rigid flat stamp, especially on steep vertical flights.
            bool special = f.Kind is EffectKind.Ice or EffectKind.Metal or EffectKind.Stardust;
            double zoom = raw < .2 ? Lerp(special ? .8 : .43, special ? 1.03 : 1.15, raw / .2)
                : Lerp(special ? 1.03 : 1.15, .86, (raw - .2) / .8);
            double bend = (Noise(f.Seed, 7) - .5) * (special ? 9 : 25) * (1 - raw);
            double pitch = (Math.Abs(f.B.Y - f.A.Y) > Math.Abs(f.B.X - f.A.X) * .92 ? .30 : .10) * (1 - raw);
            double wordAlpha = Math.Min(1, raw * 8 + .02) * Math.Min(1, (1 - raw) * 15);
            if (!special && raw > .08)
            {
                DrawWord(dc, f, f.Position(Math.Max(0, t - .035)), zoom, bend, pitch, f.Tint, fade * .17, false);
                DrawWord(dc, f, f.Position(Math.Max(0, t - .067)), zoom, bend, pitch, f.Tint, fade * .08, false);
            }
            DrawWord(dc, f, head, zoom, bend, pitch, Blend(Colors.White, f.Tint, special ? .05 : .1), wordAlpha, true);
        }

        private void DrawWord(DrawingContext dc, Flight f, Point head, double zoom, double bend, double pitch, Color color, double opacity, bool shadow)
        {
            if (opacity <= 0) return;
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (f.Glyph == null || f.GlyphDpi != dpi)
            {
                var word = new FormattedText(f.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, WordTypeface, 17 * Math.Sqrt(f.Size), Brushes.White, dpi);
                f.GlyphSize = new System.Windows.Size(word.Width, word.Height);
                f.Glyph = word.BuildGeometry(new Point(0, 0));
                f.Glyph.Freeze(); f.GlyphDpi = dpi;
            }
            var origin = new Point(head.X - f.GlyphSize.Width / 2, head.Y - f.GlyphSize.Height / 2);
            dc.PushTransform(new ScaleTransform(zoom, zoom * (1 - pitch), head.X, head.Y));
            dc.PushTransform(new RotateTransform(bend, head.X, head.Y));
            dc.PushTransform(new TranslateTransform(origin.X, origin.Y));
            if (shadow)
            {
                dc.PushTransform(new TranslateTransform(.75, 1));
                dc.DrawGeometry(Brush(Colors.Black, opacity * .68), null, f.Glyph);
                dc.Pop();
            }
            dc.DrawGeometry(Brush(color, opacity), null, f.Glyph);
            dc.Pop(); dc.Pop(); dc.Pop();
        }

        private static void RenderLightning(DrawingContext dc, Flight f, double from, double to, double age, double fade)
        {
            int count = 11 + f.Variant * 3;
            var points = new List<Point>(count);
            for (int i = 0; i < count; i++)
            {
                double u = i / (count - 1d), t = from + (to - from) * u;
                var (p, n, _) = Frame(f, t);
                double noise = SmoothNoise(f.Seed, i, age * 20) * (2.7 + 4 * f.Variation) * f.Size;
                points.Add(p + n * noise * Math.Sin(u * Math.PI));
            }
            double flicker = .70 + .30 * (SmoothNoise(f.Seed, 7, age * 18) + 1) / 2;
            fade *= flicker;
            var bolt = StrokePath(points);
            Stroke(dc, bolt, f.Tint, fade * 0.10, 11 * f.Size);
            Stroke(dc, bolt, f.Tint, fade * 0.24, 5 * f.Size);
            Stroke(dc, bolt, f.Tint, fade * 0.82, 1.7 * f.Size);
            Stroke(dc, bolt, Colors.White, fade * 0.82, 0.7 * f.Size);
            if (f.Variant is 1 or 3)
            {
                var second = Path(f, from, to, count, 3.4 * f.Size);
                Stroke(dc, second, f.Tint, fade * .38, 1.45 * f.Size);
            }
            for (int k = 2; k < count - 1; k += 3)
            {
                if (Noise(f.Seed, k + 191) < 0.42) continue;
                double u = k / (count - 1d);
                var (_, n, tan) = Frame(f, from + (to - from) * u);
                n *= Noise(f.Seed, k + 194) < 0.5 ? 1 : -1;
                var p = points[k];
                var branch = new[] { p, p + n * 5 * f.Size - tan * 5, p + n * 12 * f.Size - tan * 8,
                    p + n * 15 * f.Size - tan * 16 };
                Stroke(dc, branch, f.Tint, fade * 0.22, 2);
                Stroke(dc, branch, Colors.White, fade * 0.5, 0.5);
            }
        }

        private static void RenderFire(DrawingContext dc, Flight f, double from, double to, double age, double fade)
        {
            // A textured, turbulent flame plume follows the head tangent.
            var (head, _, direction) = Frame(f, to);
            int frame = (int)(age * 42 + f.Seed) % 16;
            int shade = (int)Math.Round(f.Shade * 19);
            var texture = FlameTexture.Frame(shade, frame);
            double plumeW = Math.Max(70, f.Text.Length * 7 + 42) * f.Size * (.82 + f.Variation * .52);
            double plumeH = 36 * f.Size * (.75 + Noise(f.Seed, 17) * .5);
            dc.PushOpacity(Math.Clamp(fade, 0, 1));
            dc.PushTransform(new RotateTransform(Math.Atan2(direction.Y, direction.X) * 180 / Math.PI, head.X, head.Y));
            dc.DrawImage(texture, new Rect(head.X - plumeW * .8, head.Y - plumeH * .5, plumeW, plumeH));
            dc.Pop(); dc.Pop();
            for (int i = 0; i < 14; i++)
            {
                double u = (i + 0.5) / 22;
                double t = from + u * (to - from);
                var (p, n, tangent) = Frame(f, t);
                double jitter = SmoothNoise(f.Seed, i + 30, age * 12);
                p += n * jitter * (7 - 4 * u) * f.Size;
                double length = (5 + Noise(f.Seed, i + 82) * 10) * (0.4 + u) * f.Size;
                double alpha = fade * (0.12 + u * 0.25) * (0.5 + 0.5 * Noise(f.Seed, i + 90));
                var c = Blend(f.Tint, Color.FromRgb(255, 235, 153), Math.Pow(u, 2) * 0.72);
                var tongue = new[] { p - tangent * length, p - tangent * length * 0.45 + n * jitter * 2,
                    p, p + tangent * 2 };
                if (i % 4 == 0) Stroke(dc, tongue, c, alpha * .42, 1.2 * f.Size);
                if (i % 3 == 0)
                {
                    double r = 0.6 + Noise(f.Seed, i + 69) * 1.6;
                    dc.DrawEllipse(Brush(c, alpha), null, p - tangent * 2 + n * jitter * 3, r, r);
                }
            }
        }

        private static void RenderIce(DrawingContext dc, Flight f, double from, double to, double age, double fade)
        {
            var trail = Path(f, from, to, 16, 0);
            Stroke(dc, trail, f.Tint, fade * .075, 13 * f.Size);
            Stroke(dc, trail, f.Tint, fade * .20, 5 * f.Size);
            Stroke(dc, trail, Color.FromRgb(54, 136, 172), fade * .22, 1.2 * f.Size);
            for (int i = 0; i < 19; i++)
            {
                double u = (i + 1) / 20d;
                var (p, n, tangent) = Frame(f, from + (to - from) * u);
                p += n * (Noise(f.Seed, i + 1) - 0.5) * 23 * f.Size;
                double r = (1.1 + 3.5 * Noise(f.Seed, i + 14)) * f.Size;
                double spin = Noise(f.Seed, i + 80) * Math.PI + age * 2;
                Vector axis = tangent * Math.Cos(spin) + n * Math.Sin(spin);
                Vector cross = new(-axis.Y, axis.X);
                var polygon = new[] { p + axis * r * 1.8, p + cross * r * .69, p - axis * r,
                    p - cross * r * .69 };
                double a = fade * (.22 + .78 * u);
                var frozen = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = polygon[1],
                    EndPoint = polygon[3],
                    Opacity = a * .88,
                    GradientStops = new GradientStopCollection {
                        new(Color.FromRgb(235,253,255),0),new(f.Tint,.38),
                        new(Color.FromRgb(60,140,171),.72),new(Color.FromRgb(192,242,255),1)
                    }
                };
                dc.DrawGeometry(frozen, null, Polygon(polygon));
                Stroke(dc, polygon.Append(polygon[0]).ToArray(), Color.FromRgb(65, 149, 178), a * .48, .6);
                Stroke(dc, new[] { polygon[0], p, polygon[2] }, Colors.White, a * .78, .7);
                dc.DrawLine(new Pen(Brush(Colors.White, a * .82), .55), polygon[0], polygon[1]);
                if (i % 4 == 0) dc.DrawEllipse(Brush(Colors.White, a * .38), null, p + cross * r * 2.2, .8, .8);
            }
        }

        private static void RenderMetal(DrawingContext dc, Flight f, double from, double to, double age, double fade)
        {
            // Two fine, smoothly narrowing mercury ribbons. The alternating
            // bright and deep reflection bands suggest a liquid chrome surface,
            // without the large detached droplet that obscured the word.
            for (int k = 0; k < 2; k++)
            {
                var left = new List<Point>(25); var right = new List<Point>(25);
                for (int j = 0; j <= 24; j++)
                {
                    double u = j / 24d; var (p, n, _) = Frame(f, from + (to - from) * u);
                    double profile = Math.Pow(Math.Sin(Math.PI * u), .65);
                    p += n * (k == 0 ? -2.7 : 3.2) * f.Size * profile;
                    double width = (k == 0 ? 2.8 : 1.55) * f.Size * profile * (.72 + .28 * Math.Sin(u * 10 + age * 15 + k));
                    left.Add(p + n * width); right.Add(p - n * width);
                }
                var (mid, normal, _) = Frame(f, (from + to) * .5);
                var gradient = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = mid - normal * 8 * f.Size,
                    EndPoint = mid + normal * 8 * f.Size,
                    SpreadMethod = GradientSpreadMethod.Reflect,
                    Opacity = fade * .92,
                    GradientStops = new GradientStopCollection {
                        new(Color.FromRgb(31,41,52),0),new(f.Tint,.19),new(Colors.White,.32),
                        new(Color.FromRgb(105,116,128),.49),new(Color.FromRgb(34,43,50),.60),
                        new(Color.FromRgb(219,232,241),.83),new(Colors.White,.90),new(Color.FromRgb(108,121,139),1)
                    }
                };
                var polygon = left.Concat(right.AsEnumerable().Reverse()).ToArray();
                dc.DrawGeometry(gradient, new Pen(Brush(Color.FromRgb(70, 85, 97), fade * .30), .55), Polygon(polygon));
                Stroke(dc, left, Colors.White, fade * .62, .62);
            }
            for (int i = 0; i < 10; i++)
            {
                double u = (i + 1) / 11d; var (p, n, tangent) = Frame(f, from + (to - from) * u);
                p += n * (Noise(f.Seed, i + 77) - .5) * 14 * f.Size;
                if (i % 3 == 0)
                {
                    double r = (.65 + .75 * Noise(f.Seed, i + 55)) * f.Size;
                    dc.DrawEllipse(Brush(f.Tint, fade * .7), new Pen(Brush(Colors.DarkSlateGray, fade * .48), .5), p, r * 1.35, r);
                    dc.DrawEllipse(Brush(Colors.White, fade * .86), null, p - new Vector(r * .32, r * .32), r * .34, r * .34);
                }
                else Stroke(dc, new[] { p - tangent * 3.4, p + tangent * 1.5 }, Colors.White, fade * (.3 + .4 * u), .75);
            }
        }

        private static void RenderDust(DrawingContext dc, Flight f, double from, double to, double age, double fade)
        {
            for (int i = 0; i < 40; i++)
            {
                double u = Noise(f.Seed, i + 17);
                var (p, n, tangent) = Frame(f, from + (to - from) * u);
                double spread = 7 + (1 - u) * 18;
                p += n * (Noise(f.Seed, i + 72) - .5) * spread * f.Size;
                p -= tangent * (Noise(f.Seed, i + 2) * 4);
                double twinkle = 0.62 + 0.38 * Math.Sin(age * 19 + i * 2.5);
                double r = (0.65 + Noise(f.Seed, i + 823) * 1.8) * f.Size;
                var c = Blend(Color.FromRgb(228, 145, 24), f.Tint, .45 + .55 * Noise(f.Seed, i + 455));
                var alpha = fade * twinkle * (.48 + .52 * u);
                dc.DrawEllipse(Brush(Color.FromRgb(255, 198, 54), alpha * .13), null, p, r * 3.8, r * 3.8);
                dc.DrawEllipse(Brush(c, alpha), new Pen(Brush(Color.FromRgb(158, 105, 24), alpha * .36), .4), p, r, r);
                dc.DrawEllipse(Brush(Color.FromRgb(255, 244, 180), alpha * .67), null, p, r * .42, r * .42);
                if (i % 5 == 0)
                {
                    var pen = new Pen(Brush(Color.FromRgb(255, 218, 92), alpha * .93), .75);
                    dc.DrawLine(pen, p + new Vector(-r * 2.5, 0), p + new Vector(r * 2.5, 0));
                    dc.DrawLine(pen, p + new Vector(0, -r * 2.5), p + new Vector(0, r * 2.5));
                }
            }
        }

        private static void RenderImpact(DrawingContext dc, Flight f, double fraction)
        {
            double u = Math.Clamp(fraction, 0, 1);
            double fade = f.Opacity * Math.Pow(1 - u, 2);
            if (fade < .005) return;
            if (f.Kind is EffectKind.Lightning or EffectKind.Fire)
            {
                double w = Math.Clamp(f.Text.Length * 6, 16, 55) * f.Size * (.4 + u);
                var center = f.B;
                dc.DrawEllipse(null, new Pen(Brush(f.Tint, fade * .22), 3), center, w / 2, 5 * f.Size * (.4 + u));
                dc.DrawEllipse(null, new Pen(Brush(f.Tint, fade * .78), .85), center, w / 2, 5 * f.Size * (.4 + u));
            }
            int count = f.Kind == EffectKind.Lightning ? 5 + (int)(f.Seed % 5) : f.Kind == EffectKind.Stardust ? 24 : 11;
            for (int i = 0; i < count; i++)
            {
                double angle = (i + Noise(f.Seed, i + 900)) * 2 * Math.PI / count;
                double length = (8 + 17 * Noise(f.Seed, i + 81)) * f.Size * (.35 + u);
                var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
                var n = new Vector(-direction.Y, direction.X);
                var a = f.B + direction * (length * .22);
                var b = f.B + direction * length;
                if (f.Kind == EffectKind.Lightning)
                {
                    var points = new[] { f.B, a, a + direction * length * .26 + n * 2, a + direction * length * .50 - n * 2, b };
                    Stroke(dc, points, f.Tint, fade * .25, 3.6);
                    Stroke(dc, points, Colors.White, fade * .8, .65);
                }
                else if (f.Kind == EffectKind.Fire || f.Kind == EffectKind.Stardust)
                {
                    dc.DrawEllipse(Brush(f.Tint, fade), null, b, 1.6 * f.Size, 1.6 * f.Size);
                    dc.DrawEllipse(Brush(f.Tint, fade * .15), null, b, 3.6 * f.Size, 3.6 * f.Size);
                }
                else if (f.Kind == EffectKind.Ice)
                {
                    FillPolygon(dc, new[] { b + direction * 3, b + n, b - direction * 2, b - n }, f.Tint, fade);
                }
                else
                {
                    Stroke(dc, new[] { a, b }, Colors.Gainsboro, fade * .62, .9);
                }
            }
        }

        private static List<Point> Path(Flight f, double from, double to, int count, double offset)
        {
            var result = new List<Point>(count);
            for (var i = 0; i < count; i++)
            {
                double u = i / (count - 1d);
                var (p, n, _) = Frame(f, from + (to - from) * u);
                result.Add(p + n * offset * Math.Sin(u * Math.PI));
            }
            return result;
        }

        private static (Point p, Vector normal, Vector tangent) Frame(Flight f, double t)
        {
            Point p = f.Position(t);
            double u = 1 - t;
            Vector v = 3 * u * u * (f.C1 - f.A) + 6 * u * t * (f.C2 - f.C1) + 3 * t * t * (f.B - f.C2);
            if (v.LengthSquared < 0.00001) v = new Vector(1, 0);
            v.Normalize();
            return (p, new Vector(-v.Y, v.X), v);
        }

        private static void Stroke(DrawingContext dc, IReadOnlyList<Point> pts, Color c, double alpha, double weight)
        {
            if (pts.Count < 2 || alpha <= 0 || weight <= 0) return;
            Stroke(dc, StrokePath(pts), c, alpha, weight);
        }

        private static StreamGeometry StrokePath(IReadOnlyList<Point> pts)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(pts[0], false, false);
                for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], true, false);
            }
            g.Freeze(); return g;
        }

        private static void Stroke(DrawingContext dc, Geometry g, Color c, double alpha, double weight)
        {
            if (alpha <= 0 || weight <= 0) return;
            var pen = new Pen(Brush(c, alpha), weight)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze(); dc.DrawGeometry(null, pen, g);
        }

        private static StreamGeometry Polygon(IReadOnlyList<Point> pts)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(pts[0], true, true);
                ctx.PolyLineTo(pts.Skip(1).ToArray(), true, false);
            }
            return g;
        }

        private static void FillPolygon(DrawingContext dc, IReadOnlyList<Point> pts, Color c, double alpha)
        {
            if (pts.Count < 3 || alpha <= 0) return;
            dc.DrawGeometry(Brush(c, alpha), null, Polygon(pts));
        }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);
    private static int Reflected(int seed, int count, int step)
    {
        int period = 2 * (count - 1), raw = seed * step % period;
        return raw < count ? raw : period - raw;
    }

    // 16 turbulent texture phases in 20 gradual warm shades. Cached locally,
    // generated from mathematical noise (no remote or copyrighted sprite asset).
    private static class FlameTexture
    {
        private const int W = 96, H = 48;
        private static readonly BitmapSource?[,] Cache = new BitmapSource[20, 16];

        internal static BitmapSource Frame(int shade, int frame)
        {
            shade = Math.Clamp(shade, 0, 19); frame = Math.Clamp(frame, 0, 15);
            var result = Cache[shade, frame];
            if (result != null) return result;
            var data = new byte[W * H * 4];
            double phase = frame / 16d;
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
                {
                    double u = x / (W - 1d), v = 2 * y / (H - 1d) - 1;
                    double lead = Math.Sin(Math.PI * Math.Pow(u, .66));
                    double center = Math.Sin(u * 10 + phase * Math.PI * 2) * .11 * (1 - u);
                    double envelope = .14 + .58 * Math.Pow(Math.Max(0, lead), .65);
                    double n = ValueNoise(u * 7 - phase * 3, v * 3 + Math.Sin(phase * 6.28), 35) * .6
                        + ValueNoise(u * 17 - phase * 5, v * 7, 93) * .28
                        + ValueNoise(u * 33 - phase * 8, v * 15, 181) * .12;
                    double distance = Math.Abs(v - center) / (envelope + .001);
                    double edge = 1 - distance + (n - .48) * .92;
                    double alpha = Smooth(.03, .54, edge) * Smooth(0, .27, u) * Smooth(1, .82, u);
                    alpha *= Math.Clamp(.38 + .97 * n, 0, 1);
                    if (alpha < .008) continue;
                    double heat = Smooth(.2, .85, edge) * (.38 + .62 * Smooth(.04, .84, u)) * (.70 + .36 * n);
                    var cold = Blend(Color.FromRgb(170, 22, 3), Color.FromRgb(210, 43, 7), shade / 19d);
                    var rim = Blend(Color.FromRgb(255, 63, 8), Color.FromRgb(255, 148, 20), shade / 19d);
                    var hot = Color.FromRgb(255, 233, 143);
                    Color c = heat < .46 ? Blend(cold, rim, heat / .46) : Blend(rim, hot, (heat - .46) / .54);
                    int i = (y * W + x) * 4; byte a = (byte)Math.Round(255 * alpha);
                    data[i] = (byte)(c.B * a / 255); data[i + 1] = (byte)(c.G * a / 255); data[i + 2] = (byte)(c.R * a / 255); data[i + 3] = a;
                }
            result = BitmapSource.Create(W, H, 96, 96, PixelFormats.Pbgra32, null, data, W * 4);
            result.Freeze(); Cache[shade, frame] = result; return result;
        }

        private static double Smooth(double low, double high, double x)
        {
            double t = Math.Clamp((x - low) / (high - low), 0, 1); return t * t * (3 - 2 * t);
        }

        private static double ValueNoise(double x, double y, uint seed)
        {
            int i = (int)Math.Floor(x), j = (int)Math.Floor(y);
            double u = Smooth(0, 1, x - i), v = Smooth(0, 1, y - j);
            double a = Noise(seed, unchecked(i * 73856093 ^ j * 19349663));
            double b = Noise(seed, unchecked((i + 1) * 73856093 ^ j * 19349663));
            double c = Noise(seed, unchecked(i * 73856093 ^ (j + 1) * 19349663));
            double d = Noise(seed, unchecked((i + 1) * 73856093 ^ (j + 1) * 19349663));
            return Lerp(Lerp(a, b, u), Lerp(c, d, u), v);
        }
    }

    private static SolidColorBrush Brush(Color c, double opacity) =>
        new(Color.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * c.A), c.R, c.G, c.B));

    private static Color Blend(Color a, Color b, double p)
    {
        p = Math.Clamp(p, 0, 1);
        return Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * p),
            (byte)Math.Round(a.G + (b.G - a.G) * p), (byte)Math.Round(a.B + (b.B - a.B) * p));
    }

    private static double Noise(uint seed, int index)
    {
        uint v = unchecked(seed + (uint)index * 0x9e3779b9u);
        v ^= v >> 16; v = unchecked(v * 0x7feb352du); v ^= v >> 15;
        v = unchecked(v * 0x846ca68bu); v ^= v >> 16;
        return (v & 0xffffff) / 16777215d;
    }

    private static double SmoothNoise(uint seed, int index, double phase)
    {
        int frame = (int)Math.Floor(phase);
        double u = phase - frame;
        u = u * u * (3 - 2 * u);
        double a = Noise(seed, index * 1009 + frame);
        double b = Noise(seed, index * 1009 + frame + 1);
        return 2 * (a + (b - a) * u) - 1;
    }
}
