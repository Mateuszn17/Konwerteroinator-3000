using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Konwerteroinator.Ui;

/// <summary>
/// Nakładka wczytywania nad fragmentem okna (podgląd w KADRZE, lista
/// w KONTENERZE). Wyświetla się z opóźnieniem <see cref="ShowDelayMs"/> -
/// operacja, która skończy się szybciej, nie powoduje mignięcia - i znika
/// płynnie. Kolejne Show przy widocznej nakładce zmienia tylko opis.
/// <para>
/// UserControl to własna kontrolka złożona z innych (jak klasa w C++
/// składająca kilka obiektów): wygląd w LoadingOverlay.xaml, zachowanie tutaj.
/// </para>
/// </summary>
public partial class LoadingOverlay : UserControl
{
    private const int ShowDelayMs = 150;
    private const int FadeMs = 180;

    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(ShowDelayMs) };

    /// <summary>Nakładka ma być widoczna (także w trakcie opóźnienia przed pokazaniem).</summary>
    public bool IsActive { get; private set; }

    public LoadingOverlay()
    {
        InitializeComponent();
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            if (IsActive) Appear();
        };
    }

    /// <param name="text">
    /// Co się dzieje, np. "Pobieram klatkę podglądu...". Bez nazwy pliku -
    /// użytkownik wie, który plik wybrał, a długa nazwa rozpychałaby nakładkę.
    /// </param>
    public void Show(string text)
    {
        TxtText.Text = text;

        bool wasActive = IsActive;
        IsActive = true;
        if (Visibility == Visibility.Visible)
        {
            // Widoczna albo właśnie znikała - wraca do pełnej widoczności
            if (!wasActive) Anim.FadeTo(this, 1.0, FadeMs);
        }
        else if (!_delay.IsEnabled)
        {
            _delay.Start();
        }
    }

    public void Hide()
    {
        if (!IsActive) return;
        IsActive = false;
        _delay.Stop();
        if (Visibility != Visibility.Visible) return;

        Anim.FadeTo(this, 0.0, FadeMs, () =>
        {
            if (IsActive) return;   // w międzyczasie ponowne Show
            Visibility = Visibility.Collapsed;
            Anim.StopSpin(Spinner);
        });
    }

    private void Appear()
    {
        Visibility = Visibility.Visible;
        Anim.StartSpin(Spinner);
        Anim.FadeTo(this, 1.0, FadeMs);
    }
}
