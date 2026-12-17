using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Media;

/// <summary>
/// Przycięcie obrazu bez kodowania. Nagłówek strumienia HEVC i H.264 (SPS) ma
/// pole "ile pikseli od brzegów nie pokazywać" - enkodery używają go np. dla
/// 1080p, które jest zakodowane jako 1088 linii. Zmiana tego pola przycina obraz,
/// a zakodowane dane zostają bit w bit takie same: jakość się nie zmienia, ale
/// rozmiar pliku też nie, bo odcięte piksele dalej są w środku.
/// </summary>
/// <param name="Left">Piksele do odcięcia z lewej (bez tych, które nagłówek ukrywał już wcześniej).</param>
public sealed record StreamCrop(int Left, int Top, int Right, int Bottom)
{
    /// <summary>
    /// Krok przycięcia w pikselach. Nagłówek liczy je w jednostkach koloru (co 2 piksele
    /// przy 4:2:0), a H.264 z przeplotem - osobno w każdym półobrazie (co 4 linie).
    /// 4 jest poprawne w każdym z tych przypadków, ale zwykły film można ciąć dokładniej.
    /// </summary>
    private static int VerticalStep(MediaAnalysis media) => media.IsInterlaced ? 4 : 2;

    private const int HorizontalStep = 2;

    public bool IsEmpty => this is { Left: 0, Top: 0, Right: 0, Bottom: 0 };

    /// <summary>Czy nagłówek tego formatu ma pole przycięcia, które umie zmienić ffmpeg.</summary>
    public static bool IsSupported(MediaAnalysis media) => BitstreamFilter(media) is not null;

    private static string? BitstreamFilter(MediaAnalysis media) => media.VideoFormat switch
    {
        "HEVC" => "hevc",
        "AVC" => "h264",
        _ => null,
    };

    /// <summary>
    /// Wyśrodkowane przycięcie do podanego kadru, jak w filtrze crop przy kodowaniu.
    /// Brzegi są zaokrąglane w dół do kroku formatu - obraz bywa o piksel czy dwa
    /// większy od kadru, ale nigdy nie jest obcięty za mocno.
    /// </summary>
    public static StreamCrop For(MediaAnalysis media, CropSize crop)
    {
        (int left, int right) = Split(media.Width - crop.Width, HorizontalStep);
        (int top, int bottom) = Split(media.Height - crop.Height, VerticalStep(media));
        return new StreamCrop(left, top, right, bottom);

        static (int Before, int After) Split(int total, int step)
        {
            if (total <= 0) return (0, 0);
            int before = total / 2 / step * step;
            return (before, (total - before) / step * step);
        }
    }

    /// <summary>Rozmiar obrazu po przycięciu.</summary>
    public CropSize ApplyTo(MediaAnalysis media) => new(media.Width - Left - Right, media.Height - Top - Bottom);

    /// <summary>
    /// Argumenty ffmpeg przepisujące ścieżkę wideo z nowym przycięciem do surowego
    /// strumienia (od -map, bez wejścia i pliku wyjściowego).
    /// </summary>
    /// <param name="annexB">Źródło to strumień transportowy - dane są już w postaci Annex B.</param>
    /// <param name="hidden">Przycięcie, które nagłówek źródła ma już teraz (<see cref="ReadHiddenAsync"/>).</param>
    public IReadOnlyList<string> Arguments(MediaAnalysis media, bool annexB, StreamCrop hidden)
    {
        string codec = BitstreamFilter(media) ?? throw new InvalidOperationException(media.VideoFormat);
        string convert = annexB ? "" : $"{codec}_mp4toannexb,";

        // Kodery sprzętowe dopisują puste NAL-e wypełniacza (dla równego bitrate), których
        // filtr *_metadata nie umie odczytać - gubi wtedy całą klatkę bez błędu. Wypełniacz
        // nie zawiera obrazu, więc jest usuwany (typ 12 w H.264, 38 w HEVC).
        string filler = $"filter_units=remove_types={(codec == "h264" ? 12 : 38)},";

        // ffmpeg ustawia pola bezwzględnie (od brzegu zakodowanego obrazu), więc linie
        // ukryte już w źródle trzeba doliczyć - inaczej 1080p pokazałoby 8 linii śmieci u dołu
        string metadata = $"{codec}_metadata=crop_left={Left + hidden.Left}:crop_right={Right + hidden.Right}" +
                          $":crop_top={Top + hidden.Top}:crop_bottom={Bottom + hidden.Bottom}";
        return ["-map", "0:v:0", "-c", "copy", "-bsf:v", convert + filler + metadata, "-f", codec];
    }

    // "[trace_headers @ 0000...] 80    frame_crop_bottom_offset      00101 = 4"
    private static readonly Regex HeaderField = new(@"\s(\w+)\s+[01]+\s+=\s+(-?\d+)\s*$", RegexOptions.Multiline);

    /// <summary>Odczytuje przycięcie zapisane już w nagłówku strumienia źródła.</summary>
    /// <exception cref="ToolFailedException">ffmpeg nie odczytał nagłówka.</exception>
    public static async Task<StreamCrop> ReadHiddenAsync(string ffmpegPath, string videoPath, CancellationToken ct = default)
    {
        ProcessResult result = await ProcessRunner.CaptureAsync(ffmpegPath,
            ["-hide_banner", "-nostats", "-v", "info", "-i", videoPath, "-map", "0:v:0", "-c", "copy",
             "-frames:v", "1", "-bsf:v", "trace_headers", "-f", "null", "-"], ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string tail = string.Join(" | ", ProcessRunner.LastLines(result.StdErr, 3));
            throw new ToolFailedException(string.Format(Strings.Error_FfmpegFailed, result.ExitCode, tail), result.ExitCode, result.StdErr);
        }
        return ParseHidden(result.StdErr);
    }

    internal static StreamCrop ParseHidden(string headers)
    {
        // Pierwsze wystąpienie pola; kolejne SPS (np. druga warstwa) opisują co innego
        var fields = new Dictionary<string, int>();
        foreach (Match m in HeaderField.Matches(headers))
        {
            fields.TryAdd(m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        }

        // Jednostka pól: piksele koloru (4:2:0 - co 2 w obu kierunkach, 4:2:2 - tylko w poziomie);
        // bez pola chroma_format_idc (zwykłe profile H.264) jest to 4:2:0
        int chroma = fields.GetValueOrDefault("chroma_format_idc", 1);
        int unitX = chroma is 1 or 2 ? 2 : 1;
        int unitY = chroma == 1 ? 2 : 1;
        if (fields.GetValueOrDefault("frame_mbs_only_flag", 1) == 0) unitY *= 2;   // H.264 z przeplotem: linie półobrazu

        return new StreamCrop(Field("left") * unitX, Field("top") * unitY, Field("right") * unitX, Field("bottom") * unitY);

        int Field(string side) => fields.GetValueOrDefault($"conf_win_{side}_offset",
                                                           fields.GetValueOrDefault($"frame_crop_{side}_offset"));
    }
}
