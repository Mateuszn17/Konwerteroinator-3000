using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Konwerteroinator.Ui;

/// <summary>
/// Tło wyboru trybu: podłoga z kropek w perspektywie, które bez końca uciekają
/// w dal. Kropki dociągają się do kursora, a po wyborze trybu - do ramki
/// zaznaczonej karty.
/// <para>
/// Kropki (dwa - trzy tysiące, 60 razy na sekundę) są malowane wprost w tablicy pikseli,
/// a WPF tylko pokazuje gotowy obraz. Rysowanie każdej kropki jako kształtu WPF
/// zajmowało większą część jednego rdzenia procesora.
/// </para>
/// </summary>
public sealed class DotField : FrameworkElement
{
    // Siatka w "świecie": z = odległość od patrzącego, 1 = dolna krawędź pola
    private const double NearZ = 1.0, FarZ = 5.2, RowStep = 0.12;
    private const double ColumnStep = 34;      // odstęp kolumn przy dolnej krawędzi, w pikselach
    private const double Speed = 0.16;         // ruch w dal, w jednostkach z na sekundę
    private const double Horizon = 0.12;       // wysokość horyzontu jako ułamek wysokości pola

    private const double CursorRadius = 130, CursorPull = 0.55;
    private const double TargetRadius = 105, TargetPull = 0.9;

    /// <summary>
    /// Najkrótszy odstęp między klatkami kropek (najwyżej ok. 85 klatek/s). WPF woła rysowanie przy każdym
    /// odświeżeniu ekranu, więc kropki rysują się co odświeżenie (60 i 75 Hz) albo co drugie / trzecie
    /// (120 Hz - 60 kl/s, 144 Hz - 72 kl/s, 240 Hz - 80 kl/s) - zawsze w równych odstępach. Próg z dala od
    /// wielokrotności typowych odświeżeń, żeby drobne wahania nie gubiły klatek.
    /// </summary>
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(11.5);

    private static readonly Color Gray = Anim.ToColor("#A6A6AE"), Red = Anim.ToColor("#EF4444");

    /// <summary>Obraz pola w pikselach ekranu i jego bufor; null = jeszcze bez rozmiaru.</summary>
    private WriteableBitmap? _bitmap;
    private int[] _pixels = [];
    private double _pixelScale = 1;            // piksele ekranu na jednostkę WPF (125% = 1,25)

    private FrameworkElement? _target;
    private Rect _targetRect = Rect.Empty;
    private double _targetStrength;

    private Point _cursor;
    private double _cursorStrength;

    private double _scroll;                    // przesunięcie siatki w dal, 0..RowStep
    private TimeSpan _lastFrame;
    private bool _running;
    private bool _paused;

    public DotField()
    {
        IsHitTestVisible = false;   // kliknięcia przechodzą do kart
        IsVisibleChanged += (_, _) => UpdateRunning();
        Loaded += (_, _) => UpdateRunning();
        Unloaded += (_, _) => Stop();
    }

    /// <summary>Wstrzymanie ruchu, gdy pola i tak nie widać.</summary>
    public bool IsPaused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            UpdateRunning();
        }
    }

    /// <summary>Element, do którego ramki dociągają się kropki; null = żaden.</summary>
    public FrameworkElement? Target
    {
        get => _target;
        set
        {
            if (_target == value) return;
            _target = value;
            _targetStrength = 0;   // siła narasta od nowa - kropki przelatują do nowej karty
        }
    }

    private void UpdateRunning()
    {
        if (IsVisible && IsLoaded && !_paused) Start();
        else Stop();
    }

    private void Start()
    {
        if (_running) return;
        _running = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;   // zdarzenie statyczne - bez odpięcia trzymałoby kontrolkę w pamięci
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastFrame == TimeSpan.Zero) _lastFrame = now - FrameInterval;
        if (now - _lastFrame < FrameInterval) return;

        double dt = Math.Min((now - _lastFrame).TotalSeconds, 0.1);   // po przerwie bez skoku
        _lastFrame = now;

        // Windows z wyłączonymi animacjami: pole stoi, reaguje tylko na kursor i wybór
        if (SystemParameters.ClientAreaAnimation) _scroll = (_scroll + Speed * dt) % RowStep;

        UpdateCursor(dt);
        UpdateTarget(dt);
        Paint();
    }

    private void UpdateCursor(double dt)
    {
        Point mouse = Mouse.GetPosition(this);
        bool inside = Window.GetWindow(this)?.IsMouseOver == true
                      && mouse.X >= 0 && mouse.Y >= 0 && mouse.X <= ActualWidth && mouse.Y <= ActualHeight;
        if (inside)
        {
            // Kropki gonią kursor z lekkim opóźnieniem; po wejściu w pole zaczynają od razu przy nim
            double follow = _cursorStrength < 0.02 ? 1 : Approach(dt, 12);
            _cursor += (mouse - _cursor) * follow;
        }
        _cursorStrength += ((inside ? 1 : 0) - _cursorStrength) * Approach(dt, 5);
    }

    private void UpdateTarget(double dt)
    {
        _targetStrength += ((_target is null ? 0 : 1) - _targetStrength) * Approach(dt, 3);
        if (_target is { IsVisible: true } && IsAncestorShared(_target))
        {
            _targetRect = _target.TransformToVisual(this).TransformBounds(new Rect(_target.RenderSize));
        }
    }

    private bool IsAncestorShared(FrameworkElement element) =>
        PresentationSource.FromVisual(this) is { } source && source == PresentationSource.FromVisual(element);

    /// <summary>Przejście 0 → 1 bez załamań na końcach (smoothstep); poza zakresem 0-1 wartość skrajna.</summary>
    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Jaka część drogi do celu mija w czasie dt - wygładzanie niezależne od liczby klatek na sekundę.</summary>
    private static double Approach(double dt, double rate) => 1 - Math.Exp(-rate * dt);

    protected override void OnRender(DrawingContext dc)
    {
        PrepareBitmap();
        Paint();   // od razu po zmianie rozmiaru, także gdy pole stoi
        if (_bitmap is not null) dc.DrawImage(_bitmap, new Rect(0, 0, _bitmap.PixelWidth / _pixelScale, _bitmap.PixelHeight / _pixelScale));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    /// <summary>Bitmapa o rozmiarze pola; nowa tylko po zmianie rozmiaru albo skali ekranu.</summary>
    private void PrepareBitmap()
    {
        _pixelScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int width = (int)Math.Ceiling(ActualWidth * _pixelScale), height = (int)Math.Ceiling(ActualHeight * _pixelScale);
        if (width <= 0 || height <= 0)
        {
            _bitmap = null;
            return;
        }
        if (_bitmap?.PixelWidth == width && _bitmap.PixelHeight == height) return;

        _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        _pixels = new int[width * height];
    }

    private void Paint()
    {
        if (_bitmap is not WriteableBitmap bitmap) return;
        Array.Clear(_pixels);

        double width = ActualWidth, height = ActualHeight;
        double horizon = height * Horizon, center = width / 2;
        for (double row = FarZ; row >= NearZ - RowStep; row -= RowStep)   // od najdalszych - bliższe na wierzchu
        {
            double z = row + _scroll;
            if (z is < NearZ or > FarZ) continue;

            double scale = NearZ / z;
            double y = horizon + (height - horizon) * scale;
            double step = ColumnStep * scale;

            // Rozpływanie się w dali i łagodne pojawianie przy dolnej krawędzi. Krzywa dochodzi do zera
            // bez załamania, a kropka jednocześnie maleje - nie widać chwili, w której znika
            double far = Smooth((FarZ - z) / 3.2);
            double light = far * Smooth((z - NearZ) / 0.3);
            if (light < 0.004) continue;
            double radius = (0.6 + 1.5 * scale) * (0.45 + 0.55 * far);

            int columns = (int)(center / step) + 1;
            for (int c = -columns; c <= columns; c++)
            {
                var dot = new Point(center + c * step, y);
                double pull = Attract(ref dot);
                PaintDot(bitmap.PixelWidth, bitmap.PixelHeight, dot, radius * (1 + 0.5 * pull), Math.Min(1, light * (0.8 + pull)), pull);
            }
        }
        bitmap.WritePixels(new Int32Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight), _pixels, bitmap.PixelWidth * 4, 0);
    }

    /// <summary>
    /// Kropka z wygładzonym brzegiem: piksel jest tym mocniejszy, im większą jego część przykrywa koło.
    /// Kolory są pomnożone przez krycie (format Pbgra32), bo tego oczekuje WPF.
    /// </summary>
    private void PaintDot(int width, int height, Point dot, double radius, double alpha, double pull)
    {
        double cx = dot.X * _pixelScale - 0.5, cy = dot.Y * _pixelScale - 0.5, r = radius * _pixelScale;

        // Kropka mniejsza niż piksel: zamiast maleć dalej, blednie - inaczej migotałaby między pikselami
        if (r < 0.5)
        {
            alpha *= r * r / 0.25;
            r = 0.5;
        }
        double mix = Math.Min(1, pull * 1.6);   // pełna czerwień już przy umiarkowanym przyciągnięciu
        double red = Gray.R + (Red.R - Gray.R) * mix, green = Gray.G + (Red.G - Gray.G) * mix, blue = Gray.B + (Red.B - Gray.B) * mix;

        int left = Math.Max(0, (int)Math.Floor(cx - r)), right = Math.Min(width - 1, (int)Math.Ceiling(cx + r));
        int top = Math.Max(0, (int)Math.Floor(cy - r)), bottom = Math.Min(height - 1, (int)Math.Ceiling(cy + r));
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                double distance = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                double cover = Math.Clamp(r + 0.5 - distance, 0, 1) * alpha;
                if (cover <= 0.002) continue;

                int index = y * width + x;
                int color = (int)(255 * cover) << 24 | (int)(red * cover) << 16 | (int)(green * cover) << 8 | (int)(blue * cover);
                if ((uint)color > (uint)_pixels[index]) _pixels[index] = color;   // zachodzące kropki: wygrywa mocniejsza
            }
        }
    }

    /// <summary>Przesuwa kropkę w stronę kursora i ramki wybranej karty; zwraca siłę przyciągnięcia 0-1 (kolor).</summary>
    private double Attract(ref Point dot)
    {
        double total = 0;
        if (_targetStrength > 0.01 && !_targetRect.IsEmpty)
        {
            // Najbliższy punkt ramki - kropki układają się wzdłuż krawędzi karty
            var edge = new Point(Math.Clamp(dot.X, _targetRect.Left, _targetRect.Right),
                                 Math.Clamp(dot.Y, _targetRect.Top, _targetRect.Bottom));
            total = Pull(ref dot, edge, TargetRadius, TargetPull * _targetStrength);
        }
        if (_cursorStrength > 0.01)
        {
            total = Math.Max(total, Pull(ref dot, _cursor, CursorRadius, CursorPull * _cursorStrength));
        }
        return total;
    }

    private static double Pull(ref Point dot, Point to, double radius, double strength)
    {
        Vector way = to - dot;
        double weight = strength * Math.Exp(-way.LengthSquared / (radius * radius));
        dot += way * weight;
        return weight;
    }
}
