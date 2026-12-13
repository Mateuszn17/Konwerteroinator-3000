namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Ścieżki dłuższe niż klasyczny limit Windows (MAX_PATH = 260 znaków z końcowym zerem)
/// dla narzędzi, które same sobie z nimi nie radzą.
/// <para>
/// Ścieżka rośnie przy zapisie ustawień: film trafia do folderu o swojej nazwie, więc długa
/// nazwa pojawia się w ścieżce dwa razy (np. nazwy wydań z sieci, ponad 100 znaków każda).
/// ffmpeg, mkvmerge, dovi_tool i hdr10plus_tool obsługują takie ścieżki same, a MediaInfo
/// zwraca wtedy pusty raport - konwersja kończyła się niejasnym błędem "brak sekcji media".
/// </para>
/// </summary>
public static class LongPath
{
    /// <summary>Najdłuższa ścieżka, którą obsłuży każdy program (MAX_PATH bez końcowego zera).</summary>
    public const int ClassicLimit = 259;

    /// <summary>
    /// Ścieżka w postaci rozszerzonej (<c>\\?\C:\...</c>, dla udziałów sieciowych
    /// <c>\\?\UNC\serwer\udział\...</c>), gdy przekracza klasyczny limit; krótsza zostaje bez zmian.
    /// Prefiks <c>\\?\</c> każe Windows przekazać ścieżkę do systemu plików bez sprawdzania
    /// długości - musi być wtedy bezwzględna i bez <c>.</c> / <c>..</c>, stąd GetFullPath.
    /// </summary>
    public static string ForLegacyTool(string path)
    {
        if (path.Length <= ClassicLimit || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;

        string full = Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + full[2..]
            : @"\\?\" + full;
    }
}
