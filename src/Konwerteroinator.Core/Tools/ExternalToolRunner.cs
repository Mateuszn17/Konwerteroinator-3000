using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Uruchamianie narzędzi z paskiem postępu w konsoli: mkvmerge, dovi_tool,
/// hdr10plus_tool. Postęp odczytywany jest z ich wyjścia tekstowego, a gdy
/// narzędzie go nie wypisuje - z liczby bajtów, które przeczytało z dysku.
/// </summary>
public static class ExternalToolRunner
{
    // Sekwencje ANSI (kolory i ruch kursora w paskach postępu dovi_tool)
    private static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[A-Za-z]");

    // Liczba z procentem, np. "Progress: 45%" (mkvmerge) albo "45 %"
    private static readonly Regex PercentPattern = new(@"(\d{1,3})\s*%");

    /// <summary>Co ile punktów procentowych postęp trafia do dziennika.</summary>
    private const int LogEveryPercent = 5;

    /// <summary>Po tylu znakach bez końca linii tekst jest przetwarzany mimo wszystko.</summary>
    private const int MaxLineLength = 4096;

    /// <summary>Co ile odczytywany jest licznik bajtów przeczytanych przez narzędzie.</summary>
    private static readonly TimeSpan ReadPollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Uruchamia narzędzie i czeka na zakończenie.
    /// </summary>
    /// <param name="log">
    /// Linie do dziennika: komunikaty narzędzia, postęp co 5% i końcówka
    /// wyjścia błędów. Same paski postępu nie trafiają tu linia po linii.
    /// IProgress, a nie zwykła funkcja: Progress&lt;string&gt; utworzony w oknie
    /// sam przekaże linie na wątek okna.
    /// </param>
    /// <param name="okExitCodes">
    /// Kody wyjścia uznawane za sukces; domyślnie tylko 0. mkvmerge zwraca 1
    /// przy ostrzeżeniach - wtedy podaje się [0, 1].
    /// </param>
    /// <param name="expectedReadBytes">
    /// Ile bajtów narzędzie przeczyta z dysku przez całą pracę; 0 = postęp tylko z wyjścia
    /// tekstowego. dovi_tool i hdr10plus_tool rysują pasek postępu wyłącznie w oknie konsoli -
    /// z przekierowanym wyjściem nie wypisują nic. Ich praca to odczyt pliku HEVC od początku
    /// do końca (wstrzykiwanie: dwa razy), więc postęp = przeczytane bajty / spodziewane.
    /// </param>
    /// <returns>Kod wyjścia narzędzia.</returns>
    /// <exception cref="ToolFailedException">Kod wyjścia spoza listy dozwolonych.</exception>
    /// <exception cref="OperationCanceledException">Przerwano przez <paramref name="ct"/>.</exception>
    public static async Task<int> RunAsync(string exePath, IEnumerable<string> args,
                                           IProgress<ProcessProgress>? progress = null,
                                           IProgress<string>? log = null,
                                           IReadOnlyCollection<int>? okExitCodes = null,
                                           CancellationToken ct = default,
                                           long expectedReadBytes = 0)
    {
        okExitCodes ??= [0];

        using Process process = await ProcessRunner.StartAsync(ProcessRunner.CreateStartInfo(exePath, args, null), ct)
                                                   .ConfigureAwait(false);
        using CancellationTokenRegistration onCancel = ct.Register(() => ProcessRunner.KillTree(process));

        // stderr w tle - nieczytany bufor mógłby zawiesić narzędzie w połowie pracy
        Task<string> stdErr = process.StandardError.ReadToEndAsync();

        var parser = new ProgressParser(progress, log);
        progress?.Report(new ProcessProgress { EtaPending = true });

        using var stopPolling = new CancellationTokenSource();
        Task polling = expectedReadBytes > 0
            ? PollReadProgressAsync(process, expectedReadBytes, parser, stopPolling.Token)
            : Task.CompletedTask;

        // Czytamy blokami znaków, a nie liniami: paski postępu odświeżają się
        // znakiem powrotu karetki (\r) bez nowej linii, więc ReadLine czekałby
        // na koniec całego etapu i nic nie pojawiałoby się na bieżąco.
        var buffer = new char[4096];
        var line = new StringBuilder();
        int read;
        while ((read = await process.StandardOutput.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            for (int i = 0; i < read; i++)
            {
                char ch = buffer[i];
                if (ch != '\r' && ch != '\n')
                {
                    line.Append(ch);
                    if (line.Length < MaxLineLength) continue;
                }
                if (line.Length == 0) continue;

                parser.Handle(line.ToString());
                line.Clear();
            }
        }
        if (line.Length > 0) parser.Handle(line.ToString());   // ostatnia linia bez entera

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await stopPolling.CancelAsync().ConfigureAwait(false);
        await polling.ConfigureAwait(false);
        string errors = await stdErr.ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        // Końcówka stderr do dziennika - tam narzędzia piszą przyczynę błędu
        foreach (string errLine in ProcessRunner.LastLines(Ansi.Replace(errors, ""), 8))
        {
            log?.Report(errLine);
        }

        if (!okExitCodes.Contains(process.ExitCode))
        {
            throw new ToolFailedException(string.Format(Strings.Error_ToolExitCode, Path.GetFileName(exePath), process.ExitCode),
                                          process.ExitCode, errors);
        }

        progress?.Report(new ProcessProgress { Percent = 100, Eta = TimeSpan.Zero });
        return process.ExitCode;
    }

    /// <summary>
    /// Postęp z licznika bajtów przeczytanych przez proces (<see cref="NativeProcess.ReadBytes"/>),
    /// co pół sekundy do końca pracy. Najwyżej 99% - 100% oznacza udane zakończenie narzędzia.
    /// </summary>
    private static async Task PollReadProgressAsync(Process process, long expectedBytes, ProgressParser parser,
                                                    CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(ReadPollInterval, stop).ConfigureAwait(false);
                if (NativeProcess.ReadBytes(process) is long read)
                {
                    parser.HandlePercent(Math.Min(99.0, read * 100.0 / expectedBytes));
                }
            }
        }
        catch (OperationCanceledException) { }   // narzędzie skończyło pracę
    }

    /// <summary>
    /// Rozpoznaje linie z postępem i liczy ETA. Osobna klasa, bo trzyma stan
    /// między liniami (ostatni procent, moment startu). Postęp z licznika odczytów
    /// przychodzi z innego wątku niż linie wyjścia, stąd blokada (lock = std::mutex
    /// z std::lock_guard na czas bloku).
    /// </summary>
    private sealed class ProgressParser(IProgress<ProcessProgress>? progress, IProgress<string>? log)
    {
        private readonly Lock _sync = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly EtaEstimator _etaEstimator = new();
        private double _lastPercent = -1;
        private int _lastLoggedPercent = -100;

        public void Handle(string rawLine)
        {
            string line = Ansi.Replace(rawLine, "").Trim();
            if (line.Length == 0) return;

            MatchCollection matches = PercentPattern.Matches(line);
            if (matches.Count > 0)
            {
                // Ostatnia liczba z '%' w linii - w paskach typu "[####] 45% (12/30)"
                int pct = int.Parse(matches[^1].Groups[1].Value, CultureInfo.InvariantCulture);
                if (pct is >= 0 and <= 100)
                {
                    HandlePercent(pct);
                    return;
                }
            }

            // Zwykły komunikat narzędzia
            log?.Report(line);
        }

        public void HandlePercent(double pct)
        {
            lock (_sync)
            {
                // Narzędzia nie podają własnego ETA - ekstrapolacja liniowa postępu,
                // uśredniona z ostatnich 5 s. Poniżej 3% wynik byłby zbyt przypadkowy.
                TimeSpan? rawEta = pct switch
                {
                    >= 100 => TimeSpan.Zero,
                    >= 3 => TimeSpan.FromSeconds(_clock.Elapsed.TotalSeconds * ((100.0 - pct) / pct)),
                    _ => null,
                };
                TimeSpan? eta = _etaEstimator.Update(rawEta);

                if (pct != _lastPercent)
                {
                    progress?.Report(new ProcessProgress { Percent = pct, Eta = eta, EtaPending = _etaEstimator.IsWarmingUp });

                    // Do dziennika co 5% - inaczej pasek zalałby go setkami linii
                    int whole = (int)pct;
                    if (whole - _lastLoggedPercent >= LogEveryPercent || whole == 100)
                    {
                        _lastLoggedPercent = whole;
                        log?.Report(string.Format(Strings.Log_Progress, whole));
                    }
                }
                _lastPercent = pct;
            }
        }
    }
}
