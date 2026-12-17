using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Localization;
using Path = System.Windows.Shapes.Path;

namespace Konwerteroinator;

/// <summary>Klatka z fragmentu filmu o jednym rozmiarze obrazu.</summary>
public sealed record SizeFrame(BitmapSource Frame, FrameSizeRange Range);

/// <summary>
/// Duży podgląd klatek do dokładnego ustawiania cropa: oryginał i obraz po
/// przycięciu obok siebie, każdy na całą wysokość okna, z przewijaniem
/// w poziomie. Treść podaje główne okno (ShowFrame) - także przy każdej
/// zmianie cropa, więc podgląd odświeża się na bieżąco. Drugi widok (ShowSizes)
/// porównuje klatki filmu, w którym rozmiar obrazu się zmienia.
/// </summary>
public partial class FrameZoomWindow : Window
{
    /// <summary>Przesunięcie na jedno "kliknięcie" kółka myszy albo strzałkę, w pikselach.</summary>
    private const double ScrollStep = 240;

    public FrameZoomWindow()
    {
        InitializeComponent();
        Ui.DarkTitleBar.Apply(this);

        // Maksymalizacja dopiero po utworzeniu okna w podanym położeniu (Left/Top
        // ustawia program) - wtedy obejmuje monitor programu. WindowState w XAML
        // zadziałałby wcześniej i zawsze wybierał monitor główny.
        SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// Pokazuje klatkę. Siatki mają rozmiar klatki w pikselach filmu, a Viewbox
    /// skaluje je do wysokości okna - kadr podaje się więc w pikselach filmu.
    /// </summary>
    /// <param name="kept">Obszar, który zostaje po przycięciu; null = cała klatka.</param>
    public void ShowFrame(BitmapSource frame, int width, int height, Rect? kept, string originalInfo, string croppedInfo)
    {
        FrameOriginal.Width = FrameCropped.Width = width;
        FrameOriginal.Height = FrameCropped.Height = height;
        ImgOriginal.Source = frame;
        ImgCropped.Source = frame;
        ImgCropped.Clip = kept is Rect rect ? new RectangleGeometry(rect) : null;

        TxtOriginalInfo.Text = originalInfo;
        TxtCroppedInfo.Text = croppedInfo;

        Sizes.Visibility = Visibility.Collapsed;
        Frames.Visibility = Visibility.Visible;
        TxtWaiting.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Klatki o różnych rozmiarach obok siebie, w jednej skali - od razu widać, który obraz jest mniejszy.
    /// Różowy obszar zostanie obcięty: kadr jest wycinany ze środka każdego rozmiaru.
    /// </summary>
    public void ShowSizes(IReadOnlyList<SizeFrame> frames, CropSize? crop)
    {
        Sizes.Children.Clear();
        Sizes.Columns = frames.Count switch { <= 3 => frames.Count, 4 => 2, _ => 3 };
        int maxWidth = frames.Max(f => f.Frame.PixelWidth), maxHeight = frames.Max(f => f.Frame.PixelHeight);
        foreach (SizeFrame frame in frames) Sizes.Children.Add(BuildSizeColumn(frame, crop, maxWidth, maxHeight));

        Frames.Visibility = Visibility.Collapsed;   // nie Hidden - ukryte klatki zostawiałyby pasek przewijania
        TxtWaiting.Visibility = Visibility.Collapsed;
        Sizes.Visibility = Visibility.Visible;
    }

    private static readonly Brush CutShade = Ui.Anim.ToBrush("#5AFF14DC"), FrameEdge = Ui.Anim.ToBrush("#3A3A3A");
    private static readonly Brush MainText = Ui.Anim.ToBrush("#EAEAEA"), InfoText = Ui.Anim.ToBrush("#A1A1AA"), WarnText = Ui.Anim.ToBrush("#F87171");

    private static DockPanel BuildSizeColumn(SizeFrame item, CropSize? crop, int maxWidth, int maxHeight)
    {
        int width = item.Frame.PixelWidth, height = item.Frame.PixelHeight;
        bool fits = crop is not CropSize c || (c.Width <= width && c.Height <= height);

        var picture = new Grid
        {
            Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var image = new Image { Source = item.Frame, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        picture.Children.Add(image);
        if (crop is CropSize wanted && fits)
        {
            (int x, int y) = wanted.CenteredIn(width, height);
            picture.Children.Add(new Path
            {
                Fill = CutShade,
                Data = new GeometryGroup   // EvenOdd: cała klatka z "dziurą" w miejscu kadru
                {
                    FillRule = FillRule.EvenOdd,
                    Children = { new RectangleGeometry(new Rect(0, 0, width, height)), new RectangleGeometry(new Rect(x, y, wanted.Width, wanted.Height)) },
                },
            });
        }
        double line = maxWidth / 640.0;   // ramka w pikselach filmu - czarne brzegi klatki zlewałyby się z tłem okna
        picture.Children.Add(new Border { BorderBrush = FrameEdge, BorderThickness = new Thickness(line), Margin = new Thickness(-line) });

        // Wspólny rozmiar pola = wspólna skala wszystkich klatek
        var field = new Grid { Width = maxWidth + 4 * line, Height = maxHeight + 4 * line, Children = { picture } };

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(Line($"{width} x {height}", MainText, 18, bold: true));
        header.Children.Add(Line(item.Range.TimeText, InfoText, 13, bold: false));
        if (crop is CropSize shown)
        {
            bool whole = shown.Width == width && shown.Height == height;
            header.Children.Add(fits ? Line(whole ? Strings.Zoom_SizeCropWhole : string.Format(Strings.Zoom_SizeCrop, shown.Width, shown.Height), InfoText, 13, bold: false)
                                     : Line(string.Format(Strings.Zoom_SizeCropTooBig, shown.Width, shown.Height), WarnText, 13, bold: true));
        }

        var column = new DockPanel { Margin = new Thickness(8, 4, 8, 4) };
        DockPanel.SetDock(header, Dock.Top);
        column.Children.Add(header);
        column.Children.Add(new Viewbox { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top, Child = field });
        return column;

        static TextBlock Line(string text, Brush brush, double size, bool bold) => new()
        {
            Text = text, Foreground = brush, FontSize = size, FontFamily = new FontFamily("Consolas"),
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
    }

    /// <summary>Brak aktualnej klatki (inny plik się wczytuje albo nic nie wybrano).</summary>
    public void ShowWaiting(string text)
    {
        Frames.Visibility = Visibility.Hidden;
        Sizes.Visibility = Visibility.Collapsed;
        TxtWaiting.Text = text;
        TxtWaiting.Visibility = Visibility.Visible;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // Fokus na przewijanej treści - strzałki działają od razu
        Scroller.Focus();
    }

    /// <summary>Kółko myszy przewija w poziomie (pionowego przewijania tu nie ma).</summary>
    private void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - e.Delta / 120.0 * ScrollStep);
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Left:
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - ScrollStep);
                break;
            case Key.Right:
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + ScrollStep);
                break;
            case Key.PageUp:
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - Scroller.ViewportWidth);
                break;
            case Key.PageDown:
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + Scroller.ViewportWidth);
                break;
            case Key.Home:
                Scroller.ScrollToLeftEnd();
                break;
            case Key.End:
                Scroller.ScrollToRightEnd();
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
