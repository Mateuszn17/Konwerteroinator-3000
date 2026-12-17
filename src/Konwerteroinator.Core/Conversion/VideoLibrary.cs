using System.Text.RegularExpressions;
using Konwerteroinator.Core.Settings;

namespace Konwerteroinator.Core.Conversion;

/// <summary>Stan filmu w folderze roboczym.</summary>
public enum VideoFileStatus
{
    /// <summary>Bez ustawień - wymaga wybrania ustawień i zapisu.</summary>
    New,

    /// <summary>Ma własny folder i settings.txt - czeka w kolejce.</summary>
    Ready,

    /// <summary>Ma gotowy FINAL_*.mkv (także przeniesiony do folderu ukończonych plików).</summary>
    Done,
}

/// <summary>
/// Film znaleziony w folderze roboczym. Ścieżki plików pośrednich wynikają
/// z jego położenia: każdy film dostaje własny folder o swojej nazwie
/// (bez rozszerzenia) i tam powstają wszystkie pliki robocze.
/// </summary>
public sealed record VideoFile(string Path)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string BaseName => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string Extension => System.IO.Path.GetExtension(Path).ToLowerInvariant();

    public string SettingsPath => System.IO.Path.Combine(Directory, SettingsFile.FileName);
    public string FinalOutputPath => System.IO.Path.Combine(Directory, $"FINAL_{BaseName}.mkv");

    /// <summary>Czy film leży już we własnym folderze (nazwa folderu = nazwa filmu).</summary>
    public bool IsInOwnFolder =>
        System.IO.Path.GetFileName(Directory).Equals(BaseName, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Gotowy wynik konwersji (FINAL_*.mkv) i film, z którego powstał.</summary>
/// <param name="Source">Film źródłowy z tego samego folderu; null, gdy został usunięty albo przeniesiony.</param>
public sealed record FinishedVideo(string FinalPath, VideoFile? Source)
{
    /// <summary>Nazwa źródła, a bez niego - nazwa ukończonego pliku.</summary>
    public string Name => Source?.Name ?? System.IO.Path.GetFileName(FinalPath);
}

/// <summary>
/// Wyszukiwanie filmów w folderze roboczym i ustalanie ich stanu na
/// podstawie plików na dysku - ta sama reguła dla listy w oknie i dla kolejki.
/// </summary>
public static class VideoLibrary
{
    /// <summary>
    /// Obsługiwane kontenery wejściowe. Wynik zawsze trafia do MKV, więc
    /// źródło musi się jedynie dać odczytać przez ffmpeg i mkvmerge.
    /// </summary>
    public static readonly IReadOnlyList<string> VideoExtensions = [".mkv", ".mp4", ".ts", ".m2ts", ".mts", ".m2t", ".avi"];

    /// <summary>
    /// Kontenery trzymające HEVC już w formacie Annex B (strumienie
    /// transportowe). Dla nich NIE wolno używać filtra hevc_mp4toannexb -
    /// ffmpeg kończy się błędem "the input looks like it is Annex B already".
    /// MKV i MP4 trzymają HEVC w postaci hvcC, więc tam filtr jest wymagany.
    /// </summary>
    public static readonly IReadOnlyList<string> AnnexBExtensions = [".ts", ".m2ts", ".mts", ".m2t"];

    private static readonly Regex FinalMkvPattern = new(@"^FINAL_.*\.mkv", RegexOptions.IgnoreCase);
    private static readonly Regex FinalNamePattern = new(@"^FINAL_(.+)\.mkv$", RegexOptions.IgnoreCase);

    private static readonly EnumerationOptions WithSubfolders = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,   // foldery bez dostępu po prostu pomijamy
    };

    public static bool IsAnnexB(VideoFile file) => AnnexBExtensions.Contains(file.Extension);

    /// <summary>
    /// Wszystkie filmy w folderze i podfolderach, posortowane po ścieżce.
    /// Pomija wyniki pracy programu (transcoded_output.mkv, FINAL_*.mkv,
    /// wspólny folder ukończonych plików) oraz pliki i foldery ukryte.
    /// </summary>
    public static List<VideoFile> Scan(string rootDir)
    {
        return System.IO.Directory.EnumerateFiles(rootDir, "*", WithSubfolders)
            .Select(path => new VideoFile(path))
            .Where(f => VideoExtensions.Contains(f.Extension))
            .Where(f => !f.Name.Equals(WorkFiles.TranscodedMkv, StringComparison.OrdinalIgnoreCase))
            .Where(f => !FinalMkvPattern.IsMatch(f.Name))
            .Where(f => !FinishedFolder.Contains(rootDir, f.Path))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Ukończone pliki FINAL_*.mkv w folderze i podfolderach, każdy ze swoim
    /// źródłem, jeśli nadal leży obok. Pliki przeniesione do wspólnego folderu są pomijane.
    /// </summary>
    public static List<FinishedVideo> ScanFinished(string rootDir)
    {
        var finished = new List<FinishedVideo>();
        foreach (string path in System.IO.Directory.EnumerateFiles(rootDir, "FINAL_*.mkv", WithSubfolders))
        {
            Match name = FinalNamePattern.Match(Path.GetFileName(path));
            if (!name.Success || FinishedFolder.Contains(rootDir, path)) continue;

            string directory = Path.GetDirectoryName(path) ?? "";
            string? source = VideoExtensions.Select(extension => Path.Combine(directory, name.Groups[1].Value + extension))
                                            .FirstOrDefault(File.Exists);
            finished.Add(new FinishedVideo(path, source is null ? null : new VideoFile(source)));
        }
        return finished;
    }

    /// <summary>Stan filmu odczytany z dysku.</summary>
    public static VideoFileStatus GetStatus(VideoFile file)
    {
        if (!file.IsInOwnFolder) return VideoFileStatus.New;
        if (HasFinalMkv(file.Directory) || WasMovedOut(file)) return VideoFileStatus.Done;

        // Sam FINAL.hevc bez FINAL_*.mkv to przerwany mux (krok [9]) - plik
        // jest gotowy do wznowienia, a nie ukończony
        if (File.Exists(file.SettingsPath)) return VideoFileStatus.Ready;
        return VideoFileStatus.New;
    }

    /// <summary>Ukończony plik tego filmu został przeniesiony do wspólnego folderu.</summary>
    public static bool WasMovedOut(VideoFile file) =>
        File.Exists(Path.Combine(file.Directory, WorkFiles.MovedOutMarker)) && !HasFinalMkv(file.Directory);

    /// <summary>Filmy gotowe do konwersji, w kolejności kolejki.</summary>
    public static List<VideoFile> GetReadyFiles(string rootDir) =>
        Scan(rootDir).Where(f => GetStatus(f) == VideoFileStatus.Ready).ToList();

    /// <summary>
    /// Przenosi film do własnego folderu roboczego (rootDir\NazwaFilmu\),
    /// jeśli jeszcze w nim nie leży. Zwraca film z nowym położeniem.
    /// </summary>
    /// <exception cref="IOException">Docelowy plik już istnieje albo plik jest zablokowany.</exception>
    public static VideoFile MoveToOwnFolder(VideoFile file, string rootDir)
    {
        if (file.IsInOwnFolder) return file;

        string newDir = Path.Combine(rootDir, file.BaseName);
        System.IO.Directory.CreateDirectory(newDir);

        string newPath = Path.Combine(newDir, file.Name);
        File.Move(file.Path, newPath);
        return new VideoFile(newPath);
    }

    private static bool HasFinalMkv(string directory) =>
        System.IO.Directory.Exists(directory) &&
        System.IO.Directory.EnumerateFiles(directory, "FINAL_*.mkv").Any();
}
