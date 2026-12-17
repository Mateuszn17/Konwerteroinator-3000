using System.Globalization;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Argumenty mkvmerge dla kroku [9]. Opcje stojące przed nazwą pliku
/// dotyczą tylko tego pliku; numery plików w --track-order wynikają
/// z kolejności na liście: 0 = film źródłowy, 1 = nowe wideo (jeśli jest), dalej dodane pliki.
/// </summary>
public static class MuxArguments
{
    private const int SourceFile = 0;
    private const int VideoFile = 1;

    /// <summary>Opóźnienie ścieżki o podaną liczbę ms (stawiane przed nazwą pliku, w którym leży ścieżka).</summary>
    public static IReadOnlyList<string> Delay(int trackId, long milliseconds) =>
        ["--sync", string.Create(CultureInfo.InvariantCulture, $"{trackId}:{milliseconds}")];

    /// <summary>
    /// Mux bez nowego wideo: obraz prosto ze źródła, reszta bez zmian albo według planu.
    /// </summary>
    /// <param name="videoId">Numer ścieżki wideo w źródle.</param>
    /// <param name="sourceOptions">Dodatkowe opcje ścieżek źródła, np. <see cref="Delay"/>.</param>
    public static List<string> BuildRemux(string sourcePath, int videoId, string outputPath,
                                          IReadOnlyList<string> sourceOptions, ContainerPlan? plan) =>
        Build(sourcePath, null, outputPath, [], plan, sourceOptions, videoId);

    /// <param name="sourcePath">Film źródłowy - z niego pochodzą audio, napisy, rozdziały i załączniki.</param>
    /// <param name="videoPath">Nowy strumień wideo (FINAL.hevc).</param>
    /// <param name="videoTrackOptions">Dodatkowe opcje ścieżki wideo, np. metadane HDR dla NVENC.</param>
    /// <param name="plan">Plan kontenera; null = audio, napisy, rozdziały i załączniki bez zmian.</param>
    /// <param name="sourceOptions">Dodatkowe opcje ścieżek źródła, np. <see cref="Delay"/>.</param>
    public static List<string> Build(string sourcePath, string videoPath, string outputPath,
                                     IReadOnlyList<string> videoTrackOptions, ContainerPlan? plan,
                                     IReadOnlyList<string>? sourceOptions = null) =>
        Build(sourcePath, videoPath, outputPath, videoTrackOptions, plan, sourceOptions ?? [], videoId: 0);

    /// <param name="videoPath">Nowy strumień wideo; null = wideo <paramref name="videoId"/> ze źródła.</param>
    private static List<string> Build(string sourcePath, string? videoPath, string outputPath,
                                      IReadOnlyList<string> videoTrackOptions, ContainerPlan? plan,
                                      IReadOnlyList<string> sourceOptions, int videoId)
    {
        // --output-charset: komunikaty mkvmerge w UTF-8, żeby polskie znaki
        // w dzienniku nie zamieniały się w krzaki
        List<string> args = ["--output-charset", "UTF-8", "--output", outputPath];

        if (plan is null)
        {
            // Wszystko poza wideo ze źródła, potem nowe wideo. mkvmerge sam
            // stawia ścieżkę wideo na początku pliku wynikowego.
            if (videoPath is not null) args.Add("--no-video");
            args.AddRange(sourceOptions);
            args.Add(sourcePath);
            args.AddRange(videoTrackOptions);
            if (videoPath is not null) args.Add(videoPath);
            return args;
        }

        // Pusty tytuł też jest przekazywany - usuwa tytuł przejęty ze źródła
        args.AddRange(["--title", plan.Title]);

        string[] videoProperties = ["--language", $"{videoId}:{plan.VideoLanguage}", "--track-name", $"{videoId}:{plan.VideoName}"];

        // ----- Plik 0: film źródłowy (bez starego wideo, jeśli jest nowe) -----
        List<PlannedTrack> fromSource = [.. plan.KeptTracks.Where(t => !t.IsExternal)];
        if (videoPath is not null) args.Add("--no-video");
        else args.AddRange(videoProperties);
        AddTrackSelection(args, fromSource);
        if (!plan.KeepChapters) args.Add("--no-chapters");

        List<int> keptAttachments = [.. plan.Attachments.Where(a => a.Keep).Select(a => a.Id)];
        if (keptAttachments.Count == 0) args.Add("--no-attachments");
        else if (keptAttachments.Count < plan.Attachments.Count) args.AddRange(["--attachments", JoinIds(keptAttachments)]);

        foreach (PlannedTrack track in fromSource) AddTrackProperties(args, track);
        args.AddRange(sourceOptions);
        args.Add(sourcePath);

        // ----- Plik 1: nowe wideo -----
        int files = 1;
        if (videoPath is not null)
        {
            args.AddRange(videoTrackOptions);
            args.AddRange(videoProperties);
            args.Add(videoPath);
            files++;
        }

        // ----- Kolejne: dodane pliki, w kolejności pierwszego wystąpienia w planie -----
        var trackOrder = new List<string> { $"{(videoPath is null ? SourceFile : VideoFile)}:{videoId}" };
        var fileIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (IGrouping<string, PlannedTrack> external in plan.KeptTracks.Where(t => t.IsExternal).GroupBy(t => t.File))
        {
            fileIndex[external.Key] = files++;

            // Z dodanego pliku tylko wybrane audio i napisy - bez wideo, rozdziałów,
            // załączników i tagów globalnych, które należą do tamtego pliku
            args.AddRange(["--no-video", "--no-chapters", "--no-attachments", "--no-global-tags"]);
            AddTrackSelection(args, [.. external]);
            foreach (PlannedTrack track in external) AddTrackProperties(args, track);
            args.Add(external.Key);
        }

        foreach (PlannedTrack track in plan.KeptTracks)
        {
            int file = track.IsExternal ? fileIndex[track.File] : SourceFile;
            trackOrder.Add($"{file}:{track.Id.ToString(CultureInfo.InvariantCulture)}");
        }
        args.AddRange(["--track-order", string.Join(",", trackOrder)]);
        return args;
    }

    /// <summary>Wybór ścieżek audio i napisów pliku; rodzaj bez żadnej ścieżki jest wyłączany.</summary>
    private static void AddTrackSelection(List<string> args, IReadOnlyList<PlannedTrack> kept)
    {
        List<int> audio = [.. kept.Where(t => t.Kind == TrackKind.Audio).Select(t => t.Id)];
        List<int> subtitles = [.. kept.Where(t => t.Kind == TrackKind.Subtitles).Select(t => t.Id)];

        if (audio.Count > 0) args.AddRange(["--audio-tracks", JoinIds(audio)]);
        else args.Add("--no-audio");

        if (subtitles.Count > 0) args.AddRange(["--subtitle-tracks", JoinIds(subtitles)]);
        else args.Add("--no-subtitles");
    }

    /// <summary>
    /// Wszystkie właściwości podawane jawnie - wynik nie zależy od tego, co
    /// mkvmerge przyjąłby domyślnie. Pusta nazwa ("1:") usuwa nazwę ścieżki.
    /// </summary>
    private static void AddTrackProperties(List<string> args, PlannedTrack track)
    {
        string id = track.Id.ToString(CultureInfo.InvariantCulture);
        args.AddRange(["--language", $"{id}:{track.Language}"]);
        args.AddRange(["--track-name", $"{id}:{track.Name}"]);
        args.AddRange(["--default-track-flag", $"{id}:{YesNo(track.IsDefault)}"]);
        args.AddRange(["--forced-display-flag", $"{id}:{YesNo(track.IsForced)}"]);
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string JoinIds(IEnumerable<int> ids) =>
        string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
}
