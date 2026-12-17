using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Media;

/// <summary>Fragment filmu z obrazem o jednym rozmiarze, w sekundach od początku.</summary>
public sealed record FrameSizeRange(double StartSeconds, double EndSeconds, int Width, int Height)
{
    public string Dimensions => $"{Width}x{Height}";

    public string TimeText =>
        $"{DisplayFormat.Duration(TimeSpan.FromSeconds(StartSeconds))} - {DisplayFormat.Duration(TimeSpan.FromSeconds(EndSeconds))}";
}

/// <summary>
/// Rozmiary obrazu w filmie. Zwykle jest jeden, ale sklejone pliki i część nagrań zmieniają go
/// w trakcie (np. 1920x1080 w zapowiedziach i 1920x800 w filmie). Kadr jest wtedy wycinany ze
/// środka każdego rozmiaru osobno, a gdy któryś jest od niego mniejszy, ffmpeg przerywa pracę.
/// </summary>
/// <param name="Ranges">Kolejne fragmenty; sąsiednie mają różne rozmiary.</param>
/// <param name="IsComplete">Sprawdzony cały film; false = tylko kilka miejsc (fragmenty są wtedy przybliżone).</param>
public sealed record FrameSizes(IReadOnlyList<FrameSizeRange> Ranges, bool IsComplete)
{
    public bool Varies => Distinct.Count > 1;

    /// <summary>Po jednym fragmencie na każdy rozmiar, w kolejności pojawiania się.</summary>
    public IReadOnlyList<FrameSizeRange> Distinct => [.. Ranges.DistinctBy(r => (r.Width, r.Height))];

    /// <summary>Największy kadr, który mieści się w każdym rozmiarze.</summary>
    public CropSize LargestCommonCrop => new(Ranges.Min(r => r.Width), Ranges.Min(r => r.Height));

    /// <summary>Czy kadr "W:H" mieści się w każdym rozmiarze filmu.</summary>
    public bool Fits(string crop) =>
        !CropSize.TryParse(crop, out CropSize size) || Ranges.All(r => size.Width <= r.Width && size.Height <= r.Height);

    /// <summary>"1920x1080, 1920x800".</summary>
    public string SizesText => string.Join(", ", Distinct.Select(r => r.Dimensions));

    /// <summary>Dlaczego kadru nie da się wyciąć; null = da się.</summary>
    public string? FindCropProblem(string crop) =>
        Varies && !Fits(crop) ? string.Format(Strings.Error_FrameSizeCrop, SizesText, crop, LargestCommonCrop) : null;

    // ---------------------------------------------------------------------
    //  Cały film
    // ---------------------------------------------------------------------

    /// <summary>
    /// Filtr ffmpeg przepuszczający same nagłówki obrazu, w których jest jego rozmiar
    /// (SPS w HEVC i H.264, nagłówek sekwencji w MPEG-2); null = format, którego tak nie sprawdzimy.
    /// </summary>
    private static string? HeaderFilter(MediaAnalysis media, bool annexB) => media.VideoFormat switch
    {
        "HEVC" => (annexB ? "" : "hevc_mp4toannexb,") + "filter_units=pass_types=33",
        "AVC" => (annexB ? "" : "h264_mp4toannexb,") + "filter_units=pass_types=7",
        "MPEG Video" => "filter_units=pass_types=179",
        _ => null,
    };

    public static bool CanScan(MediaAnalysis media) => HeaderFilter(media, annexB: true) is not null;

    /// <summary>
    /// Drugie wyjście ffmpeg dla polecenia <see cref="VideoTimestamps.FrameListArguments"/>: lista
    /// nagłówków obrazu. Oba powstają z jednego odczytu pliku, bez dekodowania.
    /// </summary>
    public static IReadOnlyList<string> HeaderListArguments(MediaAnalysis media, bool annexB, string listPath) =>
        ["-map", "0:v:0", "-c", "copy", "-bsf:v", HeaderFilter(media, annexB) ?? throw new InvalidOperationException(media.VideoFormat),
         "-f", "framecrc", listPath];

    /// <summary>
    /// Rozmiary z listy nagłówków. Różne nagłówki nie muszą oznaczać różnych rozmiarów, więc dla każdego
    /// rodzaju dekodowana jest jedna klatka.
    /// </summary>
    /// <param name="headerList">Plik z <see cref="HeaderListArguments"/>.</param>
    public static async Task<FrameSizes> FromHeaderListAsync(string ffmpegPath, string videoPath, MediaAnalysis media, double durationSeconds,
                                                             IReadOnlyList<string> headerList, CancellationToken ct = default)
    {
        List<FrameCrcPacket> headers = [.. FrameCrc.Parse(headerList).OrderBy(p => p.Pts)];
        if (headers.Select(h => h.Crc).Distinct().Count() <= 1) return Constant(media, durationSeconds);

        double first = headers[0].TimeMs;
        double Seconds(FrameCrcPacket header) => (header.TimeMs - first) / 1000;

        var sizes = new Dictionary<string, (int Width, int Height)>();
        foreach (FrameCrcPacket header in headers.DistinctBy(h => h.Crc).Take(MaxHeaderKinds))
        {
            // Klatka ze środka fragmentu, nie z jego granicy: ffmpeg przewija względem początku pliku, a w TS
            // zaczyna się on dźwiękiem - ułamek sekundy przed pierwszą klatką obrazu
            double start = Seconds(header);
            double end = headers.Where(h => h.Pts > header.Pts && h.Crc != header.Crc).Select(Seconds).DefaultIfEmpty(durationSeconds).First();
            double middle = start + Math.Clamp((end - start) / 2, 0, 2);
            if (await ReadSizeAsync(ffmpegPath, videoPath, middle, keyFrameOnly: false, ct).ConfigureAwait(false) is { } size)
            {
                sizes[header.Crc] = size;
            }
        }
        IEnumerable<(double, (int, int))> changes = headers.Where(h => sizes.ContainsKey(h.Crc)).Select(h => (Seconds(h), sizes[h.Crc]));
        return Merge(changes, durationSeconds, isComplete: true) ?? Constant(media, durationSeconds);
    }

    /// <summary>Uszkodzony plik może mieć setki "różnych" nagłówków - tyle rodzajów wystarczy sprawdzić.</summary>
    private const int MaxHeaderKinds = 24;

    private static FrameSizes Constant(MediaAnalysis media, double duration) =>
        new([new FrameSizeRange(0, duration, media.Width, media.Height)], IsComplete: true);

    /// <summary>Sprawdza cały film - osobny odczyt na życzenie użytkownika (bez dekodowania, ok. pół minuty na 14 GB).</summary>
    /// <param name="annexB">Źródło to strumień transportowy (TS).</param>
    /// <param name="listPath">Plik tymczasowy; usuwany po odczycie.</param>
    public static async Task<FrameSizes> ScanAsync(string ffmpegPath, string videoPath, MediaAnalysis media, bool annexB, double durationSeconds,
                                                   string listPath, IProgress<ProcessProgress>? progress = null, CancellationToken ct = default)
    {
        try
        {
            string[] input = [.. annexB ? (string[])["-fflags", "+genpts"] : [], "-copyts", "-i", videoPath, "-v", "error"];
            await FfmpegRunner.RunAsync(ffmpegPath, [.. input, .. HeaderListArguments(media, annexB, listPath)], durationSeconds, progress, ct,
                                        background: true, control: new ProcessControl()).ConfigureAwait(false);
            return await FromHeaderListAsync(ffmpegPath, videoPath, media, durationSeconds,
                                             await File.ReadAllLinesAsync(listPath, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                File.Delete(listPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // ---------------------------------------------------------------------
    //  Kilka miejsc filmu - szybko, dla podglądu
    // ---------------------------------------------------------------------

    private const int SamplePoints = 10;

    /// <summary>
    /// Rozmiar obrazu w kilku miejscach filmu (sekundy także dla dużych plików); null, gdy nic nie dało się odczytać.
    /// Krótkiego fragmentu o innym rozmiarze może nie trafić - pewność daje sprawdzenie całego filmu.
    /// </summary>
    public static async Task<FrameSizes?> SampleAsync(string ffmpegPath, string videoPath, double durationSeconds, CancellationToken ct = default)
    {
        if (durationSeconds <= 0) return null;

        using var slots = new SemaphoreSlim(3);   // trzy ffmpeg naraz - więcej tylko przepychałoby się do dysku
        Task<(double Time, (int, int)? Size)>[] samples = [.. Enumerable.Range(0, SamplePoints).Select(async i =>
        {
            double time = durationSeconds * (i + 0.5) / SamplePoints;
            await slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return (time, await ReadSizeAsync(ffmpegPath, videoPath, time, keyFrameOnly: true, ct).ConfigureAwait(false));
            }
            finally
            {
                slots.Release();
            }
        })];
        (double Time, (int, int)? Size)[] results = await Task.WhenAll(samples).ConfigureAwait(false);
        return Merge(results.Where(r => r.Size is not null).Select(r => (r.Time, r.Size!.Value)), durationSeconds, isComplete: false);
    }

    // "[Parsed_showinfo_0 @ 0000...] n:   0 pts: ... fmt:yuv420p10le cl:left sar:1/1 s:1920x804 i:P ..."
    private static readonly Regex FrameSizePattern = new(@"\ss:(\d+)x(\d+)\s");

    /// <summary>Rozmiar jednej zdekodowanej klatki; null, gdy się nie udało.</summary>
    /// <param name="keyFrameOnly">Najbliższa wcześniejsza klatka kluczowa zamiast dokładnego miejsca - dużo szybciej.</param>
    private static async Task<(int Width, int Height)?> ReadSizeAsync(string ffmpegPath, string videoPath, double seconds, bool keyFrameOnly,
                                                                      CancellationToken ct)
    {
        string time = seconds.ToString("0.###", CultureInfo.InvariantCulture);
        ProcessResult result = await ProcessRunner.CaptureAsync(ffmpegPath,
            ["-hide_banner", "-nostats", "-v", "info", "-threads", "2", .. keyFrameOnly ? (string[])["-noaccurate_seek"] : [], "-ss", time,
             "-i", videoPath, "-map", "0:v:0", "-frames:v", "1", "-vf", "showinfo=checksum=0", "-f", "null", "-"],
            ct, background: true).ConfigureAwait(false);

        Match m = FrameSizePattern.Match(result.StdErr);
        return m.Success ? (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : null;
    }

    /// <summary>Łączy kolejne miejsca o tym samym rozmiarze we fragmenty; pierwszy sięga początku, ostatni końca filmu.</summary>
    internal static FrameSizes? Merge(IEnumerable<(double Time, (int Width, int Height) Size)> points, double duration, bool isComplete)
    {
        var ranges = new List<FrameSizeRange>();
        foreach ((double time, (int width, int height)) in points)
        {
            if (ranges.Count > 0 && ranges[^1].Width == width && ranges[^1].Height == height) continue;

            double start = ranges.Count == 0 ? 0 : time;
            if (ranges.Count > 0) ranges[^1] = ranges[^1] with { EndSeconds = start };
            ranges.Add(new FrameSizeRange(start, Math.Max(start, duration), width, height));
        }
        return ranges.Count == 0 ? null : new FrameSizes(ranges, isComplete);
    }
}
