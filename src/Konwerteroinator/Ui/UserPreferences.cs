using System.IO;
using Konwerteroinator.Core;

namespace Konwerteroinator.Ui;

/// <summary>
/// Drobne ustawienia programu zapamiętywane między uruchomieniami: ostatni
/// folder roboczy, język i widok sekcji w KONWERSJI (animacja / dziennik).
/// Plik leży w profilu użytkownika: %LOCALAPPDATA%\Konwerteroinator 3000\preferences.txt (klucz=wartość),
/// a w wydaniu portable - w folderze programu (<see cref="PortableMode"/>).
/// Błąd odczytu lub zapisu nie przeszkadza w pracy - wtedy po prostu nic
/// nie zostaje zapamiętane.
/// </summary>
internal static class UserPreferences
{
    private const string FolderKey = "last_folder";
    private const string LanguageKey = "language";
    private const string ConversionViewKey = "conversion_view";
    private const string FileName = "preferences.txt";

    private static string FilePath => PortableMode.IsActive
        ? Path.Combine(AppContext.BaseDirectory, FileName)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, FileName);

    public static string LoadLastFolder() => Get(FolderKey);

    public static void SaveLastFolder(string folder) => Set(FolderKey, folder);

    /// <summary>Kod wybranego języka ("pl", "en"); "" = nie wybrano, decyduje język Windows.</summary>
    public static string LoadLanguage() => Get(LanguageKey);

    public static void SaveLanguage(string code) => Set(LanguageKey, code);

    public const string ConversionViewAnimation = "animation";
    public const string ConversionViewLog = "log";

    /// <summary>Widok sekcji w KONWERSJI: animacja etapu albo dziennik; "" = domyślny (animacja).</summary>
    public static string LoadConversionView() => Get(ConversionViewKey);

    public static void SaveConversionView(string view) => Set(ConversionViewKey, view);

    private static string Get(string key) => ReadAll().GetValueOrDefault(key, "");

    /// <summary>Zmienia jeden klucz, pozostałe zostają bez zmian.</summary>
    private static void Set(string key, string value)
    {
        Dictionary<string, string> all = ReadAll();
        all[key] = value;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, all.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, string> ReadAll()
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (string line in File.ReadLines(FilePath))
            {
                int i = line.IndexOf('=');
                if (i > 0) all[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return all;
    }
}
