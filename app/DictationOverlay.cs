using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SparkSay;

/// <summary>
/// Transient, mouse-transparent visual feedback. It never focuses another
/// application, inserts text, or manages recording state.
/// </summary>
internal sealed class DictationOverlay : IDisposable
{
    private readonly OverlayWindow panel;
    private readonly WaveVisual wave = new();
    private readonly System.Windows.Controls.TextBlock transcript = new();
    private readonly System.Windows.Controls.Border transcriptBox;
    private readonly System.Windows.Controls.Border waveBox;
    private readonly DispatcherTimer hideTimer;
    private readonly WordEffects effects = new();
    private ScreenRect workArea;
    private bool recording;
    private bool processing;
    private bool showText;
    private bool showWave;
    private bool topEdge;
    private bool disposed;

    internal DictationOverlay()
    {
        panel = new OverlayWindow { Width = 476, Height = 106 };
        var body = new System.Windows.Controls.StackPanel { Margin = new Thickness(8) };
        waveBox = new System.Windows.Controls.Border
        {
            Background = new SolidColorBrush(Color.FromArgb(237, 23, 23, 24)),
            BorderThickness = new Thickness(0.75),
            BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)),
            CornerRadius = new CornerRadius(17),
            Child = wave,
            Width = 156,
            Height = 38,
            HorizontalAlignment = HorizontalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 8,
                ShadowDepth = 1,
                Opacity = .28
            }
        };
        body.Children.Add(waveBox);
        transcript.Foreground = new SolidColorBrush(Color.FromRgb(229, 236, 247));
        transcript.FontFamily = AppFonts.Text;
        transcript.FontSize = 13;
        transcript.FontWeight = FontWeights.Normal;
        transcript.TextAlignment = TextAlignment.Center;
        transcript.TextWrapping = TextWrapping.NoWrap;
        transcript.TextTrimming = TextTrimming.CharacterEllipsis;
        transcriptBox = new System.Windows.Controls.Border
        {
            Background = new SolidColorBrush(Color.FromArgb(220, 28, 28, 30)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(15, 6, 15, 6),
            Margin = new Thickness(0, 6, 0, 0),
            MinWidth = 106,
            MaxWidth = 440,
            HorizontalAlignment = HorizontalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 7,
                ShadowDepth = 1,
                Opacity = .25
            },
            Child = transcript,
            Visibility = Visibility.Collapsed
        };
        body.Children.Add(transcriptBox);
        panel.Content = body;
        hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        hideTimer.Tick += (_, _) =>
        {
            hideTimer.Stop();
            panel.Hide();
        };
        // Prepare the word effects while the application is idle, not during the first word.
        panel.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (!disposed)
                effects.Warm();
        }));
    }

    internal void Begin(bool top, bool showText, bool showWave = true)
    {
        panel.Dispatcher.VerifyAccess();
        if (disposed)
            return;
        hideTimer.Stop();
        effects.Clear();
        this.showText = showText;
        this.showWave = showWave || !showText;
        topEdge = top;
        recording = true;
        processing = false;
        transcript.Text = "Говорите…";
        transcriptBox.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        waveBox.Visibility = this.showWave ? Visibility.Visible : Visibility.Collapsed;
        transcriptBox.Margin = new Thickness(0, this.showWave ? 6 : 0, 0, 0);
        wave.Reset();
        workArea = OverlayWindow.ForegroundWorkArea();
        double height = 16 + (this.showWave ? 38 : 0) + (showText ? 32 : 0) + (this.showWave && showText ? 6 : 0);
        panel.ShowOn(workArea, top, showText ? 476 : 172, height);
        if (this.showWave)
            wave.Start();
    }

    internal void Update(string text, float level)
    {
        panel.Dispatcher.VerifyAccess();
        if (!recording || processing || disposed)
            return;
        wave.Level = Math.Clamp(float.IsFinite(level) ? level : 0, 0, 1);
        if (showText)
        {
            // Keep the current end of a long utterance visible.
            var compact = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (compact.Length > 76)
            {
                int from = compact.IndexOf(' ', compact.Length - 76);
                compact = "… " + compact[(from >= 0 && from < compact.Length - 1 ? from + 1 : compact.Length - 76)..];
            }
            var displayed = string.IsNullOrWhiteSpace(compact) ? "Говорите…" : compact;
            if (transcript.Text != displayed)
                transcript.Text = displayed;
        }
    }

    internal void Flight(string word, Point destinationPixels, string effect, double opacity = 0.8, double size = 1)
    {
        panel.Dispatcher.VerifyAccess();
        if (!recording || !panel.IsVisible || disposed || string.IsNullOrWhiteSpace(word)
            || !double.IsFinite(destinationPixels.X) || !double.IsFinite(destinationPixels.Y))
            return;
        // The caret can be on another display than the starting window. Use
        // the verified destination, never a guessed location.
        if (!workArea.Contains(destinationPixels))
        {
            var next = OverlayWindow.WorkAreaAt(destinationPixels);
            if (!next.Contains(destinationPixels))
                return;
            workArea = next;
            double height = 16 + (showWave ? 38 : 0) + (showText ? 32 : 0) + (showWave && showText ? 6 : 0);
            panel.ShowOn(workArea, topEdge, showText ? 476 : 172, height);
            panel.UpdateLayout();
        }
        try
        {
            FrameworkElement source = showText ? transcriptBox : waveBox;
            var origin = source.PointToScreen(new Point(source.ActualWidth * 0.5, source.ActualHeight * 0.5));
            effects.Fly(workArea, origin, destinationPixels, word, effect, opacity, size, VisualTreeHelper.GetDpi(source).DpiScaleX);
        }
        catch (InvalidOperationException) { /* panel is not yet connected to presentation source */ }
    }

    internal void Processing()
    {
        panel.Dispatcher.VerifyAccess();
        if (disposed || !recording)
            return;
        processing = true;
        wave.Stop();
        wave.Level = 0;
        transcript.Text = "Обработка…";
        transcriptBox.Visibility = Visibility.Visible;
    }

    internal void End(string? message = null, TimeSpan? hold = null)
    {
        panel.Dispatcher.VerifyAccess();
        if (disposed)
            return;
        recording = false;
        processing = false;
        wave.Stop();
        hideTimer.Stop();
        if (string.IsNullOrWhiteSpace(message) || !panel.IsVisible)
            panel.Hide();
        else
        {
            transcript.Text = message;
            transcriptBox.Visibility = Visibility.Visible;
            waveBox.Visibility = Visibility.Collapsed;
            transcriptBox.Margin = new Thickness(0);
            // Keep the panel at the same edge rather than causing a focus change.
            panel.ShowOn(workArea, topEdge, 476, 52);
            hideTimer.Interval = hold ?? TimeSpan.FromMilliseconds(1500);
            hideTimer.Start();
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        hideTimer.Stop();
        wave.Stop();
        effects.Dispose();
        panel.Close();
    }
}

internal sealed class WaveVisual : FrameworkElement
{
    private readonly DispatcherTimer timer;
    private readonly System.Diagnostics.Stopwatch clock = new();
    private bool rendering;
    private TimeSpan lastRenderTime = TimeSpan.MinValue;
    private double smoothLevel;
    private double elapsed;
    private double phase;
    private long lastMeter;
    private float level;
    internal float Level
    {
        get => level;
        set
        {
            level = Math.Clamp(float.IsFinite(value) ? value : 0, 0, 1);
            lastMeter = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    internal WaveVisual()
    {
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / 60) };
        timer.Tick += (_, _) => Tick();
        SnapsToDevicePixels = false;
    }

    internal void Reset()
    {
        Level = 0;
        elapsed = smoothLevel = phase = 0;
        clock.Reset();
        InvalidateVisual();
    }

    internal void Start()
    {
        clock.Restart();
        if (PresentationSource.FromVisual(this) == null)
            timer.Start();
        else if (!rendering)
        {
            rendering = true;
            lastRenderTime = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    internal void Stop()
    {
        timer.Stop();
        if (rendering)
        {
            CompositionTarget.Rendering -= OnRendering;
            rendering = false;
        }
        clock.Stop();
        Reset();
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
        var delta = Math.Clamp(clock.Elapsed.TotalSeconds - elapsed, 0, 0.08);
        elapsed = clock.Elapsed.TotalSeconds;
        var target = System.Diagnostics.Stopwatch.GetElapsedTime(lastMeter).TotalSeconds > .22
            ? 0 : Math.Clamp(Math.Log10(1 + Level * 30), 0, 1);
        double response = target > smoothLevel ? 15 : 5.5;
        smoothLevel += (target - smoothLevel) * (1 - Math.Exp(-delta * response));
        phase += delta * (2.8 + smoothLevel * 2.8);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth - 28, height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;
        dc.DrawGeometry(null, WavePens[0], WavePath(width, height, 1));
        dc.DrawGeometry(null, WavePens[1], WavePath(width, height, 2));
        var primary = WavePath(width, height, 0);
        for (int i = 2; i < WavePens.Length; i++)
            dc.DrawGeometry(null, WavePens[i], primary);
    }

    private static readonly Pen[] WavePens =
    {
        WavePen(Color.FromArgb(89, 194, 82, 235), 1.35),
        WavePen(Color.FromArgb(66, 69, 171, 250), 1.1),
        WavePen(Color.FromArgb(40, 48, 184, 217), 8),
        WavePen(Color.FromArgb(71, 48, 184, 217), 5),
        WavePen(Color.FromArgb(89, 179, 222, 255), 2.7),
        WavePen(Color.FromArgb(242, 245, 252, 255), 1.2)
    };

    private static Pen WavePen(Color color, double weight)
    {
        var pen = new Pen(new SolidColorBrush(color), weight)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private StreamGeometry WavePath(double width, double height, int strand)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (int i = 0; i <= 78; i++)
            {
                double u = i / 78d;
                double envelope = Math.Pow(Math.Max(0, Math.Sin(Math.PI * u)), 0.85);
                double peak = (0.9 + smoothLevel * 11.2) * envelope;
                double signal = strand switch
                {
                    1 => peak * 0.46 * Math.Sin(u * 5.2 * Math.PI - phase * .72 + .8),
                    2 => peak * 0.58 * Math.Sin(u * 3.8 * Math.PI + phase * .88 - .7),
                    _ => peak * (.72 * Math.Sin(u * 4.4 * Math.PI - phase) + .28 * Math.Sin(u * 8.3 * Math.PI + phase * .61))
                };
                var p = new Point(14 + width * u, height / 2 - signal);
                if (i == 0)
                    ctx.BeginFigure(p, false, false);
                else
                    ctx.LineTo(p, true, false);
            }
        }
        geometry.Freeze();
        return geometry;
    }
}

/// <summary>Physical monitor bounds; never guess WPF DIP coordinates from pixels.</summary>
internal readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    internal int Width => Right - Left;
    internal int Height => Bottom - Top;
    internal bool Contains(Point p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
}

internal sealed class OverlayWindow : Window
{
    private const int GwlStyle = -16, GwlExStyle = -20;
    private const long WsExNoActivate = 0x08000000, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000;
    private const long WsPopup = 0x80000000, WsFrameBits = 0x00C00000 | 0x00040000 | 0x00800000 | 0x00400000 | 0x00080000;
    private const uint NoActivate = 0x0010, NoZOrder = 0x0004, NoMove = 0x0002, NoSize = 0x0001, FrameChanged = 0x0020;
    private const uint MonitorDefaultToNearest = 2;
    private const int WmStyleChanging = 0x007C, WmNcDestroy = 0x0082;
    private ScreenRect positionedArea;
    // How the transparent window reaches the screen.
    // Composed: an ordinary hardware surface that the desktop compositor blends per
    // pixel. A frame costs the same whatever the window size.
    // Layered: WPF's AllowsTransparency, which copies the whole window through system
    // memory on every frame; a word flying across a large screen then halves the frame rate.
    internal static bool Composed { get; set; } = Environment.GetEnvironmentVariable("SPARKSAY_OVERLAY") != "layered";
    private readonly bool composed = Composed;
    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        internal int Left, Right, Top, Bottom;
    }
    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
    private static readonly SubclassProc KeepLayeredProc = KeepLayered;
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    // Input passes through a window only if it is layered, and WPF clears that style
    // on windows it does not present itself. This runs ahead of WPF and puts it back.
    private static IntPtr KeepLayered(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == WmNcDestroy)
            RemoveWindowSubclass(hwnd, KeepLayeredProc, id);
        var result = DefSubclassProc(hwnd, msg, wParam, lParam);
        if (msg == WmStyleChanging && unchecked((int)wParam.ToInt64()) == GwlExStyle)
            Marshal.WriteInt32(lParam, 4, Marshal.ReadInt32(lParam, 4) | unchecked((int)WsExLayered));
        return result;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        internal int X, Y;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left, Top, Right, Bottom;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Rect Monitor, Work;
        internal uint Flags;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    private readonly bool interactive;
    internal OverlayWindow(bool interactive = false)
    {
        // An interactive panel takes clicks (an undo button) but still never takes focus.
        this.interactive = interactive;
        FontFamily = AppFonts.Text;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = !composed;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = interactive;
        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (composed)
            {
                SetWindowSubclass(hwnd, KeepLayeredProc, (UIntPtr)1, UIntPtr.Zero);
                // A bare popup: no caption, border or frame for the compositor to draw.
                long plain = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
                SetWindowLongPtr(hwnd, GwlStyle, new IntPtr((plain & ~WsFrameBits) | WsPopup));
            }
            long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
            SetWindowLongPtr(hwnd,
                GwlExStyle,
                new IntPtr(style | WsExNoActivate | (interactive ? 0 : WsExTransparent) | WsExToolWindow | (composed ? WsExLayered : 0)));
            if (composed)
            {
                SetLayeredWindowAttributes(hwnd, 0, 255, 2);
                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } surface)
                    surface.BackgroundColor = Colors.Transparent;
                var whole = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref whole);
                // Windows 11 extras: square corners, no border, no non-client rendering.
                int value = 1;
                DwmSetWindowAttribute(hwnd, 33, ref value, sizeof(int));
                value = unchecked((int)0xFFFFFFFE);
                DwmSetWindowAttribute(hwnd, 34, ref value, sizeof(int));
                value = 1;
                DwmSetWindowAttribute(hwnd, 2, ref value, sizeof(int));
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, NoMove | NoSize | NoZOrder | NoActivate | FrameChanged);
            }
            if (HwndSource.FromHwnd(hwnd) is HwndSource source)
                source.AddHook(interactive ? NoActivateProc : WndProc);
        };
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg == 0x0084)
        {
            handled = true;
            return new IntPtr(-1);
        } // HTTRANSPARENT
        if (msg == 0x0021)
        {
            handled = true;
            return new IntPtr(3);
        } // MA_NOACTIVATE
        return IntPtr.Zero;
    }

    private static IntPtr NoActivateProc(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg == 0x0021)
        {
            handled = true;
            return new IntPtr(3);
        } // MA_NOACTIVATE
        return IntPtr.Zero;
    }

    internal static ScreenRect ForegroundWorkArea()
    {
        return ReadWorkArea(MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToNearest));
    }

    internal static ScreenRect WorkAreaAt(Point pixels) =>
        ReadWorkArea(MonitorFromPoint(new NativePoint
        {
            X = (int)Math.Clamp(pixels.X, int.MinValue, int.MaxValue),
            Y = (int)Math.Clamp(pixels.Y, int.MinValue, int.MaxValue)
        },
            MonitorDefaultToNearest));

    private static ScreenRect ReadWorkArea(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            return new ScreenRect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        return new ScreenRect(0, 0, (int)SystemParameters.PrimaryScreenWidth, (int)SystemParameters.PrimaryScreenHeight);
    }

    internal void ShowOn(ScreenRect work, bool top, double width, double height)
    {
        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        // If changing monitors, move the hidden HWND to a tiny rectangle
        // wholly on the new display so its per-monitor DPI can update.
        if (positionedArea != work && IsVisible)
            Hide();
        if (!IsVisible)
            SetWindowPos(hwnd, IntPtr.Zero, work.Left + work.Width / 2, work.Top + work.Height / 2, 1, 1, NoActivate | NoZOrder);
        positionedArea = work;
        var dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        var placement = CalculatePlacement(work, top, width, height, dpi);
        Width = placement.Width / dpi;
        Height = placement.Height / dpi;
        if (!IsVisible)
        {
            SetWindowPos(hwnd, IntPtr.Zero, placement.Left, placement.Top, placement.Width, placement.Height, NoActivate | NoZOrder);
            Show();
        }
        SetWindowPos(hwnd, IntPtr.Zero, placement.Left, placement.Top, placement.Width, placement.Height, NoActivate | NoZOrder);
    }

    internal static ScreenRect CalculatePlacement(ScreenRect work, bool top, double width, double height, double dpi)
    {
        // A work area can be momentarily empty while a monitor is reconfigured; Clamp would throw.
        int w = Math.Clamp((int)Math.Round(width * dpi), 1, Math.Max(1, work.Width));
        int h = Math.Clamp((int)Math.Round(height * dpi), 1, Math.Max(1, work.Height));
        int margin = Math.Clamp((int)Math.Round(32 * dpi), 0, Math.Max(0, work.Height - h));
        int x = work.Left + (work.Width - w) / 2;
        int y = top ? work.Top + margin : work.Bottom - h - margin;
        return new ScreenRect(x, y, x + w, y + h);
    }

    internal void Cover(ScreenRect work)
    {
        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible)
            SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, 1, 1, NoActivate | NoZOrder);
        var dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        Width = work.Width / dpi;
        Height = work.Height / dpi;
        if (!IsVisible)
        {
            SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, work.Width, work.Height, NoActivate | NoZOrder);
            Show();
        }
        SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, work.Width, work.Height, NoActivate | NoZOrder);
    }
}
