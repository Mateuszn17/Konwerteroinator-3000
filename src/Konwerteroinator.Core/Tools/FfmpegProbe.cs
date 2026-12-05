using System.Globalization;
using System.Text.RegularExpressions;

namespace Konwerteroinator.Core.Tools;

/// <summary>Szybkie odczyty informacji o pliku przez samo ffmpeg.</summary>
public static class FfmpegProbe
{
    private static readonly Regex DurationPattern =
        new(@"Duration:\s*(\d{2}):(\d{2}):(\d{2}\.\d+)", RegexOptions.IgnoreCase);

    /// <summary>
    /// Czas trwania pliku w sekundach; null, gdy ffmpeg go nie podał.
    /// Zapasowe źródło, gdy MediaInfo nie zna długości materiału.
    /// </summary>
    public static async Task<double?> GetDurationSecondsAsync(string ffmpegPath, string videoPath,
                                                             CancellationToken ct = default)
    {
        // "ffmpeg -i plik" bez pliku wyjściowego ZAWSZE kończy się kodem 1
        // i wypisuje opis pliku na stderr - kod wyjścia celowo ignorujemy
        ProcessResult result = await ProcessRunner.CaptureAsync(ffmpegPath, ["-hide_banner", "-i", videoPath], ct)
                                                    .ConfigureAwait(false);

        Match m = DurationPattern.Match(result.StdOut + "\n" + result.StdErr);
        if (!m.Success) return null;

        double h = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        double min = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        double s = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return h * 3600 + min * 60 + s;
    }
}
