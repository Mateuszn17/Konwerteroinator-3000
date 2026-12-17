using System.Globalization;
using System.Text.Json;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Container;

/// <summary>Rodzaj ścieżki. Nazwa trafia do container.json ("audio", "subtitles").</summary>
public enum TrackKind
{
    Video,
    Audio,
    Subtitles,
}

/// <summary>
/// Ścieżka pliku według mkvmerge. <see cref="Id"/> to numer, którym
/// posługują się opcje mkvmerge (--audio-tracks 1,3, --language 1:pol).
/// </summary>
public sealed record ContainerTrack
{
    public int Id { get; init; }
    public TrackKind Kind { get; init; }

    /// <summary>Kodek w nazewnictwie mkvmerge, np. "E-AC-3", "SubRip/SRT", "HDMV PGS".</summary>
    public string Codec { get; init; } = "";

    /// <summary>Kod języka Matroski (ISO 639-2, np. "pol"); "und" = nieokreślony.</summary>
    public string Language { get; init; } = TrackLanguages.Undetermined;

    public string Name { get; init; } = "";
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }

    /// <summary>Liczba kanałów audio; null dla wideo i napisów.</summary>
    public int? Channels { get; init; }

    /// <summary>Częstotliwość próbkowania audio w Hz.</summary>
    public int? SamplingRate { get; init; }

    /// <summary>Wymiary obrazu, np. "1920x1080" - tylko wideo.</summary>
    public string? Dimensions { get; init; }

    /// <summary>
    /// Czas jednej klatki w nanosekundach, jaki mkvmerge przyjmuje dla ścieżki wideo
    /// (z kontenera albo, dla surowego HEVC, z nagłówka strumienia); null = nieznany.
    /// </summary>
    public long? DefaultDurationNs { get; init; }

    /// <summary>Niepowtarzalny numer ścieżki (TrackUID) - po nim tagi w pliku wskazują ścieżkę; 0 = brak.</summary>
    public ulong Uid { get; init; }

    /// <summary>Napisy tekstowe (SRT, ASS) - w odróżnieniu od obrazkowych (PGS, VobSub).</summary>
    public bool IsTextSubtitles { get; init; }

    /// <summary>
    /// Rozmiar danych ścieżki w bajtach; null = nieznany. Pochodzi z tagów
    /// statystyk kontenera (zapisuje je mkvmerge i MakeMKV) albo z pomiaru
    /// (<see cref="StreamSizeMeter"/>).
    /// </summary>
    public long? SizeBytes { get; init; }
}

/// <summary>Załącznik pliku MKV - zwykle czcionka do napisów ASS albo okładka.</summary>
public sealed record ContainerAttachment
{
    public int Id { get; init; }
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "";
    public long SizeBytes { get; init; }
}

/// <summary>
/// Zawartość kontenera: ścieżki, załączniki, rozdziały i tytuł - wynik
/// "mkvmerge -J". To ten sam program, który składa plik wynikowy w kroku [9],
/// więc numery ścieżek na pewno się zgadzają.
/// </summary>
public sealed record ContainerInfo
{
    public string Path { get; init; } = "";
    public long FileSizeBytes { get; init; }

    /// <summary>Długość w sekundach; null, gdy kontener jej nie podaje (np. TS).</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>Tytuł pliku (segment title Matroski); pusty = brak.</summary>
    public string Title { get; init; } = "";

    /// <summary>
    /// Data wydania tak, jak jest zapisana w pliku ("2018", "2018-05-06"); pusta = brak. mkvmerge jej
    /// nie podaje - wypełnia ją ten, kto jej potrzebuje (<see cref="FileTags.ReadReleaseDateAsync"/>).
    /// </summary>
    public string ReleaseDate { get; init; } = "";

    /// <summary>Rok wydania; pusty = brak.</summary>
    public string Year => FileTags.YearOf(ReleaseDate);

    public IReadOnlyList<ContainerTrack> Tracks { get; init; } = [];
    public IReadOnlyList<ContainerAttachment> Attachments { get; init; } = [];

    /// <summary>Liczba rozdziałów (0 = plik bez rozdziałów).</summary>
    public int ChapterCount { get; init; }

    /// <summary>Rozmiar głównej ścieżki wideo; null = nieznany.</summary>
    public long? VideoBytes => Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video)?.SizeBytes;

    /// <summary>Choć jedna ścieżka nie ma znanego rozmiaru - potrzebny pomiar.</summary>
    public bool HasUnknownSizes => Tracks.Any(t => t.SizeBytes is null);

    /// <summary>Ścieżki audio i napisów - te, którymi steruje plan kontenera.</summary>
    public IEnumerable<ContainerTrack> AudioAndSubtitles => Tracks.Where(t => t.Kind != TrackKind.Video);

    /// <summary>
    /// Uruchamia "mkvmerge -J" i zwraca zawartość kontenera.
    /// </summary>
    /// <exception cref="ToolFailedException">mkvmerge nie zadziałał.</exception>
    /// <exception cref="InvalidDataException">mkvmerge nie rozpoznał pliku.</exception>
    public static async Task<ContainerInfo> IdentifyAsync(string mkvMergePath, string path, CancellationToken ct = default)
    {
        ProcessResult result = await ProcessRunner.CaptureAsync(mkvMergePath, ["-J", path], ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(result.StdOut))
        {
            throw new ToolFailedException(string.Format(Strings.Error_ContainerNoOutput, System.IO.Path.GetFileName(path)),
                                          result.ExitCode, result.StdErr);
        }

        ContainerInfo info = FromMkvMergeJson(result.StdOut, System.IO.Path.GetFileName(path));
        return (info with { Path = path, FileSizeBytes = new FileInfo(path).Length }).WithoutStaleSizes();
    }

    /// <summary>
    /// Odrzuca rozmiary z tagów, gdy ścieżki ważyłyby razem więcej niż cały plik.
    /// Film przycięty bez kodowania (np. ffmpeg -c copy) przepisuje tagi statystyk
    /// z pełnej wersji - takie rozmiary trzeba zmierzyć od nowa.
    /// </summary>
    internal ContainerInfo WithoutStaleSizes() =>
        Tracks.Sum(t => t.SizeBytes ?? 0) <= FileSizeBytes
            ? this
            : this with { Tracks = [.. Tracks.Select(t => t with { SizeBytes = null })] };

    /// <summary>
    /// Odczyt raportu "mkvmerge -J". Struktura:
    /// { "container": {...}, "tracks": [...], "attachments": [...], "chapters": [...] }.
    /// </summary>
    /// <param name="fileName">Nazwa pliku do komunikatu o błędzie.</param>
    /// <exception cref="InvalidDataException">Plik nierozpoznany albo nieobsługiwany.</exception>
    public static ContainerInfo FromMkvMergeJson(string json, string fileName = "")
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        JsonElement container = Child(root, "container");
        if (!Bool(container, "recognized") || !Bool(container, "supported"))
        {
            string reason = string.Join(" ", Items(root, "errors").Select(e => e.GetString()));
            throw new InvalidDataException(string.Format(Strings.Error_ContainerUnrecognized, fileName, reason).Trim());
        }

        JsonElement properties = Child(container, "properties");
        long? durationNs = Long(properties, "duration");

        return new ContainerInfo
        {
            Title = Text(properties, "title") ?? "",
            DurationSeconds = durationNs is long ns and > 0 ? ns / 1e9 : null,
            Tracks = [.. Items(root, "tracks").Select(ParseTrack).OfType<ContainerTrack>()],
            Attachments = [.. Items(root, "attachments").Select(ParseAttachment)],
            ChapterCount = Items(root, "chapters").Sum(c => (int)(Long(c, "num_entries") ?? 0)),
        };
    }

    /// <summary>Ścieżka z raportu; null dla rodzajów, których program nie obsługuje (np. menu DVD "buttons").</summary>
    private static ContainerTrack? ParseTrack(JsonElement t)
    {
        TrackKind? kind = Text(t, "type") switch
        {
            "video" => TrackKind.Video,
            "audio" => TrackKind.Audio,
            "subtitles" => TrackKind.Subtitles,
            _ => null,
        };
        if (kind is null) return null;

        JsonElement p = Child(t, "properties");
        return new ContainerTrack
        {
            Id = (int)(Long(t, "id") ?? 0),
            Kind = kind.Value,
            Codec = Text(t, "codec") ?? "",
            Language = TrackLanguages.Normalize(Text(p, "language")),
            Name = Text(p, "track_name") ?? "",
            IsDefault = Bool(p, "default_track"),
            IsForced = Bool(p, "forced_track"),
            Channels = (int?)Long(p, "audio_channels"),
            SamplingRate = (int?)Long(p, "audio_sampling_frequency"),
            Dimensions = Text(p, "pixel_dimensions"),
            DefaultDurationNs = Long(p, "default_duration"),
            Uid = Child(p, "uid") is { ValueKind: JsonValueKind.Number } uid && uid.TryGetUInt64(out ulong number) ? number : 0,
            IsTextSubtitles = Bool(p, "text_subtitles"),
            // Tag statystyk zapisywany przez mkvmerge/MakeMKV - jako tekst
            SizeBytes = Long(p, "tag_number_of_bytes"),
        };
    }

    private static ContainerAttachment ParseAttachment(JsonElement a) => new()
    {
        Id = (int)(Long(a, "id") ?? 0),
        FileName = Text(a, "file_name") ?? "",
        MimeType = Text(a, "content_type") ?? "",
        SizeBytes = Long(a, "size") ?? 0,
    };

    // ---------------------------------------------------------------------
    //  Odczyt pól JSON odporny na brakujące wartości
    // ---------------------------------------------------------------------

    private static JsonElement Child(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) ? v : default;

    private static IEnumerable<JsonElement> Items(JsonElement e, string name)
    {
        JsonElement array = Child(e, name);
        return array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];
    }

    private static string? Text(JsonElement e, string name)
    {
        JsonElement v = Child(e, name);
        return v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static bool Bool(JsonElement e, string name) => Child(e, name).ValueKind == JsonValueKind.True;

    /// <summary>Liczba zapisana jako liczba albo tekst (tagi Matroski mkvmerge podaje tekstem).</summary>
    private static long? Long(JsonElement e, string name)
    {
        JsonElement v = Child(e, name);
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out long n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long n) => n,
            _ => null,
        };
    }
}
