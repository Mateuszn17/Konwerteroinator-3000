using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Uruchamianie ffmpeg z odczytem postępu na żywo.
/// ffmpeg wywołany z "-progress pipe:1" wypisuje na standardowe wyjście
/// bloki linii klucz=wartość (out_time_ms, fps, bitrate, speed...),
/// zakończone linią "progress=continue" albo "progress=end".
/// </summary>
public static class FfmpegRunner
{
    private static readonly Regex OutTime = new(@"^out_time_ms=(\d+)");
    private static readonly Regex Fps = new(@"^fps=\s*([\d\.]+)");
    private static readonly Regex Bitrate = new(@"^bitrate=\s*(.+)$");
    private static readonly Regex Speed = new(@"^speed=\s*(.+)$");

    /// <summary>Szerokość okna, z którego liczona jest prędkość do ETA.</summary>
    private static readonly TimeSpan EtaWindow = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Uruchamia ffmpeg i czeka na zakończenie, raportując postęp.
    /// </summary>
    /// <param name="args">Argumenty bez -progress / -nostats / -y (dodawane tutaj).</param>
    /// <param name="durationSeconds">Długość materiału do liczenia % i ETA; 0 = nieznana.</param>
    /// <param name="workingDirectory">
    /// Folder roboczy procesu. Ważny przy 2-pass x265: plik statystyk jest
    /// podawany nazwą względną i powstaje właśnie tutaj.
    /// </param>
    /// <param name="background">Praca w tle dla okna (np. pomiar rozmiarów) - niższy priorytet procesu.</param>
    /// <param name="control">Wstrzymanie i priorytet procesu w trakcie pracy; null = bez sterowania.</param>
    /// <returns>
    /// Wyjście błędów ffmpeg (stderr) - dziennik, z którego można odczytać
    /// np. statystyki ścieżek (<see cref="Container.StreamSizeMeter"/>).
    /// </returns>
    /// <exception cref="ToolFailedException">ffmpeg zakończył się błędem.</exception>
    /// <exception cref="OperationCanceledException">Przerwano przez <paramref name="ct"/>.</exception>
    public static async Task<string> RunAsync(string ffmpegPath, IEnumerable<string> args, double durationSeconds,
                                      IProgress<ProcessProgress>? progress = null,
                                      CancellationToken ct = default,
                                      string? workingDirectory = null,
                                      bool background = false,
                                      ProcessControl? control = null)
    {
        string[] fullArgs = ["-hide_banner", "-nostats", "-progress", "pipe:1", "-y", .. args];

        using Process process = await ProcessRunner.StartAsync(ProcessRunner.CreateStartInfo(ffmpegPath, fullArgs, workingDirectory), ct)
                                                   .ConfigureAwait(false);
        if (background) ProcessRunner.LowerPriority(process);   // praca w tle dla okna, nie konwersja

        // using z null nic nie robi; odpięcie następuje przed zwolnieniem procesu
        // (obiekty z bloków using są zwalniane w odwrotnej kolejności - jak destruktory w C++)
        using IDisposable? attachment = control?.Attach(process);

        // Wstrzymany proces po zabiciu nie kończy się, dopóki jego wątki stoją -
        // potok wyjścia zostałby otwarty, a odczyt poniżej czekałby w nieskończoność
        using CancellationTokenRegistration onCancel = ct.Register(() =>
        {
            control?.Resume();
            ProcessRunner.KillTree(process);
        });

        // stderr czytany w tle: przy -v error jest prawie pusty, ale gdyby
        // ffmpeg zaczął sypać ostrzeżeniami, nieczytany bufor by go zablokował.
        // FfmpegRunner nie zmienia poziomu komunikatów - decyduje o nim wywołujący.
        Task<string> stdErr = process.StandardError.ReadToEndAsync();

        // Bez długości materiału ETA nie da się policzyć - okno pokaże od razu "---"
        bool etaExpected = durationSeconds > 0;
        var state = new ProcessProgress { EtaPending = etaExpected };
        progress?.Report(state);

        // Okno przesuwne: (moment pomiaru, sekunda materiału). ETA z prędkości
        // z ostatnich 10 s jest stabilniejsze niż z całego dotychczasowego czasu,
        // a do okna trafia jeszcze średnia takich oszacowań z ostatnich 5 s.
        var window = new Queue<(TimeSpan At, double Seconds)>();
        var clock = Stopwatch.StartNew();
        var etaEstimator = new EtaEstimator();

        string? line;
        while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            Match m;
            if ((m = OutTime.Match(line)).Success)
            {
                // Mimo nazwy out_time_ms to MIKROsekundy (znane dziwactwo ffmpeg)
                double seconds = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 1_000_000.0;
                state = state with { Percent = PercentOf(seconds, durationSeconds) };

                TimeSpan now = clock.Elapsed;
                window.Enqueue((now, seconds));
                while (window.Count > 1 && now - window.Peek().At > EtaWindow)
                {
                    window.Dequeue();
                }

                TimeSpan? eta = etaEstimator.Update(EstimateEta(window, seconds, durationSeconds));
                state = state with { Eta = eta, EtaPending = etaExpected && etaEstimator.IsWarmingUp };
            }
            else if ((m = Fps.Match(line)).Success) state = state with { Fps = m.Groups[1].Value };
            else if ((m = Bitrate.Match(line)).Success) state = state with { Bitrate = m.Groups[1].Value.Trim() };
            else if ((m = Speed.Match(line)).Success) state = state with { Speed = m.Groups[1].Value.Trim() };
            else if (line.StartsWith("progress=", StringComparison.Ordinal))
            {
                // Koniec bloku - jeden raport zamiast kilkunastu na każdą linię
                progress?.Report(state);
            }
        }

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        string errors = await stdErr.ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
        {
            string tail = string.Join(" | ", ProcessRunner.LastLines(errors, 6));
            throw new ToolFailedException(FfmpegMessages.Explain(errors) ?? string.Format(Strings.Error_FfmpegFailed, process.ExitCode, tail),
                                          process.ExitCode, errors);
        }

        progress?.Report(state with { Percent = 100, Eta = TimeSpan.Zero, EtaPending = false });
        return errors;
    }

    private static double PercentOf(double seconds, double durationSeconds) =>
        durationSeconds > 0 ? Math.Min(100.0, seconds / durationSeconds * 100.0) : 0;

    /// <summary>Czas do końca z prędkości w oknie; null, gdy danych jest za mało.</summary>
    private static TimeSpan? EstimateEta(Queue<(TimeSpan At, double Seconds)> window, double seconds, double durationSeconds)
    {
        if (window.Count < 2 || durationSeconds <= 0) return null;

        (TimeSpan firstAt, double firstSec) = window.Peek();
        (TimeSpan lastAt, double lastSec) = window.Last();

        double dt = (lastAt - firstAt).TotalSeconds;   // ile czasu minęło
        double ds = lastSec - firstSec;                // ile materiału przybyło
        if (dt <= 0.5 || ds <= 0) return null;

        double rate = ds / dt;                         // sekundy materiału na sekundę
        double remaining = Math.Max(0, durationSeconds - seconds) / rate;
        return TimeSpan.FromSeconds(remaining);
    }
}
