using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Konwerteroinator.Ui;

/// <summary>
/// Pierścień z procentem w środku. Do 100% wypełnia się jasnym łukiem, a powyżej
/// cały staje się czerwony i nadwyżka rysuje się drugim, jaśniejszym okrążeniem.
/// </summary>
public sealed class RingGauge : FrameworkElement
{
    private const double Thickness = 9;

    private static readonly Pen Track = Round("#1E1E1E");
    private static readonly Pen Normal = Round("#EAEAEA");
    private static readonly Pen Over = Round("#8F2A2C");
    private static readonly Pen Excess = Round("#EF4444");

    /// <summary>
    /// Pokazywany procent. DependencyProperty = właściwość, którą WPF umie animować;
    /// AffectsRender każe narysować kontrolkę od nowa przy każdej zmianie.
    /// </summary>
    private static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private double Percent => (double)GetValue(PercentProperty);

    /// <summary>Płynne przejście do nowej wartości; null = pusty pierścień.</summary>
    public void AnimateTo(double? percent) => BeginAnimation(PercentProperty, new DoubleAnimation
    {
        To = Math.Clamp(percent ?? 0, 0, 200),   // dwa pełne okrążenia wystarczą - dokładną liczbę podaje tekst
        Duration = TimeSpan.FromMilliseconds(450),
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
    });

    protected override void OnRender(DrawingContext dc)
    {
        double radius = (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2;
        if (radius <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);

        bool over = Percent > 100;
        dc.DrawEllipse(null, over ? Over : Track, center, radius, radius);
        double part = over ? Percent - 100 : Percent;
        if (part >= 99.9) dc.DrawEllipse(null, over ? Excess : Normal, center, radius, radius);
        else if (part > 0.1) dc.DrawGeometry(null, over ? Excess : Normal, Arc(center, radius, part / 100));
    }

    /// <summary>Łuk od godziny dwunastej, zgodnie z ruchem wskazówek zegara.</summary>
    private static StreamGeometry Arc(Point center, double radius, double fraction)
    {
        double angle = fraction * 2 * Math.PI;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(new Point(center.X, center.Y - radius), isFilled: false, isClosed: false);
            path.ArcTo(new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle)),
                       new Size(radius, radius), 0, isLargeArc: fraction > 0.5, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Pen Round(string color)
    {
        var pen = new Pen(Anim.ToBrush(color), Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }
}
