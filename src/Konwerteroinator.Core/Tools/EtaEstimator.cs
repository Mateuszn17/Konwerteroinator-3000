using System.Diagnostics;

namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Wygładzanie czasu do końca (ETA) jednej operacji narzędzia. Pojedyncze
/// oszacowania skaczą razem z chwilową prędkością (trudniejsza scena, dysk),
/// więc okno dostaje średnią z ostatnich <see cref="AveragingWindow"/>.
/// <para>
/// Uśredniane są przewidywane MOMENTY końca (chwila pomiaru + ETA), a nie same
/// ETA: ETA maleje z każdą sekundą, więc zwykła średnia z ostatnich 5 s byłaby
/// zawsze o ok. 2,5 s za duża. Średni moment końca minus "teraz" tego błędu nie ma.
/// </para>
/// <para>
/// Przez pierwsze <see cref="WarmUp"/> operacji oszacowanie jest zbyt
/// przypadkowe (rozruch kodera, mało danych) - wtedy <see cref="Update"/>
/// zwraca null, a <see cref="IsWarmingUp"/> mówi oknu, że ETA dopiero się liczy.
/// </para>
/// </summary>
public sealed class EtaEstimator
{
    /// <summary>Z ilu ostatnich sekund liczona jest średnia.</summary>
    public static readonly TimeSpan AveragingWindow = TimeSpan.FromSeconds(5);

    /// <summary>Jak długo od startu operacji ETA nie jest jeszcze pokazywane.</summary>
    public static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(5);

    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>(chwila pomiaru, przewidywany moment końca) - oba liczone od startu operacji.</summary>
    private readonly Queue<(TimeSpan At, TimeSpan Finish)> _samples = new();

    public bool IsWarmingUp => _clock.Elapsed < WarmUp;

    /// <summary>
    /// Dodaje surowe oszacowanie (null = w tej chwili brak) i zwraca uśrednione.
    /// Null w czasie rozruchu i dopóki nie było żadnego oszacowania.
    /// </summary>
    public TimeSpan? Update(TimeSpan? rawEta)
    {
        TimeSpan now = _clock.Elapsed;
        if (rawEta is TimeSpan eta) _samples.Enqueue((now, now + eta));

        // Ostatni pomiar zostaje nawet starszy niż okno - narzędzie, którego
        // postęp stoi kilka sekund w miejscu, nie gasi przez to ETA
        while (_samples.Count > 1 && now - _samples.Peek().At > AveragingWindow)
        {
            _samples.Dequeue();
        }

        if (IsWarmingUp || _samples.Count == 0) return null;

        double finish = _samples.Average(s => s.Finish.TotalSeconds);
        return TimeSpan.FromSeconds(Math.Max(0, finish - now.TotalSeconds));
    }
}
