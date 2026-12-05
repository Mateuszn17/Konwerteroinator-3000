using System.Globalization;
using System.Text.RegularExpressions;

namespace Konwerteroinator.Core.Settings;

/// <summary>
/// Rozmiar obrazu po przycięciu (crop) w formacie "W:H", np. "3840:1608".
/// Przycięcie jest zawsze wyśrodkowane - tak działa filtr crop w ffmpeg,
/// gdy nie poda się mu przesunięcia.
/// </summary>
public readonly record struct CropSize(int Width, int Height)
{
    private static readonly Regex Pattern = new(@"^(\d+):(\d+)$");

    /// <summary>Odczyt z tekstu "W:H"; false, gdy format się nie zgadza.</summary>
    public static bool TryParse(string? text, out CropSize crop)
    {
        crop = default;
        Match m = Pattern.Match(text?.Trim() ?? "");
        if (!m.Success) return false;

        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int w) ||
            !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int h))
        {
            return false;   // liczba za duża dla int
        }
        crop = new CropSize(w, h);
        return true;
    }

    /// <summary>Lewy górny róg wyśrodkowanego przycięcia w klatce o podanym rozmiarze.</summary>
    public (int X, int Y) CenteredIn(int frameWidth, int frameHeight) =>
        (Math.Max(0, (frameWidth - Width) / 2), Math.Max(0, (frameHeight - Height) / 2));

    public override string ToString() => $"{Width}:{Height}";
}
