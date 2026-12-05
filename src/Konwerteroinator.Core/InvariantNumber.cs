using System.Globalization;

namespace Konwerteroinator.Core;

/// <summary>
/// Liczby niezależne od ustawień regionalnych Windows.
/// Polski Windows używa przecinka jako separatora dziesiętnego, a ffmpeg,
/// x265 i settings.txt wymagają kropki.
/// </summary>
public static class InvariantNumber
{
    /// <summary>
    /// Zamienia tekst wpisany przez użytkownika ("4", "4,5", "4.5") na liczbę.
    /// Pusty albo niepoprawny tekst daje <paramref name="fallback"/>.
    /// </summary>
    public static double ParseOrDefault(string? text, double fallback)
    {
        if (text is null) return fallback;

        string t = text.Trim();
        if (t.Length == 0) return fallback;

        // Akceptujemy oba separatory - użytkownik wpisze to, do czego jest przyzwyczajony
        t = t.Replace(',', '.');

        // TryParse zamiast try/catch: zwraca false zamiast rzucać wyjątek
        return double.TryParse(t, NumberStyles.Float | NumberStyles.AllowThousands,
                               CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;
    }

    /// <summary>Liczba zapisana zawsze z kropką, np. 4.5 -> "4.5", 1.0 -> "1".</summary>
    public static string Format(double value) => value.ToString(CultureInfo.InvariantCulture);
}
