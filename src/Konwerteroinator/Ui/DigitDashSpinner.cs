using System.Windows.Controls;
using System.Windows.Threading;

namespace Konwerteroinator.Ui;

/// <summary>
/// Animacja "jeszcze liczę" w polu z cyframi: kreska przeskakuje tam i z powrotem
/// po polach cyfr wzoru, a separatory stoją w miejscu, np. dla "00:00:00":
/// "-  :  :  " → " - :  :  " → ... → "  :  : -" → z powrotem. Pole używa Consolas
/// (znaki równej szerokości), więc tekst nie drga przy przeskakiwaniu.
/// </summary>
internal sealed class DigitDashSpinner
{
    private readonly TextBlock _target;
    private readonly char[] _blank;
    private readonly int[] _digitPositions;
    private readonly DispatcherTimer _timer;

    private int _step;
    private long _stopAtMs;
    private string _textAfterLimit = "";

    /// <param name="pattern">Wzór pola - każda cyfra to miejsce dla kreski, reszta zostaje bez zmian.</param>
    /// <param name="stepMs">Co ile kreska przeskakuje o jedno pole.</param>
    public DigitDashSpinner(TextBlock target, string pattern = "00:00:00", int stepMs = 130)
    {
        _target = target;
        _blank = pattern.Select(c => char.IsDigit(c) ? ' ' : c).ToArray();
        _digitPositions = Enumerable.Range(0, pattern.Length).Where(i => char.IsDigit(pattern[i])).ToArray();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(stepMs) };
        _timer.Tick += (_, _) => Tick();
    }

    public bool IsRunning => _timer.IsEnabled;

    /// <summary>
    /// Animacja od pierwszego pola. Po <paramref name="limit"/> zatrzymuje się sama
    /// i zostawia <paramref name="textAfterLimit"/> - na wypadek, gdyby nikt jej nie zatrzymał.
    /// </summary>
    public void Start(TimeSpan limit, string textAfterLimit)
    {
        _step = 0;
        _stopAtMs = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        _textAfterLimit = textAfterLimit;
        ShowFrame();
        _timer.Start();
    }

    /// <summary>Zatrzymuje animację; tekst pola ustawia potem wywołujący.</summary>
    public void Stop() => _timer.Stop();

    private void Tick()
    {
        if (Environment.TickCount64 >= _stopAtMs)
        {
            Stop();
            _target.Text = _textAfterLimit;
            return;
        }
        _step++;
        ShowFrame();
    }

    /// <summary>
    /// Ruch wahadłowy: przy 6 polach kolejne kroki to pola 0,1,2,3,4,5,4,3,2,1, 0,1...
    /// (cykl 2n-2 kroków, skrajne pola tylko raz na przebieg).
    /// </summary>
    private void ShowFrame()
    {
        int n = _digitPositions.Length;
        if (n == 0) return;

        int cycle = Math.Max(1, 2 * n - 2);
        int phase = _step % cycle;
        int field = phase < n ? phase : cycle - phase;

        var frame = (char[])_blank.Clone();
        frame[_digitPositions[field]] = '-';
        _target.Text = new string(frame);
    }
}
