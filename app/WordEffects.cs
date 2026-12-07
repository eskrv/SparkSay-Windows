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
///
/// Every effect is a pure function of the flight (its seed, path and palette)
/// and of the time since it started. Nothing is simulated from frame to frame,
/// so the same numbers give the same picture on any platform.
/// </summary>
internal sealed class WordEffects : IDisposable
{
    // How long an effect settles after its word has arrived.
    private const double ImpactTime = 0.25;
    private readonly OverlayWindow window = new();
    private readonly FlightVisual visual = new();
    private bool rendering;
    private TimeSpan lastRenderTime = TimeSpan.MinValue;
    private readonly Stopwatch clock = new();
    private ScreenRect workArea;
    private ScreenRect stage;
    private int serial;
    private bool disposed, warmed;
    private readonly List<Flight> flights = new(8);
    // The stage stays up between words: showing or resizing a transparent
    // window costs several frames, which reads as a stutter in live dictation.
    private readonly DispatcherTimer restTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    internal WordEffects()
    {
        window.Content = visual;
        restTimer.Tick += (_, _) =>
        {
            restTimer.Stop();
            if (flights.Count == 0)
                Clear();
        };
    }

    /// <summary>
    /// Runs every effect once into an unseen layer, so that compilation and
    /// font loading do not delay the first word of the first dictation.
    /// </summary>
    internal void Warm()
    {
        if (disposed || warmed)
            return;
        warmed = true;
        try
        {
            new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            var layer = new DrawingVisual();
            foreach (var kind in Enum.GetValues<EffectKind>())
            {
                var flight = new Flight(kind, new Point(40, 220), new Point(380, 40), "слово", 0, .4, .8, 1, 7 + (int)kind);
                foreach (double age in new[] { .1, .3, .5 })
                {
                    using var dc = layer.RenderOpen();
                    visual.Paint(dc, flight, age);
                }
            }
            // Creating the stage's surface is the other one-time cost. Show it once,
            // empty and one pixel large, so the first word finds it ready.
            if (!window.IsVisible)
            {
                var area = OverlayWindow.ForegroundWorkArea();
                window.Cover(new ScreenRect(area.Left, area.Top, area.Left + 1, area.Top + 1));
                window.UpdateLayout();
                window.Hide();
            }
        }
        catch (InvalidOperationException) { /* only a missed optimization */ }
    }

    internal void Fly(ScreenRect work, Point originPixels, Point destinationPixels, string word, string effect,
        double opacity, double size, double dpi = 1)
    {
        if (disposed || !TryEffect(effect, out var kind) || !double.IsFinite(opacity)
            || opacity <= 0 || !work.Contains(destinationPixels) || !SystemParameters.ClientAreaAnimation)
            return;
        if (word.Length > 48)
            word = word[..48] + "…";
        if (!double.IsFinite(size))
            size = 1;
        if (!double.IsFinite(dpi) || dpi <= 0)
            return;

        // Keep positions in the monitor's DIP coordinate space, independent of
        // the cropped transparent surface. No full-monitor bitmap per frame.
        Point a = new((originPixels.X - work.Left) / dpi, (originPixels.Y - work.Top) / dpi);
        Point b = new((destinationPixels.X - work.Left) / dpi, (destinationPixels.Y - work.Top) / dpi);
        if (!double.IsFinite(a.X + a.Y + b.X + b.Y) || (b - a).Length < 3)
            return;
        restTimer.Stop();
        if (!window.IsVisible || work != workArea)
        {
            Clear();
            workArea = work;
            clock.Restart();
        }
        if (flights.Count >= 48)
            flights.RemoveAt(0);
        serial = (serial + 1) % 1000000;
        var seed = serial;
        a += new Vector((Noise((uint)seed, 6) - .5) * 24, (Noise((uint)seed, 10) - .5) * 10);
        var flight = new Flight(kind, a, b, word, clock.Elapsed.TotalSeconds,
            0.37 + 0.13 * Noise((uint)seed, 1),
            Math.Clamp(opacity, 0.05, 1), Math.Clamp(size, 0.35, 1.7), seed);
        flights.Add(flight);
        var bounds = flight.Bounds;
        // Room to spare: the next words land a little further along the line or on
        // the next one, and should not force the stage to be resized mid-flight.
        bounds.Inflate(160, 120);
        // Retain an existing stage while active flights fit. Expand at most
        // when required; clipping outside the monitor is intentional.
        var next = new ScreenRect(
            Math.Max(work.Left, work.Left + (int)Math.Floor(bounds.Left * dpi)),
            Math.Max(work.Top, work.Top + (int)Math.Floor(bounds.Top * dpi)),
            Math.Min(work.Right, work.Left + (int)Math.Ceiling(bounds.Right * dpi)),
            Math.Min(work.Bottom, work.Top + (int)Math.Ceiling(bounds.Bottom * dpi)));
        if (stage.Width > 0)
            next = new ScreenRect(Math.Min(stage.Left, next.Left),
                Math.Min(stage.Top, next.Top),
                Math.Max(stage.Right, next.Right),
                Math.Max(stage.Bottom, next.Bottom));
        if (next.Width <= 0 || next.Height <= 0)
        {
            flights.Remove(flight);
            return;
        }
        if (!window.IsVisible || next != stage)
        {
            stage = next;
            visual.Origin = new Point((stage.Left - work.Left) / dpi, (stage.Top - work.Top) / dpi);
            window.Cover(stage);
        }
        flight.Start = clock.Elapsed.TotalSeconds + Math.Min(0.60, flights.Count * 0.025);
        visual.Flights = flights;
        visual.Time = clock.Elapsed.TotalSeconds;
        visual.Refresh();
        StartRendering();
    }

    internal void Clear()
    {
        restTimer.Stop();
        StopRendering();
        clock.Stop();
        flights.Clear();
        stage = default;
        window.Hide();
        visual.Refresh();
    }

    /// <summary>
    /// One word's flight drawn into another picture, such as the settings' miniature
    /// of a dictation. The drawing is the same as on screen; the caller keeps the clock.
    /// </summary>
    internal sealed class Sample
    {
        private static readonly FlightVisual Painter = new();
        private readonly Flight flight;
        private Sample(Flight flight) => this.flight = flight;
        internal double Duration => flight.Duration;
        internal static Sample? Create(string? effect, Point from, Point to, string word, double duration, double opacity, double size, int seed) =>
            TryEffect(effect, out var kind)
                ? new Sample(new Flight(kind, from, to, word, 0, duration, Math.Clamp(opacity, .05, 1), size, seed))
                : null;
        internal void Paint(DrawingContext dc, double age) => Painter.Paint(dc, flight, age);
    }

    private static bool TryEffect(string? name, out EffectKind kind)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "lightning":
            case "молния":
            case "молнии":
                kind = EffectKind.Lightning;
                return true;
            case "fire":
            case "огонь":
                kind = EffectKind.Fire;
                return true;
            case "ice":
            case "лёд":
            case "лед":
                kind = EffectKind.Ice;
                return true;
            case "metal":
            case "liquidmetal":
            case "liquid metal":
            case "жидкий металл":
                kind = EffectKind.Metal;
                return true;
            case "stardust":
            case "star dust":
            case "звёздная пыль":
            case "звездная пыль":
                kind = EffectKind.Stardust;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private void StartRendering()
    {
        if (rendering)
            return;
        rendering = true;
        lastRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
    }
    private void StopRendering()
    {
        if (!rendering)
            return;
        CompositionTarget.Rendering -= OnRendering;
        rendering = false;
    }
    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs frame)
        {
            if (frame.RenderingTime == lastRenderTime)
                return;
            lastRenderTime = frame.RenderingTime;
        }
        Tick();
    }

    private void Tick()
    {
        var now = clock.Elapsed.TotalSeconds;
        flights.RemoveAll(f => now >= f.Start + f.Duration + ImpactTime);
        visual.Time = now;
        visual.Refresh();
        if (flights.Count == 0)
        {
            // Nothing left to draw: stop the per-frame work, but keep the empty
            // stage in place for the next word. It is hidden after a short rest.
            StopRendering();
            restTimer.Start();
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        restTimer.Stop();
        StopRendering();
        flights.Clear();
        window.Close();
    }

    private enum EffectKind
    {
        Lightning, Fire, Ice, Metal, Stardust
    }

    /// <summary>One word on its way: where it goes, how it looks, and nothing that changes over time.</summary>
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
        // The effect's main colour, a darker companion and a near-white one.
        internal readonly Color Tint, Deep, Pale;
        internal readonly double Variation;
        internal readonly double Shade;
        // Straight-line distance, the trail's share of the path, and how sharply the word slows down.
        internal readonly double Span, Tail, Ease;
        // Two independent choices of shape, 0..3 and 0..4.
        internal readonly int Variant, Style;
        private readonly RadialGradientBrush?[] beadBrushes = new RadialGradientBrush?[9];
        internal Rect Bounds
        {
            get
            {
                var r = new Rect(A, B);
                r.Union(C1);
                r.Union(C2);
                r.Inflate(Math.Max(90, Text.Length * 7 * Math.Sqrt(Size)) + 35 * Size, 55 * Math.Max(1, Size));
                return r;
            }
        }
        internal Flight(EffectKind kind, Point a, Point b, string text, double start, double duration,
            double opacity, double size, int seed)
        {
            Kind = kind;
            A = a;
            B = b;
            Text = text;
            Start = start;
            Duration = duration;
            Opacity = opacity;
            Size = size;
            Seed = (uint)seed;
            Variation = Noise(Seed, 5);
            Variant = (seed * 3 + seed / 4) % 4;
            Style = Math.Min(4, (int)(Noise(Seed, 31) * 5));
            Ease = seed % 5 == 4 ? 3.15 : 1.35 + Noise(Seed, 4) * 1.15;
            var delta = b - a;
            double distance = Math.Max(1, delta.Length);
            Span = distance;
            // The trail has a length in pixels, whatever the distance travelled.
            double reach = (kind == EffectKind.Lightning ? 56 + 44 * Variation : 105 + 65 * Variation) * Math.Sqrt(size);
            Tail = Math.Clamp(reach / distance, .10, .42);
            Vector tangent = delta;
            tangent.Normalize();
            Vector n = new(-tangent.Y, tangent.X);
            double side = seed / 5 % 2 == 0 ? 1 : -1;
            double extent = Math.Min(116, distance * .28) * (.66 + Noise(Seed, 2) * .34);
            // Eight ways to get there: arcs to either side, S-curves, a late swoop,
            // a high lob and an almost straight dart.
            int trajectory = seed % 8;
            var (first, second) = trajectory switch
            {
                0 => (side * extent, side * extent * .65),
                1 => (-side * extent, -side * extent * .37),
                2 => (side * extent * 1.18, -side * extent * .8),
                3 => (side * extent * .12, -side * extent * 1.15),
                4 => (-side * extent * .48, side * extent * .14),
                5 => (side * extent * 1.42, side * extent * 1.22),
                6 => (side * extent * .07, side * extent * .05),
                _ => (-side * extent * 1.28, side * extent * .92)
            };
            C1 = a + delta * (trajectory == 3 ? .45 : trajectory == 5 ? .34 : .27) + n * first;
            bool vertical = Math.Abs(delta.Y) > Math.Abs(delta.X) * .92;
            double arrivalSide = seed % 2 == 0 ? 1 : -1;
            C2 = vertical
                ? new Point(b.X - arrivalSide * Math.Min(76, Math.Max(22, distance * .18)), b.Y - delta.Y * .035)
                : a + delta * .78 + n * second;

            // Colours drift slowly from word to word: neighbours stay close,
            // a whole sentence wanders through the effect's family of hues.
            Shade = kind switch
            {
                EffectKind.Lightning => Reflected(seed, 50, 3) / 49d,
                EffectKind.Fire => Reflected(seed, 20, 3) / 19d,
                _ => Reflected(seed, 64, 3) / 63d
            };
            double slow = .5 - .5 * Math.Cos(seed * 2 * Math.PI / 37), slower = .5 - .5 * Math.Cos((seed + 9) * 2 * Math.PI / 23);
            switch (kind)
            {
                case EffectKind.Lightning:
                    // Electric blue to pale blue, wandering toward violet and toward aqua.
                    Tint = Blend(Blend(Blend(Color.FromRgb(59, 176, 255), Color.FromRgb(214, 242, 255), Shade),
                        Color.FromRgb(166, 138, 255),
                        .45 * slow),
                        Color.FromRgb(96, 236, 226),
                        .32 * slower * (1 - slow));
                    Deep = Blend(Tint, Color.FromRgb(40, 70, 200), .5);
                    Pale = Blend(Tint, Colors.White, .7);
                    break;
                case EffectKind.Fire:
                    // Red-orange to amber; the core runs from straw to almost white.
                    Tint = Blend(Color.FromRgb(255, 92, 22), Color.FromRgb(255, 170, 44), Shade);
                    Deep = Blend(Color.FromRgb(196, 30, 8), Color.FromRgb(232, 78, 12), Shade);
                    Pale = Blend(Color.FromRgb(255, 222, 120), Color.FromRgb(255, 246, 200), slower);
                    break;
                case EffectKind.Ice:
                    // Glacier blue, wandering toward mint and toward a lavender white.
                    Tint = Blend(Blend(Blend(Color.FromRgb(97, 201, 255), Color.FromRgb(148, 222, 255), Shade),
                        Color.FromRgb(150, 240, 228),
                        .34 * slow),
                        Color.FromRgb(196, 206, 255),
                        .28 * slower * (1 - slow));
                    Deep = Blend(Color.FromRgb(32, 104, 168), Color.FromRgb(44, 136, 168), slow);
                    Pale = Color.FromRgb(240, 252, 255);
                    break;
                case EffectKind.Metal:
                    // Silver, wandering toward steel blue and toward champagne.
                    Tint = Blend(Blend(Blend(Color.FromRgb(182, 192, 204), Color.FromRgb(206, 198, 196), Shade),
                        Color.FromRgb(150, 186, 214),
                        .5 * slow),
                        Color.FromRgb(226, 206, 172),
                        .42 * slower * (1 - slow));
                    Deep = Blend(Tint, Color.FromRgb(24, 32, 44), .74);
                    Pale = Blend(Tint, Colors.White, .8);
                    break;
                default:
                    // Gold, wandering toward rose gold and toward moonlight.
                    Tint = Blend(Blend(Blend(Color.FromRgb(246, 176, 52), Color.FromRgb(255, 226, 142), Shade),
                        Color.FromRgb(255, 160, 150),
                        .42 * slow),
                        Color.FromRgb(170, 205, 255),
                        .4 * slower * (1 - slow));
                    Deep = Blend(Tint, Color.FromRgb(132, 84, 20), .55);
                    Pale = Blend(Tint, Colors.White, .78);
                    break;
            }
        }

        internal Point Position(double t)
        {
            t = Math.Clamp(t, 0, 1);
            double u = 1 - t;
            return new Point(
                u * u * u * A.X + 3 * u * u * t * C1.X + 3 * u * t * t * C2.X + t * t * t * B.X,
                u * u * u * A.Y + 3 * u * u * t * C1.Y + 3 * u * t * t * C2.Y + t * t * t * B.Y);
        }

        // Where the word is along its path once `raw` (0..1) of its time has passed:
        // a quick start that settles smoothly into the caret.
        internal double Progress(double raw)
        {
            raw = Math.Clamp(raw, 0, 1);
            double ramp = raw * raw * (3 - 2 * raw);
            return .44 * (1 - Math.Pow(1 - raw, Ease)) + .56 * ramp;
        }

        // A drop of liquid metal: highlight toward the upper left, dark rim, a little rim light.
        internal Brush BeadBrush(double alpha)
        {
            int level = (int)Math.Round(Math.Clamp(alpha, 0, 1) * 8);
            return beadBrushes[level] ??= Frozen(new RadialGradientBrush
            {
                GradientOrigin = new Point(.36, .30),
                Center = new Point(.5, .5),
                RadiusX = .62,
                RadiusY = .62,
                Opacity = level / 8d,
                GradientStops = new GradientStopCollection { new(Pale, 0), new(Tint, .42), new(Deep, .82), new(Tint, 1) }
            });
        }
    }

    private sealed class FlightVisual : FrameworkElement
    {
        internal IReadOnlyList<Flight> Flights = Array.Empty<Flight>();
        internal double Time;
        internal Point Origin;
        private static readonly Typeface WordTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal,
            FontWeights.SemiBold, FontStretches.Normal);
        private static readonly TranslateTransform ShadowShift = Frozen(new TranslateTransform(.75, 1));
        private static readonly Vector Up = new(0, -1);
        private static readonly StreamGeometry Star = FourPointStar();
        // One layer per flight. A frame then repaints only what each moving word
        // covers; a single shared layer made the box around all of them dirty.
        private readonly VisualCollection layers;
        private readonly Dictionary<Flight, DrawingVisual> layerOf = new();

        public FlightVisual() => layers = new VisualCollection(this);
        protected override int VisualChildrenCount => layers.Count;
        protected override Visual GetVisualChild(int index) => layers[index];

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            Refresh();
        }

        internal void Refresh()
        {
            var shift = Frozen(new TranslateTransform(-Origin.X, -Origin.Y));
            foreach (var flight in Flights)
            {
                if (!layerOf.TryGetValue(flight, out var layer))
                {
                    layer = new DrawingVisual();
                    layerOf[flight] = layer;
                    layers.Add(layer);
                }
                using var dc = layer.RenderOpen();
                dc.PushTransform(shift);
                Paint(dc, flight, Time - flight.Start);
                dc.Pop();
            }
            if (layerOf.Count == Flights.Count)
                return;
            foreach (var finished in layerOf.Keys.Where(f => !Flights.Contains(f)).ToArray())
            {
                layers.Remove(layerOf[finished]);
                layerOf.Remove(finished);
            }
        }

        internal void Paint(DrawingContext dc, Flight f, double age)
        {
            if (age < 0 || age >= f.Duration + ImpactTime)
                return;
            bool flying = age < f.Duration;
            double raw = Math.Clamp(age / f.Duration, 0, 1);
            double t = f.Progress(raw);
            // After the arrival the trail folds into the head while the effect settles.
            double post = flying ? 0 : Math.Clamp((age - f.Duration) / ImpactTime, 0, 1);
            double from = Math.Max(0, t - f.Tail * (1 - post));
            double appear = Math.Min(1, raw * 8 + .05);
            if (f.Kind == EffectKind.Lightning)
                RenderLightning(dc, f, from, t, age, f.Opacity * appear * Math.Min(1, (1 - raw) * 8 + .10), post);
            else
            {
                // Dim a little on approach, so the landing does not hide the text field.
                double fade = f.Opacity * appear * (.6 + .4 * Math.Min(1, (1 - raw) * 6)) * Math.Pow(1 - post, 1.3);
                switch (f.Kind)
                {
                    case EffectKind.Fire:
                        RenderFire(dc, f, from, t, age, fade, post);
                        break;
                    case EffectKind.Ice:
                        RenderIce(dc, f, from, t, age, fade, post);
                        break;
                    case EffectKind.Metal:
                        RenderMetal(dc, f, from, t, age, fade, post);
                        break;
                    default:
                        RenderDust(dc, f, from, t, age, fade, post);
                        break;
                }
            }
            if (!flying)
                return;
            // Animated perspective: words arrive settled at baseline rather
            // than a rigid flat stamp, especially on steep vertical flights.
            Point head = f.Position(t);
            bool special = f.Kind is EffectKind.Ice or EffectKind.Metal or EffectKind.Stardust;
            double zoom = raw < .2 ? Lerp(special ? .8 : .43, special ? 1.03 : 1.15, raw / .2)
                : Lerp(special ? 1.03 : 1.15, .86, (raw - .2) / .8);
            double bend = (Noise(f.Seed, 7) - .5) * (special ? 9 : 25) * (1 - raw);
            double pitch = (Math.Abs(f.B.Y - f.A.Y) > Math.Abs(f.B.X - f.A.X) * .92 ? .30 : .10) * (1 - raw);
            double wordAlpha = Math.Min(1, raw * 8 + .02) * Math.Min(1, (1 - raw) * 15);
            if (!special && raw > .08)
            {
                DrawWord(dc,
                    f,
                    f.Position(Math.Max(0, t - .035)),
                    zoom,
                    bend,
                    pitch,
                    f.Tint,
                    f.Opacity * .17 * Math.Min(1, (1 - raw) * 8 + .10),
                    false);
                DrawWord(dc,
                    f,
                    f.Position(Math.Max(0, t - .067)),
                    zoom,
                    bend,
                    pitch,
                    f.Tint,
                    f.Opacity * .08 * Math.Min(1, (1 - raw) * 8 + .10),
                    false);
            }
            DrawWord(dc, f, head, zoom, bend, pitch, Blend(Colors.White, f.Tint, special ? .05 : .1), wordAlpha, true);
        }

        private void DrawWord(DrawingContext dc, Flight f, Point head, double zoom, double bend, double pitch, Color color, double opacity, bool shadow)
        {
            if (opacity <= 0)
                return;
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (f.Glyph == null || f.GlyphDpi != dpi)
            {
                var word = new FormattedText(f.Text,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    WordTypeface,
                    17 * Math.Sqrt(f.Size),
                    Brushes.White,
                    dpi);
                f.GlyphSize = new System.Windows.Size(word.Width, word.Height);
                f.Glyph = word.BuildGeometry(new Point(0, 0));
                f.Glyph.Freeze();
                f.GlyphDpi = dpi;
            }
            var origin = new Point(head.X - f.GlyphSize.Width / 2, head.Y - f.GlyphSize.Height / 2);
            dc.PushTransform(Frozen(new ScaleTransform(zoom, zoom * (1 - pitch), head.X, head.Y)));
            dc.PushTransform(Frozen(new RotateTransform(bend, head.X, head.Y)));
            dc.PushTransform(Frozen(new TranslateTransform(origin.X, origin.Y)));
            if (shadow)
            {
                dc.PushTransform(ShadowShift);
                dc.DrawGeometry(Ink(Colors.Black, opacity * .68), null, f.Glyph);
                dc.Pop();
            }
            dc.DrawGeometry(Ink(color, opacity), null, f.Glyph);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }

        // ───────────────────────────── Lightning ─────────────────────────────
        // The bolt is rebuilt from nothing many times a second, the way real
        // lightning re-strikes: every strike is a new jagged line, brightest at
        // the instant it appears, with branches that leave it backwards. Style
        // picks its character: 0 thin and precise, 1 twin, 2 wild, 3 a ribbon of
        // close strands, 4 forked.
        private static void RenderLightning(DrawingContext dc, Flight f, double from, double to, double age, double fade, double post)
        {
            if (post > 0)
            {
                LightningStrike(dc, f, post);
                return;
            }
            double s = f.Size;
            // Which strike this is, and how far it has dimmed since its flash.
            double beat = age * (f.Style == 2 ? 15 : 19 + 5 * f.Variation) + Noise(f.Seed, 51);
            int strike = (int)Math.Floor(beat);
            fade *= 1 - .38 * (beat - strike);
            int salt = strike * 131;
            var (head, across, along) = Frame(f, to);
            double length = Math.Min((to - from) * f.Span, 130 * s);
            double reach = (f.Style == 0 ? .08 : f.Style == 2 ? .22 : .13) * length + 1.5 * s;
            var bolt = Jagged(f, from, to, f.Style == 2 ? 4 : 5, reach, salt + 7);
            // Plasma where the bolt meets the word.
            Glow(dc, f.Tint, fade * .46, head, 19 * s, 19 * s);
            Glow(dc, f.Pale, fade * .55, head, 7.5 * s, 7.5 * s);
            DrawBolt(dc, f, bolt, fade, 1);
            if (f.Style == 1)
                DrawBolt(dc, f, Jagged(f, from, to, 4, reach * 1.35, salt + 900), fade * .7, .66);
            if (f.Style == 3)
                for (int side = -1; side <= 1; side += 2)
                {
                    var strand = new Point[bolt.Length];
                    for (int i = 0; i < bolt.Length; i++)
                        strand[i] = bolt[i] + across * (side * 2.7 * s * Math.Sin(Math.PI * i / (bolt.Length - 1d)));
                    DrawBranch(dc, f, strand, fade * .6);
                }
            if (f.Style == 4)
            {
                // A second tine leaves the bolt halfway and trails wide of the tail.
                int at = bolt.Length / 2;
                var (tail, wide, _) = Frame(f, from);
                var tine = JaggedLine(bolt[at],
                    tail + wide * ((f.Variant % 2 == 0 ? 1 : -1) * (12 + 14 * f.Variation) * s),
                    3,
                    reach * .7,
                    f.Seed,
                    salt + 600);
                DrawBranch(dc, f, tine, fade * .85);
            }
            int forks = f.Style == 0 ? 2 : f.Style == 2 ? 5 : 3;
            for (int b = 0; b < forks; b++)
            {
                int pick = salt + 300 + b * 17;
                if (Noise(f.Seed, pick) < .2)
                    continue;
                int at = 2 + (int)(Noise(f.Seed, pick + 1) * (bolt.Length - 5));
                var back = bolt[at - 1] - bolt[at];
                if (back.LengthSquared < .01)
                    continue;
                back.Normalize();
                // A branch leaves backwards and outwards, at 20 to 55 degrees.
                double turn = (Noise(f.Seed, pick + 2) < .5 ? 1 : -1) * (.35 + .6 * Noise(f.Seed, pick + 3));
                var dir = Turn(back, turn);
                double span = (13 + 28 * Noise(f.Seed, pick + 4)) * s * (f.Style == 2 ? 1.25 : 1);
                var branch = JaggedLine(bolt[at], bolt[at] + dir * span, 3, span * .2, f.Seed, pick + 20);
                DrawBranch(dc, f, branch, fade * (.5 + .35 * Noise(f.Seed, pick + 5)));
                if (Noise(f.Seed, pick + 6) < .6)
                    continue;
                // Now and then a twig leaves the branch the other way.
                int joint = 3 + (int)(Noise(f.Seed, pick + 7) * 3);
                DrawBranch(dc,
                    f,
                    JaggedLine(branch[joint], branch[joint] + Turn(dir, -turn * .9) * (span * .45), 2, span * .08, f.Seed, pick + 40),
                    fade * .42);
            }
            // Leaders: short arcs that jump off the head and are gone by the next strike.
            for (int j = 0; j < (f.Style == 2 ? 3 : 2); j++)
            {
                int pick = salt + 500 + j * 13;
                if (Noise(f.Seed, pick) < .45)
                    continue;
                var dir = Turn(along, (Noise(f.Seed, pick + 1) - .5) * 4.4);
                double span = (7 + 9 * Noise(f.Seed, pick + 2)) * s;
                DrawBranch(dc, f, JaggedLine(head, head + dir * span, 2, span * .2, f.Seed, pick + 5), fade * .6);
            }
            // Sparks thrown off the kinks of the bolt.
            for (int i = 0; i < 4; i++)
            {
                var at = bolt[1 + (int)(Noise(f.Seed, salt + 700 + i) * (bolt.Length - 2))];
                at += new Vector((Noise(f.Seed, salt + 710 + i) - .5) * 14 * s, (Noise(f.Seed, salt + 720 + i) - .5) * 14 * s);
                Glow(dc, f.Pale, fade * .75, at, 2.3 * s, 2.3 * s);
            }
        }

        // The landing: a flash, a flat shock ring along the line of text, and short
        // bolts thrown outwards that re-strike while they last.
        private static void LightningStrike(DrawingContext dc, Flight f, double post)
        {
            double s = f.Size, fade = f.Opacity * Math.Pow(1 - post, 1.7);
            if (fade < .01)
                return;
            Glow(dc, f.Pale, f.Opacity * Math.Pow(1 - post, 4) * .9, f.B, (20 + 30 * post) * s, (14 + 18 * post) * s);
            Glow(dc, f.Tint, fade * .5, f.B, (26 + 26 * post) * s, (16 + 14 * post) * s);
            double w = Math.Clamp(f.Text.Length * 6, 16, 55) * s * (.4 + post);
            dc.DrawEllipse(null, InkPen(f.Tint, fade * .22, 3), f.B, w / 2, 5 * s * (.4 + post));
            dc.DrawEllipse(null, InkPen(f.Pale, fade * .8, .85), f.B, w / 2, 5 * s * (.4 + post));
            int strike = (int)(post * 3), rays = 5 + (int)(f.Seed % 4);
            double grown = 1 - Math.Pow(1 - post, 2.5);
            for (int i = 0; i < rays; i++)
            {
                double angle = (i + Noise(f.Seed, i + 900)) * 2 * Math.PI / rays;
                var dir = new Vector(Math.Cos(angle), Math.Sin(angle) * .75);
                double span = (10 + 20 * Noise(f.Seed, i + 81)) * s * (.35 + .65 * grown);
                DrawBranch(dc,
                    f,
                    JaggedLine(f.B + dir * (span * .15), f.B + dir * span, 3, span * .16, f.Seed, 2000 + strike * 37 + i * 11),
                    fade);
            }
        }

        // The main channel: a dark line so it reads on a white page, two widths
        // of glow, a pale body and a white core.
        private static void DrawBolt(DrawingContext dc, Flight f, IReadOnlyList<Point> points, double fade, double weight)
        {
            var line = StrokePath(points);
            double s = f.Size * weight;
            Stroke(dc, line, f.Deep, fade * .42, 3.8 * s);
            Stroke(dc, line, f.Tint, fade * .10, 12 * s);
            Stroke(dc, line, f.Tint, fade * .26, 5 * s);
            Stroke(dc, line, f.Pale, fade * .88, 2.1 * s);
            Stroke(dc, line, Colors.White, fade * .95, .9 * s);
        }

        private static void DrawBranch(DrawingContext dc, Flight f, IReadOnlyList<Point> points, double fade)
        {
            var line = StrokePath(points);
            Stroke(dc, line, f.Deep, fade * .30, 2.4 * f.Size);
            Stroke(dc, line, f.Tint, fade * .30, 3.4 * f.Size);
            Stroke(dc, line, f.Pale, fade * .80, 1.1 * f.Size);
            Stroke(dc, line, Colors.White, fade * .75, .45 * f.Size);
        }

        // Midpoint displacement: the middle of a span is pushed sideways, then the
        // middles of the halves by a little less, and so on. `offset` has 2^n + 1
        // entries; its two ends stay where they are.
        private static void Displace(double[] offset, double reach, uint seed, int salt)
        {
            int index = 0;
            for (int step = offset.Length - 1; step > 1; step /= 2, reach *= .58)
                for (int i = step / 2; i < offset.Length; i += step)
                    offset[i] = (offset[i - step / 2] + offset[i + step / 2]) / 2 + (Noise(seed, salt + index++) * 2 - 1) * reach;
        }

        // A jagged line that follows the flight path from `from` to `to`.
        private static Point[] Jagged(Flight f, double from, double to, int levels, double reach, int salt)
        {
            var offset = new double[(1 << levels) + 1];
            offset[0] = (Noise(f.Seed, salt + 90) - .5) * reach;
            Displace(offset, reach, f.Seed, salt);
            var points = new Point[offset.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var (p, normal, _) = Frame(f, from + (to - from) * (i / (points.Length - 1d)));
                points[i] = p + normal * offset[i];
            }
            return points;
        }

        // A jagged line between two points.
        private static Point[] JaggedLine(Point a, Point b, int levels, double reach, uint seed, int salt)
        {
            var offset = new double[(1 << levels) + 1];
            Displace(offset, reach, seed, salt);
            var along = b - a;
            var normal = new Vector(-along.Y, along.X);
            if (normal.LengthSquared > 1e-9)
                normal.Normalize();
            var points = new Point[offset.Length];
            for (int i = 0; i < points.Length; i++)
                points[i] = a + along * (i / (points.Length - 1d)) + normal * offset[i];
            return points;
        }

        private static Vector Turn(Vector v, double angle)
        {
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            return new Vector(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
        }

        // ─────────────────────────────── Fire ────────────────────────────────
        // A comet of flame: three nested tongues that sway on their own, wisps
        // that break away and rise, and embers carried up by the heat.
        private static void RenderFire(DrawingContext dc, Flight f, double from, double to, double age, double fade, double post)
        {
            double s = f.Size, clock = age * (10 + 5 * f.Variation);
            if (fade > .01 && to - from > .004)
            {
                var (head, _, _) = Frame(f, to);
                var tail = f.Position(from);
                Glow(dc, f.Tint, fade * .36, head, 38 * s, 30 * s);
                double girth = (9 + 4 * f.Variation) * s;
                dc.DrawGeometry(Along(tail, head, f.Deep, 0, f.Deep, fade * .80),
                    null,
                    Ribbon(f, from, to, 14, girth, 5 * s, .34, clock, 11));
                double heart = from + (to - from) * .24;
                dc.DrawGeometry(Along(f.Position(heart), head, f.Tint, 0, f.Tint, fade * .92),
                    null,
                    Ribbon(f, heart, to, 12, girth * .64, 3.4 * s, .28, clock * 1.3, 53));
                double core = from + (to - from) * .52;
                dc.DrawGeometry(Along(f.Position(core), head, f.Pale, 0, f.Pale, fade * .96),
                    null,
                    Ribbon(f, core, to, 9, girth * .32, 1.8 * s, .20, clock * 1.6, 97));
            }
            int wisps = 5 + f.Style;
            for (int i = 0; i < wisps; i++)
            {
                double life = .20 + .14 * Noise(f.Seed, i + 300);
                if (!Shed(f, i, age, life, out double k, out double born))
                    continue;
                var (p, n, tan) = Frame(f, f.Progress(born / f.Duration) - f.Tail * (.10 + .45 * Noise(f.Seed, i + 320)));
                double side = (i & 1) == 0 ? 1 : -1;
                p += n * (side * (3 + 9 * k) * s) - tan * (7 * k * s) + Up * ((9 + 15 * Noise(f.Seed, i + 330)) * k * s);
                double r = (5.6 - 3.4 * k) * s * (.7 + .6 * Noise(f.Seed, i + 340));
                double a = f.Opacity * Math.Min(1, k * 7) * Math.Pow(1 - k, 1.3) * .72;
                Glow(dc, Blend(f.Tint, f.Deep, k), a, p, r * 1.25, r * 1.9);
            }
            int embers = 9 + 2 * f.Style;
            for (int i = 0; i < embers; i++)
            {
                double life = .34 + .26 * Noise(f.Seed, i + 400);
                if (!Shed(f, i + 40, age, life, out double k, out double born))
                    continue;
                double tau = k * life;
                var (p, n, tan) = Frame(f, f.Progress(born / f.Duration) - f.Tail * .5 * Noise(f.Seed, i + 410));
                var velocity = -tan * (18 + 34 * Noise(f.Seed,
                    i + 420)) + n * ((Noise(f.Seed, i + 430) - .5) * 56) + Up * (30 + 46 * Noise(f.Seed, i + 440));
                p += velocity * (tau * s) + Up * (34 * tau * tau * s) + n * (Math.Sin(age * 9 + i) * 1.2 * s);
                double r = (.75 + .9 * Noise(f.Seed, i + 450)) * s * (1 - .35 * k);
                double a = f.Opacity * Math.Min(1, k * 8) * Math.Pow(1 - k, 1.1);
                Glow(dc, Blend(f.Pale, f.Tint, k), a, p, r * 2.6, r * 2.6);
                dc.DrawEllipse(Ink(f.Pale, a), null, p, r * .55, r * .55);
            }
            if (post <= 0)
                return;
            // The landing: a low flash and a spray of embers.
            double e = 1 - Math.Pow(1 - post, 2), settle = f.Opacity * Math.Pow(1 - post, 1.4);
            Glow(dc, f.Tint, f.Opacity * .55 * Math.Pow(1 - post, 2), f.B, (16 + 26 * e) * s, (8 + 9 * e) * s);
            for (int i = 0; i < 9; i++)
            {
                double angle = -Math.PI * (.12 + .76 * Noise(f.Seed, i + 600));
                var p = f.B + new Vector(Math.Cos(angle),
                    Math.Sin(angle)) * ((9 + 22 * Noise(f.Seed, i + 610)) * e * s) + Up * (10 * post * post * s);
                Glow(dc, f.Tint, settle * .8, p, 2.6 * s, 2.6 * s);
                dc.DrawEllipse(Ink(f.Pale, settle), null, p, .7 * s, .7 * s);
            }
        }

        // ──────────────────────────────── Ice ────────────────────────────────
        // A frozen path: a glassy band with a bright spine, frost needles that
        // grow out of it behind the word, snowflakes and diamond dust.
        private static void RenderIce(DrawingContext dc, Flight f, double from, double to, double age, double fade, double post)
        {
            double s = f.Size;
            if (fade > .01 && to - from > .004)
            {
                var (head, _, _) = Frame(f, to);
                var tail = f.Position(from);
                Glow(dc, f.Tint, fade * .22, f.Position(from + (to - from) * .62), 34 * s, 24 * s);
                // A darker rim keeps the band readable on a white page.
                var band = Ribbon(f, from, to, 14, (3.6 + 1.4 * f.Variation) * s, 0, 0, 0, 3);
                dc.DrawGeometry(Along(tail, head, f.Tint, 0, f.Tint, fade * .62), InkPen(f.Deep, fade * .4, .7), band);
                dc.DrawGeometry(null, InkPen(f.Pale, fade * .85, 1.15 * s, true), StrokePath(Path(f, from, to, 12, 0)));
                // Needles stay where they grew while the word moves on: they shoot out
                // behind the head and melt back toward the tail. All of them are one
                // figure, so a frame draws two strokes however many there are.
                var frost = new StreamGeometry();
                using (var ctx = frost.Open())
                {
                    double step = 15 * s / f.Span;
                    int first = (int)Math.Ceiling(from / step);
                    for (int i = first; i * step <= to && i < first + 16; i++)
                    {
                        double at = i * step;
                        double grown = Math.Clamp((to - at) / (f.Tail * .22), 0, 1), held = Math.Clamp((at - from) / (f.Tail * .30), 0, 1);
                        var (p, n, tan) = Frame(f, at);
                        var dir = n * (((i & 1) == 0 ? 1 : -1) * .80) - tan * .60;
                        AddNeedle(ctx, p, dir, (6 + 9 * Noise(f.Seed, i + 700)) * s * (1 - Math.Pow(1 - grown, 2)) * held);
                    }
                }
                frost.Freeze();
                dc.DrawGeometry(null, InkPen(f.Deep, fade * .5, 1.5, true), frost);
                dc.DrawGeometry(null, InkPen(f.Pale, fade * .95, .8, true), frost);
            }
            // Snowflakes swell as they leave the path and shrink away; one figure again.
            int flakes = 5 + f.Style / 2;
            var snow = new StreamGeometry();
            using (var ctx = snow.Open())
                for (int i = 0; i < flakes; i++)
                {
                    double life = .42 + .30 * Noise(f.Seed, i + 800);
                    if (!Shed(f, i + 80, age, life, out double k, out double born))
                        continue;
                    double tau = k * life;
                    var (p, n, tan) = Frame(f, f.Progress(born / f.Duration) - f.Tail * .35 * Noise(f.Seed, i + 810));
                    double side = (i & 1) == 0 ? 1 : -1;
                    p += n * (side * (5 + 16 * Noise(f.Seed, i + 820)) * (.3 + .7 * k) * s) - tan * (8 * k * s) + new Vector(0,
                        26 * tau * tau * s);
                    double presence = Math.Pow(Math.Sin(Math.PI * k), .6);
                    double r = (2.4 + 2.8 * Noise(f.Seed, i + 830)) * s * presence;
                    Glow(dc, f.Tint, f.Opacity * presence * .42, p, r * 1.8, r * 1.8);
                    AddFlake(ctx, p, r, age * (1.2 + Noise(f.Seed, i + 840)) * side + Noise(f.Seed, i + 850) * Math.PI);
                }
            snow.Freeze();
            dc.DrawGeometry(null, InkPen(f.Deep, f.Opacity * .45, 1.35, true), snow);
            dc.DrawGeometry(null, InkPen(f.Pale, f.Opacity * .95, .75, true), snow);
            for (int i = 0; i < 9; i++)
            {
                double life = .18 + .20 * Noise(f.Seed, i + 860);
                if (!Shed(f, i + 100, age, life, out double k, out double born))
                    continue;
                var (p, n, _) = Frame(f, f.Progress(born / f.Duration) - f.Tail * .8 * Noise(f.Seed, i + 870));
                p += n * ((Noise(f.Seed, i + 880) - .5) * 30 * s);
                double glint = Math.Sin(Math.PI * k), a = f.Opacity * glint;
                Glow(dc, f.Pale, a * .9, p, 2.6 * s * glint, 2.6 * s * glint);
                dc.DrawEllipse(Ink(Colors.White, a), null, p, .6 * s, .6 * s);
            }
            if (post <= 0)
                return;
            // The landing: a six-armed frost star and a few flakes that sink.
            double e = 1 - Math.Pow(1 - post, 3), settle = f.Opacity * Math.Pow(1 - post, 1.25);
            Glow(dc, f.Tint, settle * .40, f.B, (14 + 18 * e) * s, (10 + 10 * e) * s);
            double turn = Noise(f.Seed, 900) * Math.PI;
            var star = new StreamGeometry();
            using (var ctx = star.Open())
            {
                for (int k = 0; k < 6; k++)
                {
                    double angle = turn + k * Math.PI / 3;
                    AddNeedle(ctx,
                        f.B,
                        new Vector(Math.Cos(angle), Math.Sin(angle)),
                        (9 + 8 * f.Variation + 5 * Noise(f.Seed, k + 910)) * s * e);
                }
                for (int i = 0; i < 5; i++)
                {
                    double angle = 2 * Math.PI * Noise(f.Seed, i + 920);
                    var p = f.B + new Vector(Math.Cos(angle),
                        Math.Sin(angle)) * ((7 + 12 * Noise(f.Seed, i + 930)) * e * s) + new Vector(0, 20 * post * post * s);
                    AddFlake(ctx, p, (1.8 + 1.6 * Noise(f.Seed, i + 940)) * s, age * 2 + i);
                }
            }
            star.Freeze();
            dc.DrawGeometry(null, InkPen(f.Deep, settle * .5, 1.5, true), star);
            dc.DrawGeometry(null, InkPen(f.Pale, settle, .8, true), star);
        }

        // A frost needle with two pairs of barbs. Ice is always drawn twice, dark
        // then light, so that it shows on a dark and on a white background alike.
        private static void AddNeedle(StreamGeometryContext ctx, Point root, Vector dir, double length)
        {
            if (length < .8)
                return;
            var across = new Vector(-dir.Y, dir.X);
            ctx.BeginFigure(root, false, false);
            ctx.LineTo(root + dir * length, true, false);
            for (int pair = 0; pair < 2; pair++)
            {
                var joint = root + dir * (length * (pair == 0 ? .45 : .72));
                double barb = length * (pair == 0 ? .34 : .22);
                ctx.BeginFigure(joint + (dir * .62 + across * .78) * barb, false, false);
                ctx.LineTo(joint, true, false);
                ctx.LineTo(joint + (dir * .62 - across * .78) * barb, true, false);
            }
        }

        // A six-armed snowflake; the larger ones carry a pair of barbs on each arm.
        private static void AddFlake(StreamGeometryContext ctx, Point c, double r, double turn)
        {
            if (r < .6)
                return;
            for (int k = 0; k < 3; k++)
            {
                double angle = turn + k * Math.PI / 3;
                var d = new Vector(Math.Cos(angle), Math.Sin(angle));
                ctx.BeginFigure(c - d * r, false, false);
                ctx.LineTo(c + d * r, true, false);
                if (r <= 3.2)
                    continue;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    var away = d * sign;
                    var perp = new Vector(-away.Y, away.X);
                    var joint = c + away * (r * .58);
                    ctx.BeginFigure(joint + (away * .5 + perp * .6) * (r * .34), false, false);
                    ctx.LineTo(joint, true, false);
                    ctx.LineTo(joint + (away * .5 - perp * .6) * (r * .34), true, false);
                }
            }
        }

        // ─────────────────────────────── Metal ───────────────────────────────
        // A stream of mercury: a chrome band lit from across, a highlight along
        // it, and beads that pinch off the tail and follow.
        private static void RenderMetal(DrawingContext dc, Flight f, double from, double to, double age, double fade, double post)
        {
            double s = f.Size, girth = (3.6 + 1.8 * f.Variation) * s;
            if (fade > .01 && to - from > .004)
            {
                var (mid, across, _) = Frame(f, from + (to - from) * .7);
                // Dark rim, bright band, dark belly, rim light: the look of polished metal.
                var chrome = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = mid - across * girth,
                    EndPoint = mid + across * girth,
                    Opacity = fade,
                    GradientStops = new GradientStopCollection { new(f.Deep, 0),
                        new(f.Pale, .20),
                        new(Colors.White, .32),
                        new(f.Tint, .50),
                        new(f.Deep, .72),
                        new(f.Tint, .88),
                        new(f.Pale, 1) }
                };
                chrome.Freeze();
                dc.DrawGeometry(chrome, InkPen(f.Deep, fade * .55, .6), Ribbon(f, from, to, 16, girth, 1.6 * s, .10, age * 8, 5));
                double a0 = from + (to - from) * .30, a1 = from + (to - from) * .93;
                dc.DrawGeometry(null, InkPen(Colors.White, fade * .85, .85 * s, true), StrokePath(Beside(f, a0, a1, 9, -girth * .36)));
            }
            int beads = 5 + f.Style / 2;
            for (int k = 0; k < beads; k++)
            {
                double at = from - (9 + 8.5 * k + 5 * Noise(f.Seed, k + 1000)) * s / f.Span;
                if (at <= 0)
                    continue;
                var (p, n, _) = Frame(f, at);
                p += n * (Math.Sin(age * 10 + k * 1.9) * 1.3 * s) + new Vector(0, .35 * k * k * s);
                Bead(dc, f, p, (2.7 - .34 * k) * s * (.8 + .4 * Noise(f.Seed, k + 1010)), fade * (1 - k / (beads + 1.0)));
            }
            if (post <= 0)
                return;
            // The landing: two flat ripples and a few drops that hop away.
            for (int ring = 0; ring < 2; ring++)
            {
                double pr = ring == 0 ? post : (post - .28) / .72;
                if (pr <= 0)
                    continue;
                double grown = 1 - Math.Pow(1 - pr, 2), ar = f.Opacity * Math.Pow(1 - pr, 1.5), rx = (6 + 20 * grown) * s;
                dc.DrawEllipse(null, InkPen(f.Deep, ar * .5, 2.2 * (1 - pr) + .6), f.B, rx, rx * .36);
                dc.DrawEllipse(null, InkPen(f.Pale, ar, 1.2 * (1 - pr) + .35), f.B, rx, rx * .36);
            }
            double settle = f.Opacity * Math.Pow(1 - post, 1.4);
            for (int i = 0; i < 5; i++)
            {
                var p = f.B + new Vector((Noise(f.Seed, i + 1020) - .5) * 2 * (8 + 16 * Noise(f.Seed, i + 1030)) * post * s,
                    -(9 + 11 * Noise(f.Seed, i + 1040)) * s * 4 * post * (1 - post));
                Bead(dc, f, p, (1.7 - .9 * post) * s, settle);
            }
        }

        private static void Bead(DrawingContext dc, Flight f, Point p, double r, double alpha)
        {
            if (r < .4 || alpha <= .03)
                return;
            dc.DrawEllipse(f.BeadBrush(alpha), InkPen(f.Deep, alpha * .6, .5), p, r, r * .93);
            dc.DrawEllipse(Ink(Colors.White, alpha * .95), null, p + new Vector(-r * .32, -r * .36), r * .27, r * .2);
        }

        // ───────────────────────────── Stardust ──────────────────────────────
        // A faint luminous wake, motes that spread, sink and twinkle out, and
        // four-point sparkles that pop for a moment.
        private static void RenderDust(DrawingContext dc, Flight f, double from, double to, double age, double fade, double post)
        {
            double s = f.Size;
            if (fade > .01 && to - from > .004)
            {
                var (head, _, _) = Frame(f, to);
                var tail = f.Position(from);
                dc.DrawGeometry(Along(tail, head, f.Deep, 0, f.Tint, fade * .46),
                    null,
                    Ribbon(f, from, to, 12, 6.5 * s, 2.2 * s, .16, age * 6, 9));
                dc.DrawGeometry(null, InkPen(f.Pale, fade * .8, 1.0 * s, true), StrokePath(Path(f, from, to, 12, 0)));
                Glow(dc, f.Pale, fade * .5, head, 9 * s, 9 * s);
            }
            int motes = 26 + 3 * f.Style;
            for (int i = 0; i < motes; i++)
            {
                double life = .30 + .36 * Noise(f.Seed, i + 1100);
                if (!Shed(f, i + 120, age, life, out double k, out double born))
                    continue;
                double tau = k * life;
                var (p, n, tan) = Frame(f, f.Progress(born / f.Duration) - f.Tail * .25 * Noise(f.Seed, i + 1110));
                p += n * ((Noise(f.Seed,
                    i + 1120) - .5) * 2 * (2.5 + 17 * k) * s) - tan * ((3 + 12 * Noise(f.Seed, i + 1130)) * k * s) + new Vector(0,
                    40 * tau * tau * s);
                double twinkle = .55 + .45 * Math.Sin(age * (13 + 9 * Noise(f.Seed, i + 1140)) + i * 1.7);
                double r = (1.0 + 1.9 * Noise(f.Seed, i + 1150)) * s * (1 - .45 * k);
                double a = f.Opacity * Math.Min(1, k * 9) * Math.Pow(1 - k, 1.15) * twinkle;
                // A darker halo first: it is what makes a pale mote show on a white page.
                Glow(dc, f.Deep, a * .5, p, r * 3.1, r * 3.1);
                Glow(dc, Blend(f.Tint, f.Pale, .55 * Noise(f.Seed, i + 1160)), a, p, r * 2.5, r * 2.5);
                dc.DrawEllipse(Ink(f.Pale, a), null, p, r * .45, r * .45);
            }
            int sparkles = 3 + f.Style / 2;
            for (int j = 0; j < sparkles; j++)
            {
                double life = .20 + .12 * Noise(f.Seed, j + 1200);
                if (!Shed(f, j + 160, age, life, out double k, out double born))
                    continue;
                var (p, n, _) = Frame(f, f.Progress(born / f.Duration) - f.Tail * .6 * Noise(f.Seed, j + 1210));
                double pop = Math.Sin(Math.PI * k);
                Sparkle(dc,
                    f,
                    p + n * ((Noise(f.Seed, j + 1220) - .5) * 26 * s),
                    (3.4 + 3.4 * Noise(f.Seed, j + 1230)) * s * pop,
                    f.Opacity * pop);
            }
            if (post <= 0)
                return;
            // The landing: a soft burst of motes and a few last sparkles.
            double e = 1 - Math.Pow(1 - post, 2.4), settle = f.Opacity * Math.Pow(1 - post, 1.2);
            Glow(dc, f.Tint, settle * .45, f.B, (12 + 20 * e) * s, (9 + 12 * e) * s);
            for (int i = 0; i < 14; i++)
            {
                double angle = 2 * Math.PI * (i + Noise(f.Seed, i + 1300)) / 14;
                var p = f.B + new Vector(Math.Cos(angle),
                    Math.Sin(angle)) * ((8 + 22 * Noise(f.Seed, i + 1310)) * e * s) + new Vector(0, 16 * post * post * s);
                double a = settle * (.6 + .4 * Math.Sin(age * 16 + i * 2.3));
                double r = (.8 + 1.4 * Noise(f.Seed, i + 1320)) * s;
                Glow(dc, Blend(f.Tint, f.Pale, Noise(f.Seed, i + 1330)), a, p, r * 2.4, r * 2.4);
                if ((i & 1) == 0)
                    dc.DrawEllipse(Ink(f.Pale, a), null, p, r * .5, r * .5);
            }
            for (int j = 0; j < 3; j++)
            {
                double pop = Math.Sin(Math.PI * Math.Clamp((post - j * .18) / .6, 0, 1));
                var p = f.B + new Vector((Noise(f.Seed, j + 1340) - .5) * 34 * s, (Noise(f.Seed, j + 1350) - .5) * 18 * s);
                Sparkle(dc, f, p, (3.2 + 3 * Noise(f.Seed, j + 1360)) * s * pop, f.Opacity * pop);
            }
        }

        private static void Sparkle(DrawingContext dc, Flight f, Point p, double radius, double alpha)
        {
            if (radius < .6 || alpha <= .03)
                return;
            Glow(dc, f.Tint, alpha * .55, p, radius * 1.3, radius * 1.3);
            dc.PushTransform(Frozen(new MatrixTransform(radius, 0, 0, radius, p.X, p.Y)));
            dc.DrawGeometry(Ink(Blend(Colors.White, f.Pale, .25), alpha), InkPen(f.Deep, alpha * .45, .09), Star);
            dc.Pop();
        }

        private static StreamGeometry FourPointStar()
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
                for (int k = 0; k < 8; k++)
                {
                    double angle = k * Math.PI / 4, radius = (k & 1) == 0 ? 1 : .2;
                    var p = new Point(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
                    if (k == 0)
                        ctx.BeginFigure(p, true, true);
                    else
                        ctx.LineTo(p, true, false);
                }
            g.Freeze();
            return g;
        }

        // ────────────────────────────── Building blocks ──────────────────────────────

        // A particle is shed along the way and lives through cycles of `life`
        // seconds: `k` is its age within the cycle (0..1), `born` the moment of
        // the flight it left the path. False while it is not yet born, or when
        // it would have left the path after the arrival.
        private static bool Shed(Flight f, int index, double age, double life, out double k, out double born)
        {
            double tau = (age + Noise(f.Seed, index * 7 + 500) * life) % life;
            born = age - tau;
            k = tau / life;
            return born >= 0 && born <= f.Duration;
        }

        // A tapered band along the path: nothing at the tail, widest near the
        // head, rounded at the head. `flicker` makes its width breathe and
        // `sway` moves the tail from side to side, both driven by `clock`.
        private static StreamGeometry Ribbon(Flight f, double from, double to, int samples, double width, double sway, double flicker, double clock, int salt)
        {
            var left = new Point[samples];
            var right = new Point[samples];
            for (int i = 0; i < samples; i++)
            {
                double u = i / (samples - 1d);
                var (p, n, _) = Frame(f, from + (to - from) * u);
                double profile = Math.Pow(u, .7);
                if (u > .82)
                {
                    double v = (u - .82) / .18;
                    profile *= Math.Sqrt(Math.Max(0, 1 - v * v));
                }
                double w = width * profile;
                if (flicker > 0)
                    w *= 1 + flicker * SmoothNoise(f.Seed, salt + i, clock);
                if (sway > 0)
                    p += n * (sway * (1 - u) * SmoothNoise(f.Seed, salt + 40 + i / 2, clock * .7));
                left[i] = p + n * w;
                right[i] = p - n * w;
            }
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(left[0], true, true);
                for (int i = 1; i < samples; i++)
                    ctx.LineTo(left[i], true, true);
                for (int i = samples - 1; i >= 0; i--)
                    ctx.LineTo(right[i], true, true);
            }
            g.Freeze();
            return g;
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

        // The path shifted sideways by a constant distance.
        private static List<Point> Beside(Flight f, double from, double to, int count, double offset)
        {
            var result = new List<Point>(count);
            for (var i = 0; i < count; i++)
            {
                var (p, n, _) = Frame(f, from + (to - from) * (i / (count - 1d)));
                result.Add(p + n * offset);
            }
            return result;
        }

        private static (Point p, Vector normal, Vector tangent) Frame(Flight f, double t)
        {
            t = Math.Clamp(t, 0, 1);
            Point p = f.Position(t);
            double u = 1 - t;
            Vector v = 3 * u * u * (f.C1 - f.A) + 6 * u * t * (f.C2 - f.C1) + 3 * t * t * (f.B - f.C2);
            if (v.LengthSquared < 0.00001)
                v = new Vector(1, 0);
            v.Normalize();
            return (p, new Vector(-v.Y, v.X), v);
        }

        private static void Stroke(DrawingContext dc, IReadOnlyList<Point> pts, Color c, double alpha, double weight)
        {
            if (pts.Count < 2 || alpha <= 0 || weight <= 0)
                return;
            Stroke(dc, StrokePath(pts), c, alpha, weight);
        }

        private static StreamGeometry StrokePath(IReadOnlyList<Point> pts)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(pts[0], false, false);
                for (int i = 1; i < pts.Count; i++)
                    ctx.LineTo(pts[i], true, false);
            }
            g.Freeze();
            return g;
        }

        private static void Stroke(DrawingContext dc, Geometry g, Color c, double alpha, double weight)
        {
            if (alpha <= 0 || weight <= 0)
                return;
            dc.DrawGeometry(null, InkPen(c, alpha, weight, true), g);
        }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);
    private static int Reflected(int seed, int count, int step)
    {
        int period = 2 * (count - 1), raw = seed * step % period;
        return raw < count ? raw : period - raw;
    }

    // Everything handed to a drawing context is frozen: an unfrozen brush, pen or
    // transform is tracked for changes on every frame, which costs time on both the
    // interface thread and the render thread.
    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    // A pen in a flat colour; `round` gives it round ends and joints. Kept and
    // reused like the brushes: widths are stepped by a sixteenth of a pixel.
    private static readonly Dictionary<(Brush, int, bool), Pen> PenCache = new();
    private static Pen InkPen(Color c, double opacity, double weight, bool round = false)
    {
        var key = (Ink(c, opacity), (int)Math.Round(weight * 16), round);
        if (PenCache.TryGetValue(key, out var pen))
            return pen;
        if (PenCache.Count > 8192)
            PenCache.Clear();
        pen = new Pen(key.Item1, key.Item2 / 16d);
        if (round)
        {
            pen.LineJoin = PenLineJoin.Round;
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
        }
        return PenCache[key] = Frozen(pen);
    }

    // Flat colour and soft round glow, kept and reused: a frame draws hundreds of
    // dots in a handful of colours. Opacity is stepped finely enough not to show.
    private static readonly Dictionary<uint, Brush> InkCache = new();
    private static readonly Dictionary<uint, BitmapSource> GlowCache = new();

    private static Brush Ink(Color c, double opacity)
    {
        uint level = (uint)Math.Round(Math.Clamp(opacity, 0, 1) * c.A / 255d * 63);
        if (level == 0)
            return Brushes.Transparent;
        uint key = level << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
        if (InkCache.TryGetValue(key, out var brush))
            return brush;
        if (InkCache.Count > 8192)
            InkCache.Clear();
        return InkCache[key] = Frozen(new SolidColorBrush(Color.FromArgb((byte)(level * 255 / 63), c.R, c.G, c.B)));
    }

    // A soft round glow: bright in the middle, half as bright at 42 % of the radius,
    // gone at the edge. It is a small picture stretched over the ellipse, because a
    // frame can hold hundreds of them and a textured square is the cheapest thing
    // to draw; a gradient brush for each one cost half the frame rate.
    private static void Glow(DrawingContext dc, Color c, double opacity, Point center, double rx, double ry)
    {
        uint level = (uint)Math.Round(Math.Clamp(opacity, 0, 1) * 23);
        if (level == 0 || rx <= 0 || ry <= 0)
            return;
        uint key = level << 24 | (uint)(c.R >> 3) << 16 | (uint)(c.G >> 3) << 8 | (uint)(c.B >> 3);
        if (!GlowCache.TryGetValue(key, out var dot))
        {
            if (GlowCache.Count > 3000)
                GlowCache.Clear();
            GlowCache[key] = dot = SoftDot(c, level / 23d);
        }
        dc.DrawImage(dot, new Rect(center.X - rx, center.Y - ry, rx * 2, ry * 2));
    }

    private static BitmapSource SoftDot(Color c, double peak)
    {
        const int size = 24;
        var data = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double dx = (x + .5) / size * 2 - 1, dy = (y + .5) / size * 2 - 1, d = Math.Sqrt(dx * dx + dy * dy);
                if (d >= 1)
                    continue;
                double a = peak * (d < .42 ? 1 - .5 * d / .42 : .5 * (1 - (d - .42) / .58));
                int i = (y * size + x) * 4;
                // Premultiplied blue, green, red, alpha.
                data[i] = (byte)(c.B * a);
                data[i + 1] = (byte)(c.G * a);
                data[i + 2] = (byte)(c.R * a);
                data[i + 3] = (byte)(255 * a);
            }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, data, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    // A colour that strengthens from the tail of a trail to its head.
    private static LinearGradientBrush Along(Point tail, Point head, Color from, double fromAlpha, Color to, double toAlpha)
    {
        static Color With(Color c, double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);
        return Frozen(new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = tail,
            EndPoint = head,
            GradientStops = new GradientStopCollection { new(With(from, fromAlpha), 0),
                new(With(to, toAlpha * .62), .5),
                new(With(to, toAlpha), 1) }
        });
    }

    private static Color Blend(Color a, Color b, double p)
    {
        p = Math.Clamp(p, 0, 1);
        return Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * p),
            (byte)Math.Round(a.G + (b.G - a.G) * p), (byte)Math.Round(a.B + (b.B - a.B) * p));
    }

    // A repeatable pseudo-random number in 0..1 for a seed and an index.
    private static double Noise(uint seed, int index)
    {
        uint v = unchecked(seed + (uint)index * 0x9e3779b9u);
        v ^= v >> 16;
        v = unchecked(v * 0x7feb352du);
        v ^= v >> 15;
        v = unchecked(v * 0x846ca68bu);
        v ^= v >> 16;
        return (v & 0xffffff) / 16777215d;
    }

    // Noise that changes smoothly as `phase` advances; -1..1.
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
