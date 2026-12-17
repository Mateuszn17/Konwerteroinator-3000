using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Conversion;

/// <summary>
/// Wspólny folder na ukończone pliki w folderze roboczym ("Przekonwertowane",
/// po angielsku "Converted"). Użytkownik wyciąga do niego FINAL_*.mkv
/// z folderów poszczególnych filmów, a program pomija go przy skanowaniu.
/// <para>
/// Nazwa zależy od języka programu, ale rozpoznawane są nazwy we wszystkich
/// językach: folder utworzony po polsku jest pomijany (i dalej używany) także
/// po przełączeniu na angielski.
/// </para>
/// </summary>
public static class FinishedFolder
{
    /// <summary>Nazwy folderu we wszystkich językach programu.</summary>
    private static readonly HashSet<string> Names = new(
        Languages.All.Select(language => Languages.Get(nameof(Strings.Finished_FolderName), language)),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Ścieżka folderu dla podanego folderu roboczego: istniejący (w bieżącym
    /// języku, a potem w dowolnym innym), a gdy żadnego nie ma - nowy w bieżącym języku.
    /// </summary>
    public static string PathFor(string rootDir)
    {
        string current = Path.Combine(rootDir, Strings.Finished_FolderName);
        if (Directory.Exists(current)) return current;
        return Names.Select(name => Path.Combine(rootDir, name)).FirstOrDefault(Directory.Exists) ?? current;
    }

    /// <summary>
    /// Czy plik leży w folderze ukończonych - na dowolnej głębokości, bo folderem
    /// roboczym mógł wcześniej być któryś z podfolderów.
    /// </summary>
    public static bool Contains(string rootDir, string path)
    {
        string? directory = Path.GetDirectoryName(Path.GetRelativePath(rootDir, path));
        return directory is not null && directory.Split(Path.DirectorySeparatorChar).Any(Names.Contains);
    }

    /// <summary>
    /// Przenosi ukończony plik do wspólnego folderu i zwraca jego nową ścieżkę.
    /// Istniejącego pliku nie nadpisuje - nowy dostaje numer, np. "FINAL_Film (2).mkv".
    /// Przy źródle zostaje znacznik (<see cref="WorkFiles.MovedOutMarker"/>),
    /// a folder, w którym nic już nie zostało, jest usuwany.
    /// </summary>
    /// <exception cref="IOException">Plik jest otwarty w innym programie albo nie da się go zapisać.</exception>
    /// <exception cref="UnauthorizedAccessException">Brak uprawnień do folderu.</exception>
    public static string MoveIn(FinishedVideo video, string rootDir)
    {
        string folder = PathFor(rootDir);
        Directory.CreateDirectory(folder);
        string target = FreePath(folder, Path.GetFileName(video.FinalPath));

        // Znacznik przed przeniesieniem: gdyby powstawał po nim i się nie udał,
        // źródło wróciłoby na listę jako nowe i mogłoby zostać przekonwertowane drugi raz
        string? marker = video.Source is VideoFile source ? Path.Combine(source.Directory, WorkFiles.MovedOutMarker) : null;
        if (marker is not null) File.WriteAllText(marker, $"moved_to={target}\r\n");
        try
        {
            File.Move(video.FinalPath, target);
        }
        catch
        {
            if (marker is not null) File.Delete(marker);
            throw;
        }

        RemoveIfEmpty(Path.GetDirectoryName(video.FinalPath), rootDir);
        return target;
    }

    private static string FreePath(string folder, string fileName)
    {
        string path = Path.Combine(folder, fileName);
        for (int n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)} ({n}){Path.GetExtension(fileName)}");
        }
        return path;
    }

    /// <summary>Usuwa pusty folder po filmie. Niepowodzenie nie jest błędem - plik jest już przeniesiony.</summary>
    private static void RemoveIfEmpty(string? directory, string rootDir)
    {
        if (directory is null || Path.GetRelativePath(rootDir, directory) == ".") return;
        try
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
