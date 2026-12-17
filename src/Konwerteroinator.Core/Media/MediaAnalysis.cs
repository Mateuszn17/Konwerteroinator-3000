using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Media;

/// <summary>
/// Wynik analizy pliku wideo: wymiary, długość, HDR, przeplot, bitrate.
/// </summary>
public sealed record MediaAnalysis
{
    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>Format wideo według MediaInfo, np. "HEVC", "AVC" (H.264), "MPEG Video"; pusty = nieznany.</summary>
    public string VideoFormat { get; init; } = "";

    /// <summary>Długość w sekundach; null, gdy MediaInfo jej nie podał.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>Zmienna liczba klatek na sekundę (VFR) - typowa dla nagrań z gier i telefonów.</summary>
    public bool IsVariableFrameRate { get; init; }

    public HdrMetadata Hdr { get; init; } = HdrMetadata.None;

    /// <summary>
    /// Materiał z przeplotem - typowy dla nagrań telewizyjnych (MPEG-2 TS)
    /// i starych plików .avi.
    /// </summary>
    public bool IsInterlaced { get; init; }

    /// <summary>
    /// Bitrate samej ścieżki wideo w kb/s; 0 = nieznany. Służy do ostrzeżenia,
    /// gdy budżet trybu Rozmiar przekracza bitrate źródła.
    /// </summary>
    public int VideoBitrateKbps { get; init; }

    /// <summary>
    /// Bitrate całego pliku (wideo, audio i napisy) w kb/s; 0 = nieznany.
    /// Zastępczy szacunek, gdy MediaInfo nie podaje bitrate samej ścieżki wideo.
    /// </summary>
    public int OverallBitrateKbps { get; init; }

    /// <summary>
    /// Uruchamia MediaInfo dla pliku i zwraca wynik analizy.
    /// </summary>
    /// <exception cref="ToolFailedException">MediaInfo nie zadziałało.</exception>
    /// <exception cref="InvalidDataException">MediaInfo nie rozpoznało pliku.</exception>
    public static async Task<MediaAnalysis> AnalyzeAsync(string mediaInfoPath, string videoPath,
                                                        CancellationToken ct = default) =>
        FromJson(await ReportAsync(mediaInfoPath, videoPath, ct).ConfigureAwait(false));

    /// <summary>Raport MediaInfo w formacie JSON.</summary>
    /// <exception cref="ToolFailedException">MediaInfo nie zadziałało.</exception>
    public static async Task<string> ReportAsync(string mediaInfoPath, string videoPath, CancellationToken ct = default)
    {
        // --Language=raw: nazwy pól i wartości bez tłumaczeń i jednostek
        // (np. Width = "3840" zamiast "3 840 pikseli").
        // MediaInfo nie otwiera ścieżek dłuższych niż 259 znaków (pusty raport) - dostaje postać \\?\
        ProcessResult result = await ProcessRunner.CaptureAsync(
            mediaInfoPath, ["--Language=raw", "--Output=JSON", LongPath.ForLegacyTool(videoPath)], ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(result.StdOut))
        {
            throw new ToolFailedException(string.Format(Strings.Error_MediaInfoNoOutput, Path.GetFileName(videoPath)),
                                          result.ExitCode, result.StdErr);
        }
        return result.StdOut;
    }

    /// <summary>Analiza raportu MediaInfo w formacie JSON.</summary>
    public static MediaAnalysis FromJson(string json)
    {
        List<MediaInfoTrack> tracks = MediaInfoTrack.ParseAll(json);
        MediaInfoTrack? video = tracks.FirstOrDefault(t => t.Type.Equals("Video", StringComparison.OrdinalIgnoreCase));
        MediaInfoTrack? general = tracks.FirstOrDefault(t => t.Type.Equals("General", StringComparison.OrdinalIgnoreCase));

        return new MediaAnalysis
        {
            Width = ParseInt(video?.Get("Width")),
            Height = ParseInt(video?.Get("Height")),
            VideoFormat = video?.Get("Format")?.Trim() ?? "",
            // Długość ścieżki wideo, a gdy jej brak - całego pliku
            DurationSeconds = ParseSeconds(video?.Get("Duration")) ?? ParseSeconds(general?.Get("Duration")),
            IsVariableFrameRate = string.Equals(video?.Get("FrameRate_Mode")?.Trim(), "VFR", StringComparison.OrdinalIgnoreCase),
            Hdr = HdrMetadata.FromMediaInfo(video),
            IsInterlaced = DetectInterlaced(video),
            VideoBitrateKbps = ReadBitrateKbps(video, "BitRate", "BitRate_Nominal"),
            OverallBitrateKbps = ReadBitrateKbps(general, "OverallBitRate"),
        };
    }

    private static readonly Regex InterlacedScan = new("Interlaced|MBAFF|PAFF", RegexOptions.IgnoreCase);
    private static readonly Regex ProgressiveScan = new("Progressive", RegexOptions.IgnoreCase);

    /// <summary>
    /// Przeplot według MediaInfo: pole ScanType ("Interlaced", "MBAFF", "PAFF"
    /// albo "Progressive"). Niektóre pliki podają wyłącznie ScanOrder
    /// (kolejność pól) - to też świadczy o przeplocie.
    /// </summary>
    private static bool DetectInterlaced(MediaInfoTrack? video)
    {
        if (video is null) return false;

        string scan = video.Get("ScanType") ?? "";
        if (InterlacedScan.IsMatch(scan)) return true;
        if (ProgressiveScan.IsMatch(scan)) return false;
        return (video.Get("ScanOrder") ?? "").Trim() != "";
    }

    /// <summary>
    /// Bitrate w kb/s z pierwszego wypełnionego pola. Dla wideo: BitRate, a gdy
    /// go brak - BitRate_Nominal (deklarowany przez enkoder). Kontenery bez
    /// statystyk bitrate (np. MKV z kilkoma ścieżkami zapisany przez ffmpeg)
    /// nie podają żadnego - wtedy 0.
    /// </summary>
    private static int ReadBitrateKbps(MediaInfoTrack? track, params string[] keys)
    {
        if (track is null) return 0;

        foreach (string key in keys)
        {
            string? value = track.Get(key);
            if (value is not null && value.Length > 0 && value.All(char.IsAsciiDigit)
                && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long bps))
            {
                return (int)Math.Round(bps / 1000.0, MidpointRounding.ToEven);
            }
        }
        return 0;
    }

    private static int ParseInt(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    /// <summary>Sekundy z pola Duration ("7234.123"); null, gdy brak albo nieczytelne.</summary>
    private static double? ParseSeconds(string? value)
    {
        if (value is null) return null;
        return double.TryParse(value.Replace(',', '.'), NumberStyles.Float | NumberStyles.AllowThousands,
                               CultureInfo.InvariantCulture, out double seconds)
            ? seconds
            : null;
    }
}
