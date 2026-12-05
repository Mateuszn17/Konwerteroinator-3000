using System.Globalization;

namespace Konwerteroinator.Localization;

/// <summary>Język programu: kod jak w nazwie pliku Strings.xx.resx i nazwa w tym języku.</summary>
/// <param name="FormatCulture">Kultura dla liczb, gdy formaty regionalne Windows są w innym języku.</param>
public sealed record AppLanguage(string Code, string NativeName, string FormatCulture)
{
    /// <summary>
    /// Nazwa do wyświetlenia - lista rozwijana i czytniki ekranu pokazują
    /// obiekt przez ToString(); domyślny tekst rekordu to "AppLanguage { Code = ... }".
    /// </summary>
    public override string ToString() => NativeName;
}

/// <summary>
/// Języki, w których program ma teksty, i wybór języka przy starcie:
/// zapamiętany wybór użytkownika, a bez niego - język Windows, o ile program
/// go zna. Dla każdego innego języka Windows program startuje po angielsku.
/// </summary>
public static class Languages
{
    /// <summary>Lista do wyboru w programie - kolejność jak na liście rozwijanej.</summary>
    public static readonly IReadOnlyList<AppLanguage> All =
    [
        new("en", "English", "en-US"),
        new("pl", "Polski", "pl-PL"),
    ];

    /// <summary>Język zapasowy - teksty z Strings.resx.</summary>
    public static AppLanguage Fallback => All[0];

    /// <summary>Język tekstów, w którym działa program (ustawiony przez Apply).</summary>
    public static AppLanguage Current => Find(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Fallback;

    /// <summary>Język o danym kodzie ("pl"); null, gdy program go nie zna.</summary>
    public static AppLanguage? Find(string? code) =>
        All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Język na start: zapamiętany w ustawieniach, a gdy go nie ma - język
    /// interfejsu Windows; nieznany program zastępuje angielskim.
    /// </summary>
    public static AppLanguage Resolve(string? savedCode, CultureInfo windowsUiCulture) =>
        Find(savedCode) ?? Find(windowsUiCulture.TwoLetterISOLanguageName) ?? Fallback;

    /// <summary>
    /// Ustawia język tekstów i format liczb dla całego programu, także dla
    /// wątków w tle (konwersja działa w puli wątków). Formaty regionalne
    /// Windows zostają, jeśli są w tym samym języku (np. en-GB przy angielskim).
    /// </summary>
    public static void Apply(AppLanguage language, CultureInfo windowsFormatCulture)
    {
        CultureInfo ui = CultureInfo.GetCultureInfo(language.Code);
        CultureInfo format = windowsFormatCulture.TwoLetterISOLanguageName == language.Code
            ? windowsFormatCulture
            : CultureInfo.GetCultureInfo(language.FormatCulture);

        CultureInfo.DefaultThreadCurrentUICulture = ui;
        CultureInfo.DefaultThreadCurrentCulture = format;
        CultureInfo.CurrentUICulture = ui;
        CultureInfo.CurrentCulture = format;
    }

    /// <summary>Tekst z zasobów w podanym języku, niezależnie od bieżącego.</summary>
    public static string Get(string key, AppLanguage language) =>
        Strings.ResourceManager.GetString(key, CultureInfo.GetCultureInfo(language.Code)) ?? key;
}
