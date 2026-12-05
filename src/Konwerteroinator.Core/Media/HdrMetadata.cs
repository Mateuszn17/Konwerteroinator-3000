using System.Globalization;
using System.Text.RegularExpressions;

namespace Konwerteroinator.Core.Media;

/// <summary>
/// Informacje o HDR materiału źródłowego: rodzaj HDR (HDR10 / HDR10+ /
/// Dolby Vision) oraz metadane statyczne - dla enkodera x265 albo, przy
/// NVENC, dla nagłówka ścieżki MKV.
/// </summary>
public sealed record HdrMetadata
{
    public bool IsHdr { get; init; }
    public bool HasHdr10 { get; init; }
    public bool HasHdr10Plus { get; init; }
    public bool HasDolbyVision { get; init; }

    /// <summary>Pełny profil DV z MediaInfo, np. "dvhe.07.06".</summary>
    public string DvProfile { get; init; } = "";

    /// <summary>Pierwsze 7 znaków profilu, np. "dvhe.07".</summary>
    public string DvProfileShort { get; init; } = "";

    /// <summary>Profil 8 jest kompatybilny z telewizorami - nie wymaga konwersji RPU.</summary>
    public bool IsDvProfile8 { get; init; }

    /// <summary>Parametr x265 master-display, pusty gdy źródło go nie podaje.</summary>
    public string MasterDisplay { get; init; } = "";

    /// <summary>Parametr x265 max-cll w formacie "MaxCLL,MaxFALL", pusty gdy brak.</summary>
    public string MaxCll { get; init; } = "";

    /// <summary>Materiał SDR - brak jakichkolwiek metadanych HDR.</summary>
    public static readonly HdrMetadata None = new();

    /// <summary>Krótki opis do interfejsu: "SDR", "HDR10", "Dolby Vision + HDR10+" itd.</summary>
    public string DisplayName
    {
        get
        {
            if (HasDolbyVision)
            {
                if (HasHdr10Plus) return "Dolby Vision + HDR10+";
                if (HasHdr10) return "Dolby Vision + HDR10";
                return "Dolby Vision";
            }
            if (HasHdr10Plus) return "HDR10+";
            if (HasHdr10) return "HDR10";
            return "SDR";
        }
    }

    // ---------------------------------------------------------------------
    //  Odczyt z MediaInfo
    // ---------------------------------------------------------------------

    /// <summary>
    /// Wykrywa HDR na podstawie ścieżki wideo z MediaInfo (--Language=raw).
    /// Kluczowe pola: HDR_Format (np. "Dolby Vision / SMPTE ST 2086"),
    /// HDR_Format_Compatibility (np. "HDR10+ Profile B / HDR10") i HDR_Format_Profile.
    /// </summary>
    internal static HdrMetadata FromMediaInfo(MediaInfoTrack? video)
    {
        if (video is null) return None;

        string hdrFormat = video.Get("HDR_Format") ?? "";
        string compat = video.Get("HDR_Format_Compatibility") ?? "";

        bool isHdr = false, hasDv = false, hasHdr10 = false, hasHdr10Plus = false, isP8 = false;
        string dvProfile = "", dvShort = "";

        if (Contains(hdrFormat, "Dolby Vision"))
        {
            hasDv = true;
            isHdr = true;
            string? profile = video.Get("HDR_Format_Profile");
            if (profile is not null)
            {
                dvProfile = profile;
                if (dvProfile.Length >= 7)
                {
                    dvShort = dvProfile[..7];
                    isP8 = dvShort.Equals("dvhe.08", StringComparison.OrdinalIgnoreCase);
                }
            }
            // Warstwa bazowa pod Dolby Vision (fallback dla telewizorów bez DV)
            if (Contains(compat, "HDR10+")) hasHdr10Plus = true;
            else if (Contains(compat, "HDR10")) hasHdr10 = true;
        }
        else if (Contains(compat, "HDR10+") || Contains(hdrFormat, "HDR10+"))
        {
            hasHdr10Plus = true;
            isHdr = true;
        }
        else if (Contains(compat, "HDR10") || Contains(hdrFormat, "HDR10"))
        {
            hasHdr10 = true;
            isHdr = true;
        }

        // Master display - prawdziwe metadane ze źródła, a nie wartości wpisane na sztywno
        string masterDisplay = "";
        string? primaries = video.Get("MasteringDisplay_ColorPrimaries");
        if (primaries is not null)
        {
            masterDisplay = ConvertMasteringDisplayToX265(primaries, video.Get("MasteringDisplay_Luminance") ?? "");
        }

        // MaxCLL/MaxFALL: liczba z początku pola ("1000 cd/m2" -> "1000").
        // Nie wolno brać wszystkich cyfr z tekstu - jednostka cd/m2 też
        // zawiera cyfrę i z "1000 cd/m2" wyszłoby 10002.
        string maxCll = "";
        string? cllRaw = video.Get("MaxCLL");
        if (cllRaw is not null)
        {
            string cll = LeadingNumber(cllRaw);
            string fall = LeadingNumber(video.Get("MaxFALL") ?? "");
            if (fall == "") fall = "0";
            if (cll != "") maxCll = $"{cll},{fall}";
        }

        return new HdrMetadata
        {
            IsHdr = isHdr,
            HasDolbyVision = hasDv,
            HasHdr10 = hasHdr10,
            HasHdr10Plus = hasHdr10Plus,
            DvProfile = dvProfile,
            DvProfileShort = dvShort,
            IsDvProfile8 = isP8,
            MasterDisplay = masterDisplay,
            MaxCll = maxCll,
        };
    }

    // ---------------------------------------------------------------------
    //  Mastering display -> parametr x265
    // ---------------------------------------------------------------------

    // Standardowe primaries -> wartości x265 (jednostki 0.00002, czyli /50000).
    // Tablica, a nie słownik: kolejność sprawdzania jest wtedy jawna.
    private static readonly (string Name, string X265)[] PrimariesMap =
    [
        ("BT.2020", "G(8500,39850)B(6550,2300)R(35400,14600)WP(15635,16450)"),
        ("Display P3", "G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)"),
        ("DCI P3", "G(13250,34500)B(7500,3000)R(34000,16000)WP(15700,17550)"),
    ];

    // Fallback - DCI P3 z białym punktem D65 (najpopularniejszy master)
    private const string DefaultPrimaries = "G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)";

    private static readonly Regex MaxLuminance = new(@"max:\s*([\d\.]+)", RegexOptions.IgnoreCase);
    private static readonly Regex MinLuminance = new(@"min:\s*([\d\.]+)", RegexOptions.IgnoreCase);

    /// <summary>
    /// Zamienia opis z MediaInfo na parametr x265 master-display
    /// w formacie G(x,y)B(x,y)R(x,y)WP(x,y)L(max,min).
    /// </summary>
    /// <param name="primaries">MasteringDisplay_ColorPrimaries, np. "Display P3".</param>
    /// <param name="luminance">MasteringDisplay_Luminance, np. "min: 0.0050 cd/m2, max: 1000 cd/m2".</param>
    public static string ConvertMasteringDisplayToX265(string primaries, string luminance)
    {
        string primariesPart = DefaultPrimaries;
        foreach ((string name, string x265) in PrimariesMap)
        {
            if (Contains(primaries, name))
            {
                primariesPart = x265;
                break;
            }
        }

        // Luminancja w jednostkach 0.0001 cd/m2 (x265 oczekuje liczb całkowitych)
        int maxLum = 10_000_000;   // 1000 nit
        int minLum = 50;           // 0.0050 nit

        if (TryReadNits(MaxLuminance, luminance, out double maxNit)) maxLum = ToX265Units(maxNit);
        if (TryReadNits(MinLuminance, luminance, out double minNit)) minLum = ToX265Units(minNit);

        return $"{primariesPart}L({maxLum},{minLum})";
    }

    private static bool TryReadNits(Regex pattern, string text, out double nits)
    {
        Match match = pattern.Match(text);
        // Wartość, której nie da się odczytać (np. sama kropka), zostawia
        // wartość domyślną zamiast przerywać konwersję pliku.
        nits = 0;
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                                                 CultureInfo.InvariantCulture, out nits);
    }

    // Zaokrąglenie, a nie zwykłe rzutowanie (int), które OBCINA: 0.0003 nit
    // dałoby 2 zamiast 3, bo 0.0003 * 10000 w liczbach zmiennoprzecinkowych
    // to 2.9999999999999996.
    private static int ToX265Units(double nits) => (int)Math.Round(nits * 10000, MidpointRounding.ToEven);

    // ---------------------------------------------------------------------
    //  Metadane statyczne w nagłówku ścieżki MKV (mkvmerge)
    // ---------------------------------------------------------------------

    private static readonly Regex X265MasterDisplay =
        new(@"^G\((\d+),(\d+)\)B\((\d+),(\d+)\)R\((\d+),(\d+)\)WP\((\d+),(\d+)\)L\((\d+),(\d+)\)$");

    /// <summary>
    /// Opcje mkvmerge zapisujące metadane HDR10 (mastering display, MaxCLL/MaxFALL)
    /// w nagłówku ścieżki MKV - dla strumieni, które nie mają ich w SEI, bo
    /// hevc_nvenc ich nie zapisuje. Opcje dotyczą ścieżki <paramref name="trackId"/>
    /// pliku podanego w wierszu poleceń zaraz po nich. Brak metadanych = pusta lista.
    /// </summary>
    public IReadOnlyList<string> ToMkvMergeTrackOptions(int trackId)
    {
        var options = new List<string>();

        Match m = X265MasterDisplay.Match(MasterDisplay);
        if (m.Success)
        {
            // x265: chromatyczność w jednostkach 0.00002, luminancja w 0.0001 cd/m2.
            // mkvmerge: zwykłe ułamki i cd/m2, kolory w kolejności R, G, B.
            string Chroma(int group) => InvariantNumber.Format(ReadInt(m, group) / 50000.0);
            string Nits(int group) => InvariantNumber.Format(ReadInt(m, group) / 10000.0);

            options.AddRange(["--chromaticity-coordinates",
                              $"{trackId}:{Chroma(5)},{Chroma(6)},{Chroma(1)},{Chroma(2)},{Chroma(3)},{Chroma(4)}"]);
            options.AddRange(["--white-colour-coordinates", $"{trackId}:{Chroma(7)},{Chroma(8)}"]);
            options.AddRange(["--max-luminance", $"{trackId}:{Nits(9)}"]);
            options.AddRange(["--min-luminance", $"{trackId}:{Nits(10)}"]);
        }

        string[] cll = MaxCll.Split(',');
        if (cll.Length == 2)
        {
            options.AddRange(["--max-content-light", $"{trackId}:{cll[0]}"]);
            options.AddRange(["--max-frame-light", $"{trackId}:{cll[1]}"]);
        }
        return options;

        static int ReadInt(Match match, int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------------
    //  Pomocnicze
    // ---------------------------------------------------------------------

    /// <summary>Czy tekst zawiera fragment, bez rozróżniania wielkości liter.</summary>
    private static bool Contains(string text, string fragment) =>
        text.Contains(fragment, StringComparison.OrdinalIgnoreCase);

    private static readonly Regex LeadingNumberPattern = new(@"^\s*(\d+)");

    /// <summary>Liczba całkowita z początku tekstu ("1000 cd/m2" -> "1000"); "" gdy brak.</summary>
    private static string LeadingNumber(string text)
    {
        Match m = LeadingNumberPattern.Match(text);
        return m.Success ? m.Groups[1].Value : "";
    }
}
