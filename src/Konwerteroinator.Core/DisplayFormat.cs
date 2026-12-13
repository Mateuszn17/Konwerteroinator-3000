using System.Globalization;
using System.Text.RegularExpressions;

namespace Konwerteroinator.Core;

/// <summary>
/// Formatowanie wartości do wyświetlenia w oknie. W przeciwieństwie do
/// InvariantNumber tu używane są ustawienia regionalne Windows - w polskim
/// systemie "1,04 Mb/s" z przecinkiem.
/// </summary>
public static class DisplayFormat
{
    /// <summary>Tekst pokazywany, gdy wartość jest nieznana albo nie dotyczy.</summary>
    public const string Unknown = "---";

    private static readonly Regex KbitsPattern = new(@"^([\d\.]+)\s*kbits?/s$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Bitrate z ffmpeg ("1037.4kbits/s") w jednostkach używanych w całej
    /// aplikacji: powyżej 1000 kb/s w Mb/s z dwoma miejscami po przecinku,
    /// poniżej w kb/s. Nierozpoznany format zostaje bez zmian.
    /// </summary>
    public static string Bitrate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Unknown;

        string t = raw.Trim();
        if (t.Equals("N/A", StringComparison.OrdinalIgnoreCase)) return Unknown;   // np. pierwsze przejście x265 (wyjście do null)
        Match m = KbitsPattern.Match(t);
        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double kb))
        {
            return kb >= 1000 ? $"{kb / 1000.0:N2} Mb/s" : $"{kb:N0} kb/s";
        }
        return t;
    }

    /// <summary>
    /// Prędkość z ffmpeg ("2.13x", przy kopiowaniu strumienia nawet "1.22e+03x") w zapisie
    /// zwykłym: "2,13x", "0,036x", "1 220x". "N/A" i pusty tekst = nieznana.
    /// </summary>
    public static string Speed(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Unknown;
        string t = raw.Trim().TrimEnd('x', 'X');
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double speed)) return Unknown;
        return speed switch
        {
            >= 100 => $"{speed:N0}x",
            >= 10 => $"{speed:N1}x",
            _ => $"{speed.ToString("0.###", CultureInfo.CurrentCulture)}x",
        };
    }

    /// <summary>Czas jako gg:mm:ss; godziny mogą przekroczyć 24 (np. "27:05:00").</summary>
    public static string Duration(TimeSpan? value) =>
        value is TimeSpan t ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : Unknown;

    private const long KiB = 1024, MiB = KiB * 1024, GiB = MiB * 1024;

    /// <summary>
    /// Rozmiar w jednostkach jak w Eksploratorze Windows (1 KB = 1024 B):
    /// "45 B", "157 KB", "0,98 MB", "4,3 MB", "12,57 GB". Większa jednostka już od
    /// 1000 mniejszych - "1 005 KB" obok "6,9 MB" czytałoby się gorzej. Null = nieznany.
    /// </summary>
    public static string Size(long? bytes) => bytes switch
    {
        null => Unknown,
        < 1000 => $"{bytes} B",
        < 1000 * KiB => $"{bytes.Value / (double)KiB:N0} KB",
        < 1000 * MiB => $"{bytes.Value / (double)MiB:N1} MB",
        _ => $"{bytes.Value / (double)GiB:N2} GB",
    };
}
