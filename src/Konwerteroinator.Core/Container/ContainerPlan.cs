using System.Text.Json.Serialization;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Ścieżka audio albo napisów w planie kontenera: skąd pochodzi, czy trafia
/// do wyniku i z jakimi właściwościami.
/// </summary>
public sealed record PlannedTrack
{
    /// <summary>Plik ze ścieżką: pusty = film źródłowy, inaczej pełna ścieżka dodanego pliku.</summary>
    public string File { get; init; } = "";

    /// <summary>Numer ścieżki w swoim pliku (numeracja mkvmerge).</summary>
    public int Id { get; init; }

    public TrackKind Kind { get; init; }

    /// <summary>Kodek - do kontroli, czy plan pasuje do pliku, i do dziennika.</summary>
    public string Codec { get; init; } = "";

    /// <summary>false = ścieżka jest usuwana.</summary>
    public bool Keep { get; init; } = true;

    public string Language { get; init; } = TrackLanguages.Undetermined;
    public string Name { get; init; } = "";
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }

    /// <summary>Ścieżka z dodanego pliku, a nie z filmu.</summary>
    [JsonIgnore]
    public bool IsExternal => File.Length > 0;
}

/// <summary>Załącznik filmu i decyzja, czy zostaje.</summary>
public sealed record PlannedAttachment
{
    public int Id { get; init; }
    public string FileName { get; init; } = "";
    public bool Keep { get; init; } = true;
}

/// <summary>
/// Plan zawartości pliku wynikowego - odpowiednik ustawień z mkvtoolnix GUI.
/// Wideo zawsze jest jedno (nowe HEVC z kroku [8]) i stoi na początku; za nim
/// ścieżki z <see cref="Tracks"/> w podanej kolejności. Brak planu (null
/// w ustawieniach) oznacza przepisanie audio, napisów, rozdziałów
/// i załączników ze źródła bez zmian.
/// </summary>
public sealed record ContainerPlan
{
    /// <summary>Wersja formatu container.json.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>Tytuł pliku wynikowego; pusty = bez tytułu.</summary>
    public string Title { get; init; } = "";

    /// <summary>Rok wydania; pusty = bez roku, null = jak w źródle.</summary>
    public string? Year { get; init; }

    public bool KeepChapters { get; init; } = true;

    /// <summary>Język nowej ścieżki wideo.</summary>
    public string VideoLanguage { get; init; } = TrackLanguages.Undetermined;

    /// <summary>Nazwa nowej ścieżki wideo; pusta = bez nazwy.</summary>
    public string VideoName { get; init; } = "";

    /// <summary>Audio i napisy (ze źródła i z dodanych plików) w kolejności w wyniku.</summary>
    public IReadOnlyList<PlannedTrack> Tracks { get; init; } = [];

    public IReadOnlyList<PlannedAttachment> Attachments { get; init; } = [];

    /// <summary>Ścieżki, które trafią do wyniku, w kolejności.</summary>
    [JsonIgnore]
    public IEnumerable<PlannedTrack> KeptTracks => Tracks.Where(t => t.Keep);

    /// <summary>
    /// Plan startowy: wszystko zostaje z dotychczasowymi właściwościami - wynik
    /// byłby taki sam jak przy przepisaniu bez zmian.
    /// </summary>
    public static ContainerPlan FromContainer(ContainerInfo info)
    {
        ContainerTrack? video = info.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video);
        return new ContainerPlan
        {
            Title = info.Title,
            Year = info.Year,
            KeepChapters = true,
            VideoLanguage = video?.Language ?? TrackLanguages.Undetermined,
            VideoName = video?.Name ?? "",
            Tracks = [.. info.AudioAndSubtitles.Select(t => FromTrack(t, file: ""))],
            Attachments = [.. info.Attachments.Select(a => new PlannedAttachment { Id = a.Id, FileName = a.FileName })],
        };
    }

    /// <summary>Ścieżka planu z właściwościami ścieżki pliku.</summary>
    public static PlannedTrack FromTrack(ContainerTrack track, string file) => new()
    {
        File = file,
        Id = track.Id,
        Kind = track.Kind,
        Codec = track.Codec,
        Keep = true,
        Language = track.Language,
        Name = track.Name,
        IsDefault = track.IsDefault,
        IsForced = track.IsForced,
    };

    /// <summary>
    /// Sprawdza, czy plan da się wykonać: pasuje do pliku źródłowego
    /// (<see cref="FindSourceProblem"/>), a dodane pliki są na dysku. Zwraca
    /// opis problemu albo null, gdy wszystko się zgadza.
    /// </summary>
    public string? FindProblem(ContainerInfo source) => FindSourceProblem(source) ?? FindMissingFile() ?? FindYearProblem();

    private string? FindYearProblem() =>
        Year is null || FileTags.IsValidYear(Year) ? null : string.Format(Strings.Error_ContainerYear, Year);

    /// <summary>
    /// Czy plan pasuje do pliku źródłowego: każda ścieżka filmu z planu
    /// istnieje w pliku (ten sam numer, rodzaj i kodek), plik nie ma ścieżek
    /// spoza planu, a załączniki z planu są w pliku.
    /// </summary>
    public string? FindSourceProblem(ContainerInfo source)
    {
        List<PlannedTrack> fromSource = [.. Tracks.Where(t => !t.IsExternal)];
        foreach (PlannedTrack planned in fromSource)
        {
            bool exists = source.Tracks.Any(t => t.Id == planned.Id && t.Kind == planned.Kind && t.Codec == planned.Codec);
            if (!exists) return string.Format(Strings.Error_ContainerTrackMissing, planned.Id, planned.Codec);
        }
        if (source.AudioAndSubtitles.Count() != fromSource.Count)
        {
            return Strings.Error_ContainerLayoutChanged;
        }

        foreach (PlannedAttachment attachment in Attachments)
        {
            if (!source.Attachments.Any(a => a.Id == attachment.Id))
            {
                return string.Format(Strings.Error_ContainerAttachmentMissing, attachment.FileName);
            }
        }
        return null;
    }

    /// <summary>Pierwszy dodany plik (z zachowanymi ścieżkami), którego nie ma na dysku; null = wszystkie są.</summary>
    public string? FindMissingFile()
    {
        string? missing = Tracks.Where(t => t.IsExternal && t.Keep).Select(t => t.File).Distinct()
                                .FirstOrDefault(f => !System.IO.File.Exists(f));
        return missing is null ? null : string.Format(Strings.Error_ContainerFileMissing, missing);
    }

    /// <summary>
    /// Czy dwa pliki mają ten sam układ ścieżek audio i napisów (numery,
    /// rodzaje, kodeki, języki) - np. kolejne odcinki tego samego wydania.
    /// Tylko wtedy plan jednego pliku ma sens dla drugiego.
    /// </summary>
    public static bool SameLayout(ContainerInfo a, ContainerInfo b) =>
        a.AudioAndSubtitles.Select(LayoutKey).SequenceEqual(b.AudioAndSubtitles.Select(LayoutKey));

    private static (int, TrackKind, string, string) LayoutKey(ContainerTrack t) => (t.Id, t.Kind, t.Codec, t.Language);

    /// <summary>
    /// Plan dla innego pliku o tym samym układzie ścieżek ("Zastosuj dla
    /// wszystkich"). Decyzje o ścieżkach filmu przechodzą 1:1. Nie przechodzą
    /// dodane pliki (należą do konkretnego filmu). O tytule i roku decyduje
    /// użytkownik: przeniesione (także puste - wtedy znikają) albo własne drugiego pliku.
    /// Załączniki są dopasowywane po nazwie: usunięte zostają te o nazwach
    /// usuniętych w pierwszym pliku. Zwraca null, gdy układ jest inny.
    /// </summary>
    /// <param name="planSource">Plik, dla którego powstał ten plan.</param>
    /// <param name="includeTitle">Tytuł z tego planu zamiast własnego tytułu drugiego pliku.</param>
    /// <param name="includeYear">Rok z tego planu zamiast własnego roku drugiego pliku.</param>
    public ContainerPlan? AdaptTo(ContainerInfo planSource, ContainerInfo target, bool includeTitle, bool includeYear)
    {
        if (!SameLayout(planSource, target)) return null;

        var removedNames = new HashSet<string>(Attachments.Where(a => !a.Keep).Select(a => a.FileName),
                                               StringComparer.OrdinalIgnoreCase);

        return this with
        {
            Title = includeTitle ? Title : target.Title,
            Year = includeYear ? Year ?? planSource.Year : target.Year,
            Tracks = [.. Tracks.Where(t => !t.IsExternal)],
            Attachments = [.. target.Attachments.Select(a => new PlannedAttachment
            {
                Id = a.Id,
                FileName = a.FileName,
                Keep = !removedNames.Contains(a.FileName),
            })],
        };
    }
}
