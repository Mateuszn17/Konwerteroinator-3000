using System.IO;

namespace Konwerteroinator.Ui;

/// <summary>
/// Wydanie portable (scripts\make-portable.ps1): w folderze głównym leży
/// program startowy "Konwerteroinator 3000.exe" i filmy do konwersji,
/// a program z narzędziami w podfolderze "Application data". Znacznikiem
/// jest plik <see cref="MarkerFileName"/> obok Konwerteroinator.exe - działa
/// też wtedy, gdy ktoś uruchomi program z podfolderu bezpośrednio.
/// <para>
/// W trybie portable folderem roboczym na start jest zawsze folder główny,
/// a preferencje (język) zapisują się w folderze programu, nie w profilu
/// użytkownika - cały program da się przenieść razem z folderem.
/// </para>
/// </summary>
internal static class PortableMode
{
    public const string MarkerFileName = "portable.txt";

    /// <summary>Folder główny wydania portable; null = zwykła instalacja albo uruchomienie z Visual Studio.</summary>
    public static string? RootFolder { get; } = DetectRootFolder();

    public static bool IsActive => RootFolder is not null;

    private static string? DetectRootFolder()
    {
        string programFolder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (!File.Exists(Path.Combine(programFolder, MarkerFileName))) return null;
        return Path.GetDirectoryName(programFolder);
    }
}
