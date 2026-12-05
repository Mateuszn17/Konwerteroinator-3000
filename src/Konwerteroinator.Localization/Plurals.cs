using System.Globalization;

namespace Konwerteroinator.Localization;

/// <summary>
/// Odmiana rzeczownika przez liczbę według reguł bieżącego języka.
/// Polski ma trzy formy: 1 plik, 2-4 pliki (także 22-24...), 5+ plików
/// (także 12-14). Angielski - dwie: 1 file i reszta files (forma "many").
/// </summary>
public static class Plurals
{
    public static string Choose(int n, string one, string few, string many)
    {
        if (n == 1) return one;
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "pl") return many;

        int lastDigit = n % 10, lastTwo = n % 100;
        return lastDigit is >= 2 and <= 4 && lastTwo is not (>= 12 and <= 14) ? few : many;
    }
}
