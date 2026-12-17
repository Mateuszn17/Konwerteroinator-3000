using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Przesunięcie, z jakim mkvmerge przenosi ścieżki źródła do wyniku: czas w wyniku =
/// czas w źródle + <see cref="ShiftMs"/>. Nowy obraz (FINAL.hevc) stawiany jest z tym
/// samym przesunięciem - wtedy obraz i dźwięk są zgrane tak jak w źródle.
/// <para>
/// mkvmerge nie zawsze przesuwa wszystkie ścieżki pliku jednakowo: TS przesuwa o najwcześniejszy
/// czas w całym pliku, a MP4 z listą edycji (klatki i dźwięk przed początkiem filmu) kładzie
/// każdą ścieżkę od zera osobno, a pakiety dźwięku z ujemnym czasem odrzuca. Dlatego wzorcem jest
/// ścieżka dźwięku, która trafi do wyniku: kilka jej pierwszych pakietów po próbnym muxie jest
/// odnajdywanych w źródle po rozmiarze i sumie kontrolnej (ciąg pakietów, nie jeden - pakiety ciszy
/// bywają identyczne). Bez dźwięku ze źródła wzorcem jest oryginalny obraz.
/// </para>
/// </summary>
/// <param name="ShiftMs">Przesunięcie ścieżek źródła w wyniku, w ms.</param>
/// <param name="AudioPackets">
/// Ciąg początkowych pakietów dźwięku wzorcowego tak, jak stoją w wyniku (próbny mux); pusta lista = wzorcem
/// jest obraz. Kontrola po muxie sprawdza, czy w prawdziwym wyniku stoją w tym samym miejscu.
/// </param>
/// <param name="AudioTrackId">Numer mkvmerge ścieżki dźwięku wzorcowego; null = wzorcem jest obraz.</param>
/// <param name="VideoStartMs">Gdzie mkvmerge sam kładzie pierwszy pakiet oryginalnego obrazu (oś czasu wyniku).</param>
/// <param name="AudioNotMatched">Ścieżka dźwięku była, ale jej pakietów nie udało się jednoznacznie odnaleźć w źródle.</param>
public sealed record MuxAnchor(double ShiftMs, IReadOnlyList<FrameCrcPacket> AudioPackets, int? AudioTrackId,
                               double VideoStartMs, bool AudioNotMatched)
{
    /// <summary>Ile pierwszych pakietów dźwięku musi się zgadzać po kolei.</summary>
    private const int MatchLength = 8;

    /// <summary>
    /// Ile pierwszych pakietów każdej ścieżki dźwięku jest przeszukiwanych. Z zapasem na film przycięty
    /// bez kodowania: przed jego początkiem zostaje dźwięk od ostatniej klatki kluczowej (nawet kilka
    /// sekund), a próbny mux zaczyna się dopiero za nim.
    /// </summary>
    private const int AudioPacketsSearched = 1024;

    /// <summary>Ile pierwszych pakietów obrazu wystarcza, żeby znaleźć najwcześniejszy (klatki B).</summary>
    private const int VideoPacketsSearched = 64;

    /// <summary>
    /// Próbny mux pierwszych klatek źródła (do najbliższej klatki kluczowej, sekunda-dwie
    /// także dla dużych plików) i porównanie położenia ścieżek ze źródłem.
    /// </summary>
    /// <param name="audioTrackId">Ścieżka dźwięku ze źródła, która trafi do wyniku; null = bez dźwięku.</param>
    /// <param name="sourceFirstVideoPacketMs">Najwcześniejszy pakiet obrazu źródła (<see cref="VideoTimestamps.FirstPacketMs"/>).</param>
    /// <param name="inputFlags">Opcje wejścia ffmpeg takie jak przy liście klatek źródła (np. +genpts dla TS).</param>
    /// <param name="probePath">Plik tymczasowy; usuwany po odczycie.</param>
    /// <param name="audioCutMs">
    /// Dźwięk sprzed tego czasu (oś źródła) nie trafi do wyniku - do kontroli po muxie wybierane są
    /// pakiety stojące za nim; null = dźwięk zostaje cały.
    /// </param>
    /// <exception cref="ToolFailedException">mkvmerge zakończył się błędem.</exception>
    /// <exception cref="InvalidDataException">W pliku próbnym nie ma klatek obrazu.</exception>
    public static async Task<MuxAnchor> MeasureAsync(string mkvMergePath, string ffmpegPath, string sourcePath,
                                                     int? audioTrackId, double sourceFirstVideoPacketMs,
                                                     IReadOnlyList<string> inputFlags, string probePath, double? audioCutMs = null,
                                                     CancellationToken ct = default)
    {
        try
        {
            string[] audio = audioTrackId is int id ? ["--audio-tracks", id.ToString(System.Globalization.CultureInfo.InvariantCulture)]
                                                    : ["--no-audio"];
            ProcessResult mux = await ProcessRunner.CaptureAsync(mkvMergePath,
                ["--output-charset", "UTF-8", "--output", probePath, .. audio,
                 "--no-subtitles", "--no-buttons", "--no-chapters", "--no-attachments",
                 "--no-global-tags", "--no-track-tags", "--split", "parts-frames:1-60", sourcePath],
                ct).ConfigureAwait(false);

            // mkvmerge: 0 = OK, 1 = ostrzeżenia, 2 = błąd
            if (mux.ExitCode is not (0 or 1) || !File.Exists(probePath))
            {
                string tail = string.Join(" | ", ProcessRunner.LastLines(mux.StdOut + "\n" + mux.StdErr, 4));
                throw new ToolFailedException(string.Format(Strings.Error_VideoStartProbe, tail), mux.ExitCode, mux.StdErr);
            }

            // Plik próbny: strumień 0 = obraz, 1 = dźwięk (jeśli był)
            List<FrameCrcPacket> probe = await ListAsync(ffmpegPath,
                ["-copyts", "-i", probePath, "-map", "0:v:0", "-map", "0:a?", "-c", "copy"], ct).ConfigureAwait(false);
            List<FrameCrcPacket> probeVideo = [.. probe.Where(p => p.Stream == 0)];
            if (probeVideo.Count == 0)
            {
                throw new InvalidDataException(string.Format(Strings.Error_VideoStartProbe, "-"));
            }
            double videoStartMs = probeVideo.Min(p => p.TimeMs);

            List<FrameCrcPacket> probeAudio = [.. probe.Where(p => p.Stream == 1)];
            if (probeAudio.Count > 0)
            {
                // Pierwsze pakiety wszystkich ścieżek dźwięku źródła - gdzie w nich zaczyna się dźwięk wyniku
                List<FrameCrcPacket> sourceAudio = await ListAsync(ffmpegPath,
                    [.. inputFlags, "-copyts", "-i", sourcePath, "-map", "0:a", "-c", "copy",
                     "-frames:a", AudioPacketsSearched.ToString(System.Globalization.CultureInfo.InvariantCulture)], ct)
                    .ConfigureAwait(false);

                // Pierwszy ciąg pakietów, który da się odnaleźć. Nie musi stać na samym początku: w MP4 przyciętym
                // bez kodowania mkvmerge zostawia też dźwięk sprzed listy edycji, a ffmpeg wymienia go tylko w części.
                for (int start = 0; start == 0 || start + MatchLength <= probeAudio.Count; start++)
                {
                    List<FrameCrcPacket> wanted = [.. probeAudio.Skip(start).Take(MatchLength)];
                    List<(int Stream, double Shift)> found = [.. FindShifts(wanted, sourceAudio)];

                    // Kilka trafień (np. identyczne ścieżki) jest w porządku, o ile dają to samo przesunięcie
                    if (found.Count > 0 && found.All(f => Math.Abs(f.Shift - found[0].Shift) < 1e-6))
                    {
                        (int stream, double shift) = found[0];
                        if (audioCutMs is double cut)
                        {
                            wanted = [.. sourceAudio.Where(p => p.Stream == stream && p.TimeMs >= cut).Take(MatchLength)
                                                    .Select(p => p with { TimeMs = p.TimeMs + shift })];
                        }
                        return new MuxAnchor(shift, wanted, audioTrackId, videoStartMs, false);
                    }
                }
            }

            // Wzorzec: oryginalny obraz (mkvmerge kładzie też klatki sprzed listy edycji)
            return new MuxAnchor(videoStartMs - sourceFirstVideoPacketMs, [], null, videoStartMs, probeAudio.Count > 0);
        }
        finally
        {
            try
            {
                File.Delete(probePath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Czy obraz zaczyna się klatkami sprzed początku filmu (lista edycji MP4) - zostają po
    /// przycięciu pliku bez kodowania, a odtwarzacz ma je pominąć. Wystarcza pierwszy pakiet:
    /// to klatka kluczowa, od której zależą następne.
    /// </summary>
    public static async Task<bool> HasHiddenStartAsync(string ffmpegPath, string path, IReadOnlyList<string> inputFlags,
                                                       CancellationToken ct = default)
    {
        List<FrameCrcPacket> packets = await ListAsync(ffmpegPath,
            [.. inputFlags, "-copyts", "-i", path, "-map", "0:v:0", "-c", "copy", "-frames:v", "1"], ct).ConfigureAwait(false);
        return packets.Count > 0 && packets[0].IsDiscarded;
    }

    /// <summary>
    /// Czas najwcześniejszego pakietu obrazu w ms, bez czytania całego pliku (klatki B
    /// stoją w pliku przed wcześniejszymi od siebie, więc sprawdzanych jest kilkadziesiąt pierwszych).
    /// </summary>
    /// <exception cref="InvalidDataException">Plik bez klatek obrazu.</exception>
    public static async Task<double> FirstVideoPacketMsAsync(string ffmpegPath, string path, IReadOnlyList<string> inputFlags,
                                                             CancellationToken ct = default)
    {
        List<FrameCrcPacket> packets = await ListAsync(ffmpegPath,
            [.. inputFlags, "-copyts", "-i", path, "-map", "0:v:0", "-c", "copy",
             "-frames:v", VideoPacketsSearched.ToString(System.Globalization.CultureInfo.InvariantCulture)], ct).ConfigureAwait(false);
        return packets.Count > 0
            ? packets.Min(p => p.TimeMs)
            : throw new InvalidDataException(string.Format(Strings.Error_VideoStartProbe, "-"));
    }

    /// <summary>
    /// Gdzie w pliku wynikowym stoi dźwięk wzorcowy: różnica czasu względem próbnego muxu
    /// (0 = dokładnie tam, gdzie wyznaczono). null = takiego ciągu pakietów w wyniku nie ma.
    /// </summary>
    public async Task<double?> MeasureOutputDifferenceAsync(string ffmpegPath, string outputPath, CancellationToken ct = default)
    {
        List<FrameCrcPacket> output = await ListAsync(ffmpegPath,
            ["-copyts", "-i", outputPath, "-map", "0:a?", "-c", "copy",
             "-frames:a", AudioPacketsSearched.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            ct).ConfigureAwait(false);

        // Te same pakiety na początku ścieżki wyniku: różnica = czas w wyniku - czas w próbnym muxie.
        // Ciąg nie musi zaczynać ścieżki: próbny mux (--split) odrzuca pakiety sprzed zera, pełny je zostawia.
        List<double> differences = [.. FindShifts(AudioPackets, output).Select(found => -found.Shift)];
        return differences.Count > 0 ? differences.MinBy(Math.Abs) : null;
    }

    /// <summary>
    /// Wszystkie miejsca, w których ciąg <paramref name="wanted"/> występuje w kolejnych pakietach
    /// jednego strumienia z <paramref name="packets"/>; zwraca strumień i przesunięcie czasu (wanted − znaleziony).
    /// </summary>
    private static IEnumerable<(int Stream, double Shift)> FindShifts(IReadOnlyList<FrameCrcPacket> wanted, IEnumerable<FrameCrcPacket> packets)
    {
        foreach (IGrouping<int, FrameCrcPacket> stream in packets.GroupBy(p => p.Stream))
        {
            List<FrameCrcPacket> list = [.. stream];
            for (int start = 0; start + wanted.Count <= list.Count; start++)
            {
                bool same = true;
                for (int k = 0; k < wanted.Count && same; k++)
                {
                    same = list[start + k].HasSameData(wanted[k]);
                }
                if (same) yield return (stream.Key, wanted[0].TimeMs - list[start].TimeMs);
            }
        }
    }

    /// <summary>Lista pakietów framecrc wypisana przez ffmpeg na standardowe wyjście.</summary>
    private static async Task<List<FrameCrcPacket>> ListAsync(string ffmpegPath, IEnumerable<string> input, CancellationToken ct)
    {
        ProcessResult result = await ProcessRunner.CaptureAsync(ffmpegPath,
            ["-v", "error", .. input, "-f", "framecrc", "-"], ct).ConfigureAwait(false);
        return FrameCrc.Parse(result.StdOut.Split('\n'));
    }
}
