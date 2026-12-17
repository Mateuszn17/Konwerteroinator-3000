using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Opis pliku w tagach globalnych MKV - to, co Windows pokazuje we właściwościach pliku
/// w zakładce Szczegóły (i w kolumnach Eksploratora): tytuł, komentarz, tagi, data wydania
/// i "zakodowane przez".
/// <para>
/// Długości, rozmiary i bitrate ścieżek zapisuje sam mkvmerge (tagi statystyk). Wymiarów
/// obrazu systemowa obsługa MKV nie podaje dla żadnego pliku, dlatego są w komentarzu
/// i tagach - tam można je zobaczyć i wyszukać.
/// </para>
/// <para>
/// Tytuł i rok pochodzą wyłącznie z metadanych źródła albo z zakładki KONTENER. Z nazwy
/// pliku nic nie jest zgadywane - pomyłkę trudno byłoby potem zauważyć i poprawić.
/// </para>
/// </summary>
public static class FileTags
{
    private const string Comment = "COMMENT", Keywords = "KEYWORDS", EncodedBy = "ENCODED_BY";

    /// <summary>Data wydania; DATE to jej ogólniejszy zapis (tak zapisuje ją ffmpeg, a MP4 ma tylko taką).</summary>
    private const string DateReleased = "DATE_RELEASED", Date = "DATE";

    // ---------------------------------------------------------------------
    //  Opis z raportu MediaInfo
    // ---------------------------------------------------------------------

    /// <summary>
    /// "Wideo: HEVC 1920x804, 23,976 kl/s, 9,58 Mb/s, Dolby Vision P8 + HDR10 | Audio: pl AC-3 2.0 | Napisy: en, pl | Kodowanie: x265 slow, CRF 18".
    /// </summary>
    /// <param name="json">Raport MediaInfo gotowego pliku.</param>
    /// <param name="encoding">Jak powstał obraz, np. "x265 slow, CRF 18".</param>
    public static string Describe(string json, string encoding)
    {
        List<MediaInfoTrack> tracks = MediaInfoTrack.ParseAll(json);
        List<string> parts = [];

        if (Of(tracks, "Video").FirstOrDefault() is MediaInfoTrack video)
        {
            List<string> info = [$"{VideoFormat(video)} {Dimensions(video)}"];
            if (Number(video.Get("FrameRate")) is double fps) info.Add(string.Format(Strings.Tags_FrameRate, fps));
            if (Number(video.Get("BitRate")) is double bitrate) info.Add($"{bitrate / 1e6:0.##} Mb/s");
            info.Add(HdrName(video));
            parts.Add($"{Strings.Tags_Video}: {string.Join(", ", info)}");
        }

        List<string> audio = [.. Of(tracks, "Audio").Select(t => Join(t.Get("Language"), AudioFormat(t), Channels(t.Get("Channels"))))];
        if (audio.Count > 0) parts.Add($"{Strings.Container_KindAudio}: {string.Join(", ", audio)}");

        List<string> subtitles = [.. Of(tracks, "Text").Select(t => t.Get("Language") ?? "?").Distinct()];
        if (subtitles.Count > 0) parts.Add($"{Strings.Container_KindSubtitles}: {string.Join(", ", subtitles)}");

        parts.Add($"{Strings.Tags_Encoding}: {encoding}");
        return string.Join(" | ", parts);
    }

    /// <summary>Hasła do kolumny Tagi i wyszukiwania w Eksploratorze: "HEVC; 1920x804; Dolby Vision; HDR10".</summary>
    private static string KeywordsOf(string json) =>
        Of(MediaInfoTrack.ParseAll(json), "Video").FirstOrDefault() is MediaInfoTrack video
            ? string.Join("; ", [VideoFormat(video), Dimensions(video), .. HdrMetadata.FromMediaInfo(video).DisplayName.Split(" + ")])
            : "";

    private static IEnumerable<MediaInfoTrack> Of(IEnumerable<MediaInfoTrack> tracks, string type) =>
        tracks.Where(t => t.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

    private static string VideoFormat(MediaInfoTrack video) => video.Get("Format") switch
    {
        "AVC" => "H.264",
        string format => format,
        null => "?",
    };

    private static string Dimensions(MediaInfoTrack video) => $"{video.Get("Width")}x{video.Get("Height")}";

    /// <summary>"Dolby Vision P8 + HDR10", "HDR10+", "SDR".</summary>
    private static string HdrName(MediaInfoTrack video)
    {
        HdrMetadata hdr = HdrMetadata.FromMediaInfo(video);
        string profile = hdr.DvProfileShort.Length > 5 ? hdr.DvProfileShort[5..].TrimStart('0') : "";
        return profile.Length > 0 ? hdr.DisplayName.Replace("Dolby Vision", $"Dolby Vision P{profile}") : hdr.DisplayName;
    }

    private static string AudioFormat(MediaInfoTrack audio)
    {
        string commercial = audio.Get("Format_Commercial_IfAny") ?? "";
        string format = commercial.StartsWith("DTS", StringComparison.Ordinal) ? commercial.Replace("Master Audio", "MA")
                      : audio.Get("Format") is "MLP FBA" or "TrueHD" ? "TrueHD"
                      : audio.Get("Format") ?? "?";
        return commercial.Contains("Atmos", StringComparison.Ordinal) ? format + " Atmos" : format;
    }

    /// <summary>Liczba kanałów w zwykłym zapisie: 6 → "5.1", 8 → "7.1", 2 → "2.0".</summary>
    private static string? Channels(string? count) => count switch
    {
        null => null,
        "6" => "5.1",
        "7" => "6.1",
        "8" => "7.1",
        _ => count + ".0",
    };

    private static string Join(params string?[] parts) => string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p)));

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value > 0 ? value : null;

    // ---------------------------------------------------------------------
    //  Tagi pliku
    // ---------------------------------------------------------------------

    /// <summary>
    /// Tagi globalne pliku wynikowego: te, które przeszły ze źródła, uzupełnione o opis.
    /// Opis zapisany przez ten program przy poprzedniej konwersji jest zastępowany,
    /// cudze wartości (np. komentarz wpisany ręcznie) zostają.
    /// </summary>
    /// <param name="existing">Tagi, które plik już ma (<see cref="ParseMetadata"/>).</param>
    /// <param name="json">Raport MediaInfo gotowego pliku.</param>
    /// <param name="sourceDate">Data wydania ze źródła (<see cref="ReadReleaseDateAsync"/>); pusta = brak.</param>
    /// <param name="plannedYear">Rok z planu kontenera: pusty = bez daty, null = data ze źródła.</param>
    public static List<KeyValuePair<string, string>> Complete(IEnumerable<KeyValuePair<string, string>> existing, string json,
                                                              string encoding, string sourceDate, string? plannedYear)
    {
        List<KeyValuePair<string, string>> tags = [.. existing];
        bool Has(string name) => tags.Any(t => t.Key.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (tags.Any(t => t.Key == EncodedBy && t.Value == AppInfo.Name))
        {
            tags.RemoveAll(t => t.Key is EncodedBy or Comment or Keywords);
        }

        if (!Has(Comment)) Add(Comment, Describe(json, encoding));
        if (!Has(Keywords)) Add(Keywords, KeywordsOf(json));
        if (!Has(EncodedBy)) Add(EncodedBy, AppInfo.Name);

        // Rok bez zmian zostawia dokładną datę źródła ("2018-05-06"); zmieniony albo usunięty zastępuje ją całą
        bool dateEdited = plannedYear is not null && plannedYear != YearOf(sourceDate);
        if (dateEdited) tags.RemoveAll(t => t.Key.ToUpperInvariant() is DateReleased or Date);
        if (!Has(DateReleased)) Add(DateReleased, dateEdited ? plannedYear! : sourceDate);
        return tags;

        void Add(string name, string value)
        {
            if (value.Length > 0) tags.Add(new(name, value));
        }
    }

    // ---------------------------------------------------------------------
    //  Data wydania
    // ---------------------------------------------------------------------

    /// <summary>
    /// Data wydania z metadanych pliku, tak jak jest zapisana ("2018", "2018-05-06"); pusta = brak.
    /// mkvmerge nie podaje jej w opisie pliku, a z MP4 w ogóle jej nie przenosi.
    /// </summary>
    public static async Task<string> ReadReleaseDateAsync(string ffmpegPath, string path, CancellationToken ct = default)
    {
        ProcessResult result = await ProcessRunner.CaptureAsync(ffmpegPath, MetadataArguments(path), ct).ConfigureAwait(false);
        if (result.ExitCode != 0) return "";

        List<KeyValuePair<string, string>> tags = ReadPairs(result.StdOut);
        return Value(DateReleased) ?? Value(Date) ?? "";

        string? Value(string name) =>
            tags.Where(t => t.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && t.Value.Trim().Length > 0)
                .Select(t => t.Value.Trim()).FirstOrDefault();
    }

    private static readonly Regex LeadingYear = new(@"^(?:1[89]|20)\d\d(?!\d)");

    /// <summary>Rok z daty zapisanej w metadanych ("2018-05-06" → "2018"); pusty, gdy to nie jest data.</summary>
    public static string YearOf(string date) => LeadingYear.Match(date) is { Success: true } m ? m.Value : "";

    /// <summary>Rok wpisany przez użytkownika: cztery cyfry (1800-2099) albo nic.</summary>
    public static bool IsValidYear(string year) => year.Length == 0 || (year.Length == 4 && YearOf(year) == year);

    // ---------------------------------------------------------------------
    //  Odczyt i zapis tagów
    // ---------------------------------------------------------------------

    /// <summary>Argumenty ffmpeg wypisujące metadane pliku w postaci dla <see cref="ParseMetadata"/>.</summary>
    public static IReadOnlyList<string> MetadataArguments(string path) => ["-v", "error", "-i", path, "-f", "ffmetadata", "-"];

    // Nazwa poziomu 50 (cały film), którą ffmpeg dopisuje, gdy plik podaje ją jawnie: "MOVIE/ENCODER"
    private static readonly Regex FilmLevel = new("^(?:MOVIE|EPISODE|CONCERT|ALBUM|OPERA)/");

    /// <summary>
    /// Tagi globalne z "ffmpeg -f ffmetadata". Null, gdy plik ma tagi ułożone w strukturę (osobne
    /// poziomy albo tagi zagnieżdżone, w nazwie "/") - spłaszczenie zgubiłoby jej część, więc takich nie ruszamy.
    /// </summary>
    public static List<KeyValuePair<string, string>>? ParseMetadata(string text)
    {
        List<KeyValuePair<string, string>> all = ReadPairs(text);
        if (all.Any(t => t.Key.Contains('/'))) return null;

        // Tytuł i program zapisujący ffmpeg bierze z nagłówka pliku, nie z tagów
        return [.. all.Where(t => t.Key is not ("title" or "encoder" or "creation_time"))
                      .Select(t => new KeyValuePair<string, string>(
                          t.Key switch { "performer" => "LEAD_PERFORMER", "track" => "PART_NUMBER", _ => t.Key }, t.Value))];
    }

    /// <summary>Wszystkie pary nazwa - wartość pliku (bez rozdziałów i strumieni).</summary>
    private static List<KeyValuePair<string, string>> ReadPairs(string text)
    {
        var tags = new List<KeyValuePair<string, string>>();
        // Znaki specjalne i koniec linii w wartości są poprzedzone ukośnikiem "\"
        foreach (Match line in Regex.Matches(text.Replace("\r\n", "\n"), @"^(?<line>(?:\\[\s\S]|[^\\\n])*)$", RegexOptions.Multiline))
        {
            string raw = line.Groups["line"].Value;
            if (raw.StartsWith('[')) break;   // rozdziały i strumienie
            Match pair = Regex.Match(raw, @"^(?<name>(?:\\[\s\S]|[^\\=])+)=(?<value>[\s\S]*)$");
            if (raw.StartsWith(';') || !pair.Success) continue;
            tags.Add(new(FilmLevel.Replace(Unescape(pair.Groups["name"].Value), ""), Unescape(pair.Groups["value"].Value)));
        }
        return tags;

        static string Unescape(string s) => Regex.Replace(s, @"\\([\s\S])", "$1");
    }

    /// <summary>Plik tagów dla mkvpropedit / mkvmerge.</summary>
    public static string ToXml(IEnumerable<KeyValuePair<string, string>> tags)
    {
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("Tags", new XElement("Tag", new XElement("Targets"),
                tags.Select(t => new XElement("Simple", new XElement("Name", t.Key), new XElement("String", Printable(t.Value)))))));
        return document.Declaration + "\n" + document;

        // XML nie przyjmuje znaków sterujących (poza tabulatorem i końcem linii)
        static string Printable(string s) =>
            s.Where(c => c is '\t' or '\n' or '\r' || !char.IsControl(c)).Aggregate(new StringBuilder(), (b, c) => b.Append(c)).ToString();
    }

    // ---------------------------------------------------------------------
    //  Numery ścieżek
    // ---------------------------------------------------------------------

    /// <summary>
    /// Opcje mkvpropedit dla ścieżek, których numer (TrackUID) Windows źle odczyta: traktuje go jak
    /// liczbę ze znakiem, więc numery od 2^63 w górę nie pasują mu do tagów i szybkości transmisji
    /// znikają ze Szczegółów. Numer jest losowy - dotyczy to połowy plików. mkvpropedit zmienia go
    /// także w tagach ścieżki.
    /// </summary>
    public static IReadOnlyList<string> TrackUidOptions(ContainerInfo file)
    {
        const ulong SignBit = 1UL << 63;
        HashSet<ulong> used = [.. file.Tracks.Select(t => t.Uid)];
        List<string> options = [];

        foreach (ContainerTrack track in file.Tracks.Where(t => t.Uid >= SignBit))
        {
            ulong uid = track.Uid & ~SignBit;
            while (uid == 0 || !used.Add(uid)) uid++;
            options.AddRange(["--edit", string.Create(CultureInfo.InvariantCulture, $"track:{track.Id + 1}"),   // mkvpropedit liczy od 1
                              "--set", string.Create(CultureInfo.InvariantCulture, $"track-uid={uid}")]);
        }
        return options;
    }
}
