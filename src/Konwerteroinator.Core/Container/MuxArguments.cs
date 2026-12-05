using System.Globalization;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Argumenty mkvmerge dla kroku [9]. Opcje stojące przed nazwą pliku
/// dotyczą tylko tego pliku; numery plików w --track-order wynikają
/// z kolejności na liście: 0 = film źródłowy, 1 = nowe wideo, 2+ = dodane pliki.
/// </summary>
public static class MuxArguments
{
    private const int SourceFile = 0;
    private const int VideoFile = 1;

    /// <param name="sourcePath">Film źródłowy - z niego pochodzą audio, napisy, rozdziały i załączniki.</param>
    /// <param name="videoPath">Nowy strumień wideo (FINAL.hevc).</param>
    /// <param name="videoTrackOptions">Dodatkowe opcje ścieżki wideo, np. metadane HDR dla NVENC.</param>
    /// <param name="plan">Plan kontenera; null = audio, napisy, rozdziały i załączniki bez zmian.</param>
    public static List<string> Build(string sourcePath, string videoPath, string outputPath,
                                     IReadOnlyList<string> videoTrackOptions, ContainerPlan? plan)
    {
        // --output-charset: komunikaty mkvmerge w UTF-8, żeby polskie znaki
        // w dzienniku nie zamieniały się w krzaki
        List<string> args = ["--output-charset", "UTF-8", "--output", outputPath];

        if (plan is null)
        {
            // Wszystko poza wideo ze źródła, potem nowe wideo. mkvmerge sam
            // stawia ścieżkę wideo na początku pliku wynikowego.
            args.AddRange(["--no-video", sourcePath]);
            args.AddRange(videoTrackOptions);
            args.Add(videoPath);
            return args;
        }

        // Pusty tytuł też jest przekazywany - usuwa tytuł przejęty ze źródła
        args.AddRange(["--title", plan.Title]);

        // ----- Plik 0: film źródłowy (bez starego wideo) -----
        List<PlannedTrack> fromSource = [.. plan.KeptTracks.Where(t => !t.IsExternal)];
        args.Add("--no-video");
        AddTrackSelection(args, fromSource);
        if (!plan.KeepChapters) args.Add("--no-chapters");

        List<int> keptAttachments = [.. plan.Attachments.Where(a => a.Keep).Select(a => a.Id)];
        if (keptAttachments.Count == 0) args.Add("--no-attachments");
        else if (keptAttachments.Count < plan.Attachments.Count) args.AddRange(["--attachments", JoinIds(keptAttachments)]);

        foreach (PlannedTrack track in fromSource) AddTrackProperties(args, track);
        args.Add(sourcePath);

        // ----- Plik 1: nowe wideo -----
        args.AddRange(videoTrackOptions);
        args.AddRange(["--language", $"0:{plan.VideoLanguage}", "--track-name", $"0:{plan.VideoName}"]);
        args.Add(videoPath);

        // ----- Pliki 2+: dodane pliki, w kolejności pierwszego wystąpienia w planie -----
        var trackOrder = new List<string> { $"{VideoFile}:0" };
        var fileIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (IGrouping<string, PlannedTrack> external in plan.KeptTracks.Where(t => t.IsExternal).GroupBy(t => t.File))
        {
            fileIndex[external.Key] = VideoFile + 1 + fileIndex.Count;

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
