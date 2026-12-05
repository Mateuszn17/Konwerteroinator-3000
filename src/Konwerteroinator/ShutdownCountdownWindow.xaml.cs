using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Konwerteroinator.Core;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>
/// Odliczanie do wyłączenia komputera po zakończeniu kolejki: pierścień
/// z czasem, podsumowanie pracy i dwa przyciski - Wyłącz teraz / Anuluj.
/// Okno ma zwrócić uwagę użytkownika siedzącego przy innym programie:
/// jest zawsze na wierzchu (Topmost), ma własny przycisk na pasku zadań
/// i miga nim, dopóki użytkownik go nie kliknie.
/// </summary>
public partial class ShutdownCountdownWindow : Window
{
    /// <summary>
    /// Najdłuższy krok odliczania między dwoma tyknięciami zegara. Po uśpieniu
    /// komputera (np. ręcznym) zegar systemowy przeskakuje o cały czas snu -
    /// bez limitu komputer wyłączyłby się zaraz po wybudzeniu, bez odliczania.
    /// </summary>
    private const long MaxStepMs = 2000;

    private readonly TimeSpan _total;
    private TimeSpan _remaining;
    private long _lastTickMs;
    private bool _finalSeconds;

    /// <summary>true = wyłączyć komputer (czas minął albo Wyłącz teraz).</summary>
    private bool _shutDown;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    private ShutdownCountdownWindow(TimeSpan delay, int succeeded, int failed, TimeSpan elapsed, string note)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);

        _total = _remaining = delay;
        TxtHeader.Text = Strings.Shutdown_Title.ToUpperInvariant();
        TxtMessage.Text = note + "\n\n" + Strings.Shutdown_Message;
        TxtSucceeded.Text = succeeded.ToString();
        TxtFailed.Text = failed.ToString();
        if (failed > 0) TxtFailed.Foreground = Anim.ToBrush("#EF4444");
        TxtElapsed.Text = DisplayFormat.Duration(elapsed);
        TxtTime.Text = FormatRemaining(delay);

        _timer.Tick += Timer_Tick;
    }

    /// <summary>
    /// Pokazuje odliczanie i czeka na jego koniec (okno modalne).
    /// Zwraca true, gdy komputer ma zostać wyłączony; false = Anuluj.
    /// </summary>
    public static bool Run(TimeSpan delay, int succeeded, int failed, TimeSpan elapsed, string note)
    {
        var window = new ShutdownCountdownWindow(delay, succeeded, failed, elapsed, note);
        window.ShowDialog();
        return window._shutDown;
    }

    // ---------------------------------------------------------------------
    //  Start i koniec
    // ---------------------------------------------------------------------

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        DrawRing(1.0);
        StartAnimations();

        _lastTickMs = Environment.TickCount64;
        _timer.Start();

        BtnCancel.Focus();
        Anim.FadeSlideIn(Root, fromY: 10, ms: 260);

        // Activate działa, jeśli Windows pozwoli (program w tle zwykle nie może
        // zabrać fokusu innemu programowi) - wtedy zostaje Topmost i miganie
        Activate();
        TaskbarFlash.Start(this);
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _timer.Stop();
        TaskbarFlash.Stop(this);
    }

    private void BtnShutdownNow_Click(object sender, RoutedEventArgs e)
    {
        _shutDown = true;
        Close();
    }

    // Zamknięcie krzyżykiem i Esc też anulują - _shutDown zostaje false
    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    // ---------------------------------------------------------------------
    //  Odliczanie
    // ---------------------------------------------------------------------

    /// <summary>
    /// Czas liczony z zegara systemowego, a nie z liczby tyknięć - DispatcherTimer
    /// potrafi się spóźnić (obciążony procesor), a odliczanie nie może przez to
    /// rozciągać się w nieskończoność. Działa także przy zablokowanym ekranie:
    /// WPF wtedy nie rysuje, ale zegar okna tyka dalej.
    /// </summary>
    private void Timer_Tick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        long step = Math.Min(now - _lastTickMs, MaxStepMs);
        _lastTickMs = now;

        _remaining -= TimeSpan.FromMilliseconds(step);
        if (_remaining <= TimeSpan.Zero)
        {
            _shutDown = true;
            Close();
            return;
        }

        TxtTime.Text = FormatRemaining(_remaining);
        DrawRing(_remaining / _total);

        if (!_finalSeconds && _remaining <= TimeSpan.FromSeconds(10))
        {
            // Ostatnie sekundy: czas na czerwono i pulsuje
            _finalSeconds = true;
            TxtTime.Foreground = Anim.ToBrush("#EF4444");
            Anim.StartPulse(TxtTime, to: 0.35, ms: 500);
        }
    }

    /// <summary>mm:ss, zaokrąglone w górę - "00:00" pojawiłoby się na sekundę przed wyłączeniem.</summary>
    private static string FormatRemaining(TimeSpan remaining)
    {
        int seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        return $"{seconds / 60:00}:{seconds % 60:00}";
    }

    // ---------------------------------------------------------------------
    //  Animacje
    // ---------------------------------------------------------------------

    /// <summary>
    /// Łuk pozostałego czasu: od godziny 12 zgodnie z ruchem wskazówek zegara.
    /// Koniec łuku cofa się z czasem do góry - jak opróżniająca się tarcza.
    /// </summary>
    private void DrawRing(double fraction)
    {
        double size = RingArc.ActualWidth;
        if (size <= 0) return;

        double radius = (size - RingArc.StrokeThickness) / 2;
        var center = new Point(size / 2, size / 2);

        if (fraction >= 0.9999)
        {
            RingArc.Data = new EllipseGeometry(center, radius, radius);
            return;
        }

        // Łuk z tym samym początkiem i końcem nie rysuje niczego - stąd osobno pełny okrąg powyżej
        double angle = Math.Clamp(fraction, 0, 1) * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));

        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0,
                                           isLargeArc: angle > Math.PI, SweepDirection.Clockwise, isStroked: true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        RingArc.Data = geometry;
    }

    /// <summary>Pulsująca czerwona poświata łuku (jak przy "3000" na splashu) i wolno obracające się kropki.</summary>
    private void StartAnimations()
    {
        var glow = new DropShadowEffect
        {
            Color = Anim.ToColor("#EF4444"),
            ShadowDepth = 0,
            BlurRadius = 6,
            Opacity = 0.9,
        };
        RingArc.Effect = glow;
        glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(6, 26, TimeSpan.FromMilliseconds(1100))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        });

        Anim.StartSpin(RingDots, msPerTurn: 16000);
    }

    // ---------------------------------------------------------------------
    //  Miganie na pasku zadań
    // ---------------------------------------------------------------------

    /// <summary>
    /// FlashWindowEx: przycisk okna na pasku zadań miga (kolorem akcentu
    /// powiadomień), a potem zostaje podświetlony, dopóki użytkownik nie
    /// przełączy się na okno - tak jak przy nowej wiadomości w komunikatorze.
    /// </summary>
    private static class TaskbarFlash
    {
        private const uint FlashwStop = 0x0;
        private const uint FlashwAll = 0x3;           // pasek tytułu i przycisk na pasku zadań
        private const uint FlashwTimerNoFg = 0xC;     // do chwili, gdy okno trafi na pierwszy plan

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashWInfo
        {
            public uint Size;
            public IntPtr Hwnd;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        [DllImport("user32.dll")]
        private static extern bool FlashWindowEx(ref FlashWInfo info);

        public static void Start(Window window) => Flash(window, FlashwAll | FlashwTimerNoFg);

        public static void Stop(Window window) => Flash(window, FlashwStop);

        private static void Flash(Window window, uint flags)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var info = new FlashWInfo
            {
                Size = (uint)Marshal.SizeOf<FlashWInfo>(),
                Hwnd = hwnd,
                Flags = flags,
                Count = uint.MaxValue,   // bez limitu - kończy je przejście na okno albo FLASHW_STOP
                Timeout = 0,             // domyślne tempo migania kursora
            };
            FlashWindowEx(ref info);
        }
    }
}
