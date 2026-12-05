using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Język do wyboru dla ścieżki: kod jak w Matroska (ISO 639-2, np. "pol")
/// i nazwa w tym języku. Nazwy własne ("polski", "Deutsch") nie wymagają
/// tłumaczenia - wyjątkiem jest "und" (język nieokreślony).
/// </summary>
public sealed record TrackLanguage(string Code, string NativeName)
{
    /// <summary>Tekst na liście rozwijanej - szablon ComboBox pokazuje element przez ToString().</summary>
    public override string ToString() =>
        Code == TrackLanguages.Undetermined ? $"{Code} - {Strings.Container_LangUndetermined}"
        : NativeName.Length > 0 ? $"{Code} - {NativeName}"
        : Code;
}

/// <summary>
/// Kody języków ścieżek. mkvmerge podaje język w polu "language" jako
/// ISO 639-2/B ("ger", "fre", "cze") i w takiej postaci przyjmuje go z powrotem
/// w opcji --language.
/// </summary>
public static class TrackLanguages
{
    /// <summary>Język nieokreślony - wartość Matroski dla ścieżki bez języka.</summary>
    public const string Undetermined = "und";

    /// <summary>Lista do wyboru: najpierw "und", polski i angielski, dalej alfabetycznie po kodzie.</summary>
    public static readonly IReadOnlyList<TrackLanguage> Common =
    [
        new(Undetermined, ""),
        new("pol", "polski"),
        new("eng", "English"),
        new("ara", "العربية"),
        new("bul", "български"),
        new("chi", "中文"),
        new("cze", "čeština"),
        new("dan", "dansk"),
        new("dut", "Nederlands"),
        new("est", "eesti"),
        new("fin", "suomi"),
        new("fre", "français"),
        new("ger", "Deutsch"),
        new("gre", "Ελληνικά"),
        new("heb", "עברית"),
        new("hin", "हिन्दी"),
        new("hrv", "hrvatski"),
        new("hun", "magyar"),
        new("ita", "italiano"),
        new("jpn", "日本語"),
        new("kor", "한국어"),
        new("lav", "latviešu"),
        new("lit", "lietuvių"),
        new("nor", "norsk"),
        new("por", "português"),
        new("rum", "română"),
        new("rus", "русский"),
        new("slo", "slovenčina"),
        new("slv", "slovenščina"),
        new("spa", "español"),
        new("srp", "српски"),
        new("swe", "svenska"),
        new("tha", "ไทย"),
        new("tur", "Türkçe"),
        new("ukr", "українська"),
        new("vie", "Tiếng Việt"),
    ];

    /// <summary>
    /// Kody dwuliterowe (ISO 639-1) i warianty ISO 639-2/T, które mają
    /// w Matrosce inny kod /B - np. "de" i "deu" to "ger".
    /// </summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pl"] = "pol", ["en"] = "eng", ["ar"] = "ara", ["bg"] = "bul", ["zh"] = "chi", ["zho"] = "chi",
        ["cs"] = "cze", ["ces"] = "cze", ["da"] = "dan", ["nl"] = "dut", ["nld"] = "dut", ["et"] = "est",
        ["fi"] = "fin", ["fr"] = "fre", ["fra"] = "fre", ["de"] = "ger", ["deu"] = "ger", ["el"] = "gre",
        ["ell"] = "gre", ["he"] = "heb", ["hi"] = "hin", ["hr"] = "hrv", ["hu"] = "hun", ["it"] = "ita",
        ["ja"] = "jpn", ["ko"] = "kor", ["lv"] = "lav", ["lt"] = "lit", ["no"] = "nor", ["nb"] = "nor",
        ["pt"] = "por", ["ro"] = "rum", ["ron"] = "rum", ["ru"] = "rus", ["sk"] = "slo", ["slk"] = "slo",
        ["sl"] = "slv", ["es"] = "spa", ["sr"] = "srp", ["sv"] = "swe", ["th"] = "tha", ["tr"] = "tur",
        ["uk"] = "ukr", ["vi"] = "vie",
    };

    /// <summary>Język z listy o danym kodzie; kod spoza listy dostaje pozycję bez nazwy.</summary>
    public static TrackLanguage Find(string code) =>
        Common.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? new(code, "");

    /// <summary>Kod w postaci Matroski: "de" i "deu" -> "ger"; pusty -> "und".</summary>
    public static string Normalize(string? code)
    {
        string c = (code ?? "").Trim().ToLowerInvariant();
        if (c.Length == 0) return Undetermined;
        return Aliases.TryGetValue(c, out string? mapped) ? mapped : c;
    }

    /// <summary>
    /// Język z nazwy dodanego pliku: "Film.pl.srt", "Film.eng.forced.ass" -> kod
    /// z członu przed rozszerzeniem (także dwa człony wcześniej). Null, gdy
    /// żaden człon nie jest znanym kodem.
    /// </summary>
    public static string? GuessFromFileName(string path)
    {
        string[] parts = Path.GetFileNameWithoutExtension(path).Split('.');
        for (int i = parts.Length - 1; i >= Math.Max(1, parts.Length - 2); i--)
        {
            string code = Normalize(parts[i]);
            if (code != Undetermined && Common.Any(l => l.Code == code)) return code;
        }
        return null;
    }
}
