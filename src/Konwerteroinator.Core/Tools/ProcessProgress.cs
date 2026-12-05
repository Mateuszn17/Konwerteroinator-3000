namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Postęp pracującego programu, przekazywany do okna przez
/// <see cref="IProgress{T}"/>. Pola ffmpeg (Fps, Bitrate, Speed) są null
/// dla pozostałych narzędzi - okno pokazuje wtedy "---".
/// </summary>
public sealed record ProcessProgress
{
    /// <summary>Postęp 0-100.</summary>
    public double Percent { get; init; }

    /// <summary>Szacowany czas do końca (średnia z ostatnich 5 s); null, gdy jeszcze nieznany.</summary>
    public TimeSpan? Eta { get; init; }

    /// <summary>
    /// ETA dopiero się liczy - pierwsze sekundy operacji (<see cref="EtaEstimator.WarmUp"/>).
    /// Okno pokazuje wtedy animację zamiast "---", które znaczy "nieznane".
    /// </summary>
    public bool EtaPending { get; init; }

    /// <summary>Klatki na sekundę, np. "24.5" (tylko ffmpeg).</summary>
    public string? Fps { get; init; }

    /// <summary>Bitrate w formacie ffmpeg, np. "1037.4kbits/s" (tylko ffmpeg).</summary>
    public string? Bitrate { get; init; }

    /// <summary>Prędkość względem czasu rzeczywistego, np. "1.23x" (tylko ffmpeg).</summary>
    public string? Speed { get; init; }
}
