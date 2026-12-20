using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Konwerteroinator.Ui;

/// <summary>
/// Scena animacji etapu konwersji: płótno o stałym rozmiarze 640 x 230 jednostek
/// (okno skaluje je przez Viewbox) i proste kształty z animacjami w pętli.
/// <para>
/// Animacje są opisane jak klatki kluczowe: lista wartości i momentów (ułamki czasu
/// trwania 0-1), w których je osiąga - między nimi wartość zmienia się liniowo albo
/// skokowo. Ujemny początek (<c>begin</c>) oznacza animację rozpoczętą "w przeszłości":
/// kilka takich samych elementów z przesuniętym początkiem tworzy równy strumień.
/// </para>
/// <para>
/// Każda animacja ma własny zegar (AnimationClock) - scena zna je wszystkie, więc pauza
/// konwersji zatrzymuje całą scenę w miejscu, a wznowienie rusza ją dalej.
/// </para>
/// </summary>
internal sealed class AnimScene
{
    public const double SceneWidth = 640;
    public const double SceneHeight = 230;

    private static readonly FontFamily Mono = new("Consolas");

    private readonly List<AnimationClock> _clocks = [];

    /// <summary>Tło jak tło sekcji - zatrzymana klatka w pauzie (bez przezroczystości) nie odcina się od niego.</summary>
    private static readonly Brush Background = Anim.ToBrush("#000000");

    public Canvas Root { get; } = new() { Width = SceneWidth, Height = SceneHeight, ClipToBounds = true, Background = Background };

    // ---------------------------------------------------------------------
    //  Kształty (współrzędne w jednostkach sceny)
    // ---------------------------------------------------------------------

    /// <summary>Grupa elementów przesunięta o (x, y) - jak &lt;g transform="translate"&gt; w SVG.</summary>
    public Canvas Group(Panel parent, double x = 0, double y = 0, double opacity = 1)
    {
        var group = new Canvas { Opacity = opacity };
        Canvas.SetLeft(group, x);
        Canvas.SetTop(group, y);
        parent.Children.Add(group);
        return group;
    }

    /// <summary>Grupa, z której widać tylko prostokąt (x, y, w, h) - reszta jest ucięta.</summary>
    public Canvas ClipGroup(Panel parent, double x, double y, double w, double h, double radius = 0)
    {
        Canvas group = Group(parent);
        group.Clip = new RectangleGeometry(new Rect(x, y, w, h), radius, radius);
        return group;
    }

    public Rectangle Rect(Panel parent, double x, double y, double w, double h, Brush? fill, Brush? stroke = null,
                          double strokeWidth = 1, double radius = 0, double opacity = 1)
    {
        var rect = new Rectangle
        {
            Width = w, Height = h, Fill = fill, Stroke = stroke, StrokeThickness = stroke is null ? 0 : strokeWidth,
            RadiusX = radius, RadiusY = radius, Opacity = opacity,
        };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        parent.Children.Add(rect);
        return rect;
    }

    public Line Line(Panel parent, double x1, double y1, double x2, double y2, Brush stroke, double strokeWidth = 1,
                     double opacity = 1)
    {
        var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = stroke, StrokeThickness = strokeWidth, Opacity = opacity };
        parent.Children.Add(line);
        return line;
    }

    /// <summary>Ścieżka w zapisie jak SVG ("M0 0L10 10..."); liczby z kropką dziesiętną.</summary>
    public Path Path(Panel parent, string data, Brush? fill, Brush? stroke = null, double strokeWidth = 1, double opacity = 1)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data), Fill = fill, Stroke = stroke, StrokeThickness = strokeWidth, Opacity = opacity,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        parent.Children.Add(path);
        return path;
    }

    public Ellipse Circle(Panel parent, double cx, double cy, double r, Brush? fill, Brush? stroke = null, double strokeWidth = 1)
    {
        var circle = new Ellipse
        {
            Width = 2 * r, Height = 2 * r, Fill = fill, Stroke = stroke, StrokeThickness = stroke is null ? 0 : strokeWidth,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        Canvas.SetLeft(circle, cx - r);
        Canvas.SetTop(circle, cy - r);
        parent.Children.Add(circle);
        return circle;
    }

    public enum Anchor { Start, Middle, End }

    /// <summary>
    /// Tekst o linii bazowej na wysokości <paramref name="y"/> (jak w SVG); <paramref name="x"/>
    /// to początek, środek albo koniec tekstu, zależnie od <paramref name="anchor"/>.
    /// </summary>
    public TextBlock Text(Panel parent, double x, double y, string text, Brush color, double size = 12,
                          Anchor anchor = Anchor.Start)
    {
        const double Box = 400;   // szerokość pola przy wyrównaniu do środka / do końca
        var block = new TextBlock
        {
            Text = text, Foreground = color, FontFamily = Mono, FontSize = size,
            TextAlignment = anchor switch { Anchor.Middle => TextAlignment.Center, Anchor.End => TextAlignment.Right, _ => TextAlignment.Left },
        };
        if (anchor != Anchor.Start) block.Width = Box;
        double left = anchor switch { Anchor.Middle => x - Box / 2, Anchor.End => x - Box, _ => x };
        Canvas.SetLeft(block, left);
        Canvas.SetTop(block, y - size * 0.95);   // linia bazowa Consolas ≈ 0,95 wysokości czcionki od góry pola
        parent.Children.Add(block);
        return block;
    }

    /// <summary>
    /// Kreskowanie linii w jednostkach sceny (WPF liczy je w grubościach linii, SVG w jednostkach).
    /// </summary>
    public static void Dash(Shape shape, params double[] lengths) =>
        shape.StrokeDashArray = new DoubleCollection(lengths.Select(l => l / shape.StrokeThickness));

    // ---------------------------------------------------------------------
    //  Animacje
    // ---------------------------------------------------------------------

    /// <summary>
    /// Animacja liczby w pętli. <paramref name="keyTimes"/> - ułamki czasu trwania dla kolejnych
    /// wartości; null = rozłożone równo.
    /// </summary>
    public void Animate(IAnimatable target, DependencyProperty property, double seconds, double[] values,
                        double[]? keyTimes = null, double begin = 0, bool discrete = false)
    {
        var animation = new DoubleAnimationUsingKeyFrames();
        for (int i = 0; i < values.Length; i++)
        {
            KeyTime time = At(seconds, keyTimes, i, values.Length);
            animation.KeyFrames.Add(discrete
                ? new DiscreteDoubleKeyFrame(values[i], time)
                : new LinearDoubleKeyFrame(values[i], time));
        }
        Start(target, property, animation, seconds, begin);
    }

    /// <summary>Animacja koloru pędzla w pętli. Pędzel nie może być zamrożony.</summary>
    public void AnimateColor(SolidColorBrush brush, double seconds, Color[] values, double[]? keyTimes = null,
                             double begin = 0, bool discrete = false)
    {
        var animation = new ColorAnimationUsingKeyFrames();
        for (int i = 0; i < values.Length; i++)
        {
            KeyTime time = At(seconds, keyTimes, i, values.Length);
            animation.KeyFrames.Add(discrete
                ? new DiscreteColorKeyFrame(values[i], time)
                : new LinearColorKeyFrame(values[i], time));
        }
        Start(brush, SolidColorBrush.ColorProperty, animation, seconds, begin);
    }

    /// <summary>Ruch elementu po punktach (przesunięcie względem jego miejsca).</summary>
    public void Move(UIElement element, double seconds, (double X, double Y)[] points, double[]? keyTimes = null,
                     double begin = 0, bool discrete = false)
    {
        var shift = new TranslateTransform();
        element.RenderTransform = shift;
        Animate(shift, TranslateTransform.XProperty, seconds, [.. points.Select(p => p.X)], keyTimes, begin, discrete);
        Animate(shift, TranslateTransform.YProperty, seconds, [.. points.Select(p => p.Y)], keyTimes, begin, discrete);
    }

    /// <summary>Skalowanie elementu względem jego lewego górnego rogu (jak scale w SVG).</summary>
    public void Scale(UIElement element, double seconds, double[] values, double[]? keyTimes = null, double begin = 0)
    {
        var scale = new ScaleTransform();
        element.RenderTransform = scale;
        Animate(scale, ScaleTransform.ScaleXProperty, seconds, values, keyTimes, begin);
        Animate(scale, ScaleTransform.ScaleYProperty, seconds, values, keyTimes, begin);
    }

    /// <summary>Obrót w kółko wokół punktu (cx, cy).</summary>
    public void Spin(UIElement element, double secondsPerTurn, double cx, double cy)
    {
        var rotation = new RotateTransform(0, cx, cy);
        element.RenderTransform = rotation;
        Animate(rotation, RotateTransform.AngleProperty, secondsPerTurn, [0, 360]);
    }

    /// <summary>Wychylenia o kąty <paramref name="angles"/> (stopnie) wokół punktu (cx, cy) - kołysanie.</summary>
    public void Swing(UIElement element, double seconds, double cx, double cy, double[] angles, double[]? keyTimes = null)
    {
        var rotation = new RotateTransform(0, cx, cy);
        element.RenderTransform = rotation;
        Animate(rotation, RotateTransform.AngleProperty, seconds, angles, keyTimes);
    }

    /// <summary>Zatrzymanie całej sceny w miejscu (pauza konwersji, ukryta animacja).</summary>
    public void Pause()
    {
        foreach (AnimationClock clock in _clocks) clock.Controller?.Pause();
    }

    public void Resume()
    {
        foreach (AnimationClock clock in _clocks) clock.Controller?.Resume();
    }

    /// <summary>Koniec sceny - zegary przestają tykać (scena jest zastępowana inną).</summary>
    public void Stop()
    {
        foreach (AnimationClock clock in _clocks) clock.Controller?.Stop();
        _clocks.Clear();
    }

    private static KeyTime At(double seconds, double[]? keyTimes, int i, int count)
    {
        double fraction = keyTimes?[i] ?? (count == 1 ? 0 : (double)i / (count - 1));
        return KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds * fraction));
    }

    private void Start(IAnimatable target, DependencyProperty property, AnimationTimeline animation, double seconds, double begin)
    {
        animation.Duration = TimeSpan.FromSeconds(seconds);
        animation.RepeatBehavior = RepeatBehavior.Forever;
        animation.BeginTime = TimeSpan.FromSeconds(begin);   // ujemny = rozpoczęta wcześniej
        AnimationClock clock = animation.CreateClock();
        target.ApplyAnimationClock(property, clock);
        _clocks.Add(clock);
    }
}
