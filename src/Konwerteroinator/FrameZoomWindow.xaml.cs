using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Konwerteroinator;

/// <summary>
/// Duży podgląd klatek do dokładnego ustawiania cropa: oryginał i obraz po
/// przycięciu obok siebie, każdy na całą wysokość okna, z przewijaniem
/// w poziomie. Treść podaje główne okno (ShowFrame) - także przy każdej
/// zmianie cropa, więc podgląd odświeża się na bieżąco.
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

        Frames.Visibility = Visibility.Visible;
        TxtWaiting.Visibility = Visibility.Collapsed;
    }

    /// <summary>Brak aktualnej klatki (inny plik się wczytuje albo nic nie wybrano).</summary>
    public void ShowWaiting(string text)
    {
        Frames.Visibility = Visibility.Hidden;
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
