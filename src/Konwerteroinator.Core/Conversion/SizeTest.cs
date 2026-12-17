using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Core.Ffmpeg;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Conversion;

/// <summary>Zakres testu rozmiaru: ile miejsc filmu i jak długi fragment z każdego.</summary>
public sealed record SizeTestOptions(int Points, int FragmentSeconds)
{
    public const int MinPoints = 2, MaxPoints = 6;
    public const int MinSeconds = 20, MaxSeconds = 60;

    public static SizeTestOptions Default { get; } = new(Points: 3, FragmentSeconds: 20);
}

/// <summary>Fragment filmu do zakodowania, w sekundach od początku.</summary>
public readonly record struct SizeTestFragment(double Start, double Length)
{
    public double Center => Start + Length / 2;
}

/// <summary>Postęp testu: który fragment (od 1) i procent całego testu.</summary>
public sealed record SizeTestProgress(int Fragment, int FragmentCount, double Percent, TimeSpan? Eta);

/// <summary>
/// Wynik testu: co zmierzono w fragmentach. Rozmiar całego wideo liczy dopiero
/// <see cref="EstimateVideoBytes"/> - rozmiar wideo w źródle bywa znany później
/// (pomiar ścieżek w tle), a szacunek ma się wtedy sam poprawić.
/// </summary>
public sealed record SizeTestResult
{
    /// <summary>Długość filmu w sekundach.</summary>
    public required double DurationSeconds { get; init; }

    /// <summary>Zakodowane fragmenty.</summary>
    public required IReadOnlyList<SizeTestFragment> Fragments { get; init; }

    /// <summary>Rozmiar fragmentów po zakodowaniu.</summary>
    public required long EncodedBytes { get; init; }

    /// <summary>Rozmiar tych samych fragmentów w źródle; null = nie dało się odczytać.</summary>
    public long? SourceBytes { get; init; }

    /// <summary>Zakodowano cały film (krótki plik) - to pomiar, a nie szacunek.</summary>
    public bool IsWholeFilm => Fragments.Count == 1 && Fragments[0].Length >= DurationSeconds;

    /// <summary>
    /// Szacowany rozmiar wideo po konwersji. Fragmenty mówią, jaka część
    /// rozmiaru źródła zostaje po kodowaniu - ta sama proporcja jest
    /// przenoszona na całe wideo źródła. Trudna scena zajmuje dużo i przed,
    /// i po kodowaniu, więc proporcja zależy od wylosowanej sceny mniej niż
    /// sam rozmiar. Bez rozmiaru wideo w źródle: proporcja według czasu.
    /// </summary>
    /// <param name="sourceVideoBytes">Rozmiar całej ścieżki wideo w źródle; null = nieznany.</param>
    public long EstimateVideoBytes(long? sourceVideoBytes)
    {
        if (IsWholeFilm) return EncodedBytes;

        if (sourceVideoBytes is long whole and > 0 && SourceBytes is long sample and > 0)
        {
            return (long)((double)EncodedBytes / sample * whole);
        }
        return (long)(EncodedBytes / Fragments.Sum(f => f.Length) * DurationSeconds);
    }
}

/// <summary>
/// Test rozmiaru: szybkie kodowanie kilku fragmentów filmu ustawieniami
/// z okna i oszacowanie rozmiaru całego wideo, zanim ruszy wielogodzinna
/// konwersja. ffmpeg koduje "donikąd" (-f null) i podaje tylko liczbę
/// bajtów, więc na dysku nie powstaje żaden plik.
/// </summary>
public static class SizeTest
{
    // "[out#0/null @ 0000...]   Output stream #0:0 (video): 200 frames encoded; 200 packets muxed (13807858 bytes);"
    private static readonly Regex OutputStreamStats =
        new(@"Output stream #\d+:\d+ \(video\):.*? (\d+) packets muxed \((\d+) bytes\)");

    /// <summary>
    /// Fragmenty rozłożone równo wewnątrz filmu: n punktów dzieli go na n + 1
    /// równych części (3 punkty = 1/4, 1/2 i 3/4), a punkt jest środkiem
    /// fragmentu. Początek i koniec filmu zostają poza pomiarem - napisy
    /// kodują się wyjątkowo łatwo i zaniżałyby wynik. Gdy film jest tak krótki,
    /// że fragmenty zachodziłyby na siebie, jednym fragmentem jest cały film.
    /// </summary>
    public static IReadOnlyList<SizeTestFragment> PlanFragments(double durationSeconds, SizeTestOptions options)
    {
        double spacing = durationSeconds / (options.Points + 1);
        if (spacing < options.FragmentSeconds) return [new SizeTestFragment(0, durationSeconds)];

        return [.. Enumerable.Range(1, options.Points)
                             .Select(k => new SizeTestFragment(k * spacing - options.FragmentSeconds / 2.0, options.FragmentSeconds))];
    }

    /// <summary>
    /// Koduje fragmenty filmu i zwraca ich rozmiar przed i po kodowaniu.
    /// </summary>
    /// <param name="plan">Plan kodowania w trybie Jakość - ten sam, którego użyłaby konwersja.</param>
    /// <param name="fragments">Wynik <see cref="PlanFragments"/>.</param>
    /// <exception cref="ToolFailedException">ffmpeg zakończył się błędem.</exception>
    /// <exception cref="InvalidDataException">ffmpeg nie zakodował ani jednej klatki.</exception>
    /// <exception cref="OperationCanceledException">Przerwano przez <paramref name="ct"/>.</exception>
    public static async Task<SizeTestResult> RunAsync(string ffmpegPath, VideoFile file, EncodePlan plan, double durationSeconds,
                                                      IReadOnlyList<SizeTestFragment> fragments,
                                                      IProgress<SizeTestProgress>? progress = null,
                                                      CancellationToken ct = default)
    {
        string[] inputFlags = VideoLibrary.IsAnnexB(file) ? ["-fflags", "+genpts"] : [];
        var overallEta = new OverallEta();
        long encoded = 0;
        long? source = 0;

        for (int i = 0; i < fragments.Count; i++)
        {
            SizeTestFragment fragment = fragments[i];
            int number = i + 1;
            progress?.Report(new SizeTestProgress(number, fragments.Count, 100.0 * i / fragments.Count, overallEta.Last));

            string[] input =
            [
                .. inputFlags,
                "-ss", InvariantNumber.Format(Math.Round(fragment.Start, 3)),
                "-t", InvariantNumber.Format(Math.Round(fragment.Length, 3)),
                "-i", file.Path,
            ];
            source += await MeasureSourceAsync(ffmpegPath, input, fragment.Length, ct).ConfigureAwait(false);

            // Postęp fragmentu przeliczony na postęp całego testu
            int done = i;
            var fragmentProgress = new ActionProgress<ProcessProgress>(p =>
            {
                double percent = (100.0 * done + p.Percent) / fragments.Count;
                progress?.Report(new SizeTestProgress(number, fragments.Count, percent, overallEta.Update(percent)));
            });

            // -v verbose: rozmiar wyjścia ffmpeg wypisuje dopiero na tym poziomie.
            // ProcessControl: ffmpeg zamknie się razem z programem, także przy nagłym zamknięciu
            string log;
            try
            {
                log = await FfmpegRunner.RunAsync(
                    ffmpegPath, [.. input, "-vf", plan.VideoFilter, "-v", "verbose", .. plan.EncoderArgs(), "-an", "-sn", "-f", "null", "-"],
                    fragment.Length, fragmentProgress, ct, background: true, control: new ProcessControl()).ConfigureAwait(false);
            }
            catch (ToolFailedException ex) when (plan.Settings.UseGpu && NvencProbe.TranscodeFailureHints(ex.StdErr) is { Count: > 0 } hints)
            {
                // Typowy błąd NVENC: zamiast surowego komunikatu ffmpeg - co z tym zrobić
                throw new ToolFailedException(string.Join(" ", hints.Select(h => h.Trim())), ex.ExitCode, ex.StdErr, ex);
            }

            encoded += ParseEncodedBytes(log)
                ?? throw new InvalidDataException(string.Format(Strings.SizeTest_NoFrames, DisplayFormat.Duration(TimeSpan.FromSeconds(fragment.Center))));
        }

        return new SizeTestResult
        {
            DurationSeconds = durationSeconds,
            Fragments = fragments,
            EncodedBytes = encoded,
            SourceBytes = source > 0 ? source : null,
        };
    }

    /// <summary>
    /// Rozmiar fragmentu w źródle: suma pakietów wideo z listy ffmpeg (bez
    /// dekodowania, ułamek sekundy). Odczyt zaczyna się od poprzedniej klatki
    /// kluczowej - czasy są liczone od początku fragmentu, więc klatki sprzed
    /// niego mają czas ujemny i odpadają. Null, gdy listy nie da się odczytać
    /// (np. AVI bez czasów klatek) - test użyje wtedy proporcji według czasu.
    /// </summary>
    private static async Task<long?> MeasureSourceAsync(string ffmpegPath, string[] input, double lengthSeconds, CancellationToken ct)
    {
        ProcessResult result = await ProcessRunner.CaptureAsync(
            ffmpegPath, ["-hide_banner", "-nostdin", "-v", "error", .. input, "-map", "0:v:0", "-c", "copy", "-f", "framecrc", "-"],
            ct, background: true).ConfigureAwait(false);
        if (result.ExitCode != 0) return null;

        try
        {
            return FrameCrc.Parse(result.StdOut.Split('\n'))
                           .Where(p => !p.IsDiscarded && p.TimeMs >= 0 && p.TimeMs < lengthSeconds * 1000)
                           .Sum(p => p.Size);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Rozmiar zakodowanego wideo z dziennika ffmpeg; null, gdy nic nie powstało.</summary>
    internal static long? ParseEncodedBytes(string ffmpegLog)
    {
        Match m = OutputStreamStats.Match(ffmpegLog);
        if (!m.Success) return null;

        long bytes = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return bytes > 0 ? bytes : null;
    }

    /// <summary>Czas do końca całego testu z dotychczasowego tempa, wygładzany jak w konwersji.</summary>
    private sealed class OverallEta
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly EtaEstimator _estimator = new();

        public TimeSpan? Last { get; private set; }

        public TimeSpan? Update(double percent)
        {
            TimeSpan? raw = percent > 0 ? _clock.Elapsed * ((100 - percent) / percent) : null;
            return Last = _estimator.Update(raw);
        }
    }
}
