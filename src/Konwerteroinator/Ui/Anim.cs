using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Konwerteroinator.Ui;

/// <summary>
/// Animacje okna, tworzone z kodu. Każda metoda dotyczy jednej właściwości
/// jednego elementu; BeginAnimation(..., null) zatrzymuje animację
/// i przywraca wartość ustawioną zwykłym przypisaniem.
/// </summary>
internal static class Anim
{
    /// <summary>Kolor z zapisu "#RRGGBB" albo "#AARRGGBB".</summary>
    public static Color ToColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>
    /// Pędzel w jednym kolorze. Zamrożony (Freeze) - tańszy w rysowaniu
    /// i bezpieczny do współdzielenia między elementami.
    /// </summary>
    public static SolidColorBrush ToBrush(string hex)
    {
        var brush = new SolidColorBrush(ToColor(hex));
        brush.Freeze();
        return brush;
    }

    /// <summary>Animacja liczby z łagodnym hamowaniem na końcu.</summary>
    public static DoubleAnimation Double(double to, int ms, int beginMs = 0) => new()
    {
        To = to,
        Duration = TimeSpan.FromMilliseconds(ms),
        BeginTime = TimeSpan.FromMilliseconds(beginMs),
        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
    };

    /// <summary>Pojawienie się elementu: rozjaśnienie + wjazd z dołu.</summary>
    public static void FadeSlideIn(UIElement element, int delayMs = 0, double fromY = 24, int ms = 420)
    {
        element.Opacity = 0;
        var shift = new TranslateTransform(0, fromY);
        element.RenderTransform = shift;

        DoubleAnimation fade = Double(1.0, ms, delayMs);
        fade.From = 0.0;
        DoubleAnimation slide = Double(0.0, ms, delayMs);
        slide.From = fromY;

        element.BeginAnimation(UIElement.OpacityProperty, fade);
        shift.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    /// <summary>Płynna zmiana szerokości wypełnienia paska - procent szerokości tła.</summary>
    public static void SetBarWidth(FrameworkElement back, FrameworkElement fill, double percent, int ms = 220)
    {
        double total = back.ActualWidth;
        if (total <= 0) return;   // pasek niewidoczny (inna zakładka) - odświeży go SizeChanged

        double target = total * Math.Clamp(percent, 0, 100) / 100.0;
        if (double.IsNaN(fill.Width)) fill.Width = 0;
        fill.BeginAnimation(FrameworkElement.WidthProperty, Double(target, ms));
    }

    /// <summary>Ustawia szerokość od razu, bez animacji (np. po zmianie rozmiaru okna).</summary>
    public static void SnapBarWidth(FrameworkElement back, FrameworkElement fill, double percent)
    {
        fill.BeginAnimation(FrameworkElement.WidthProperty, null);
        fill.Width = Math.Max(0, back.ActualWidth * Math.Clamp(percent, 0, 100) / 100.0);
    }

    /// <summary>Pulsowanie przezroczystości w nieskończoność.</summary>
    public static void StartPulse(UIElement element, double to, int ms, int beginMs = 0)
    {
        var pulse = new DoubleAnimation
        {
            From = 1.0,
            To = to,
            Duration = TimeSpan.FromMilliseconds(ms),
            BeginTime = TimeSpan.FromMilliseconds(beginMs),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        };
        element.BeginAnimation(UIElement.OpacityProperty, pulse);
    }

    public static void StopPulse(UIElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1.0;
    }

    /// <summary>
    /// Obracanie elementu w kółko (spinner). Element potrzebuje
    /// RenderTransformOrigin="0.5,0.5", żeby kręcił się wokół środka.
    /// </summary>
    public static void StartSpin(UIElement element, int msPerTurn = 950)
    {
        var rotation = new RotateTransform(0);
        element.RenderTransform = rotation;
        rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(msPerTurn))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }

    public static void StopSpin(UIElement element)
    {
        (element.RenderTransform as RotateTransform)?.BeginAnimation(RotateTransform.AngleProperty, null);
        element.RenderTransform = Transform.Identity;
    }

    /// <summary>Płynna zmiana przezroczystości; <paramref name="completed"/> po dojściu do celu.</summary>
    public static void FadeTo(UIElement element, double to, int ms, Action? completed = null)
    {
        DoubleAnimation fade = Double(to, ms);
        if (completed is not null) fade.Completed += (_, _) => completed();
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
