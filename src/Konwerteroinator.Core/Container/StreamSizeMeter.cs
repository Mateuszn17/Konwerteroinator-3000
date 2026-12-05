using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Core.Tools;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Dokładny pomiar rozmiaru ścieżek dla kontenerów bez tagów statystyk
/// (MKV zapisane przez ffmpeg, strumienie TS). ffmpeg kopiuje wszystkie
/// ścieżki "donikąd" (-f null) i na koniec podaje, ile bajtów przeczytał
/// z każdej z nich. Wymaga odczytania całego pliku, więc trwa od sekund
/// (SSD) do kilku minut (duży plik na dysku talerzowym).
/// </summary>
public static class StreamSizeMeter
{
    // "[in#0/matroska,webm @ 0000...]   Input stream #0:1 (audio): 376 packets read (160331 bytes);"
    // Starsze ffmpeg wypisują to samo bez prefiksu w nawiasie kwadratowym.
    private static readonly Regex InputStreamStats =
        new(@"Input stream #\d+:(\d+) \((\w+)\): \d+ packets read \((\d+) bytes\)");

    /// <summary>
    /// Mierzy rozmiar ścieżek i zwraca kopię <paramref name="info"/> z uzupełnionymi rozmiarami.
    /// </summary>
    /// <param name="videoPath">
    /// Plik do odczytu - podawany osobno, bo film mógł zostać przeniesiony do
    /// własnego folderu po odczytaniu <paramref name="info"/>.
    /// </param>
    /// <param name="durationSeconds">Długość pliku do paska postępu; 0 = nieznana.</param>
    /// <param name="control">Wstrzymanie pomiaru i ustąpienie konwersji w trakcie pracy; null = bez sterowania.</param>
    /// <exception cref="ToolFailedException">ffmpeg zakończył się błędem.</exception>
    /// <exception cref="OperationCanceledException">Przerwano przez <paramref name="ct"/>.</exception>
    public static async Task<ContainerInfo> MeasureAsync(string ffmpegPath, string videoPath, ContainerInfo info,
                                                         double durationSeconds,
                                                         IProgress<ProcessProgress>? progress = null,
                                                         CancellationToken ct = default,
                                                         ProcessControl? control = null)
    {
        // -v verbose: statystyki ścieżek ffmpeg wypisuje dopiero na tym poziomie.
        // Mapowane tylko wideo, audio i napisy - załączniki (czcionki) nie dają
        // się skopiować do wyjścia null. "?" = brak ścieżek danego rodzaju to nie błąd.
        string[] args =
        [
            "-nostdin", "-v", "verbose", "-i", videoPath,
            "-map", "0:v?", "-map", "0:a?", "-map", "0:s?",
            "-c", "copy", "-ignore_unknown", "-f", "null", "-",
        ];
        string log = await FfmpegRunner.RunAsync(ffmpegPath, args, durationSeconds, progress, ct, background: true,
                                                 control: control)
                                       .ConfigureAwait(false);
        return ApplyMeasuredSizes(info, ParseInputStats(log));
    }

    /// <summary>Rozmiary ścieżek z dziennika ffmpeg, w kolejności numerów ścieżek ffmpeg.</summary>
    internal static List<(TrackKind Kind, long Bytes)> ParseInputStats(string ffmpegLog)
    {
        var stats = new SortedDictionary<int, (TrackKind, long)>();
        foreach (Match m in InputStreamStats.Matches(ffmpegLog))
        {
            TrackKind? kind = m.Groups[2].Value switch
            {
                "video" => TrackKind.Video,
                "audio" => TrackKind.Audio,
                "subtitle" => TrackKind.Subtitles,
                _ => null,
            };
            if (kind is null) continue;

            int index = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            stats[index] = (kind.Value, long.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
        }
        return [.. stats.Values];
    }

    /// <summary>
    /// Przypisanie zmierzonych rozmiarów ścieżkom mkvmerge. Numeracja ffmpeg
    /// i mkvmerge bywa różna (np. w TS), ale kolejność ścieżek tego samego
    /// rodzaju jest wspólna: druga ścieżka audio w ffmpeg to druga ścieżka
    /// audio w mkvmerge. Okładki, które ffmpeg pokazuje jako dodatkowe wideo,
    /// stoją na końcu i nie mają pary - są pomijane.
    /// </summary>
    internal static ContainerInfo ApplyMeasuredSizes(ContainerInfo info, IReadOnlyList<(TrackKind Kind, long Bytes)> measured)
    {
        var byKind = measured.GroupBy(m => m.Kind).ToDictionary(g => g.Key, g => g.Select(m => m.Bytes).ToList());
        var seen = new Dictionary<TrackKind, int>();

        var tracks = new List<ContainerTrack>(info.Tracks.Count);
        foreach (ContainerTrack track in info.Tracks)
        {
            int n = seen.GetValueOrDefault(track.Kind);
            seen[track.Kind] = n + 1;

            bool found = byKind.TryGetValue(track.Kind, out List<long>? sizes) && n < sizes.Count;
            tracks.Add(found ? track with { SizeBytes = sizes![n] } : track);
        }
        return info with { Tracks = tracks };
    }
}
