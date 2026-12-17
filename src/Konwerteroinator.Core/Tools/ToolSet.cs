namespace Konwerteroinator.Core.Tools;

/// <summary>Programy zewnętrzne, z których korzysta konwersja.</summary>
public enum Tool
{
    Ffmpeg,
    MediaInfo,
    MkvMerge,
    MkvPropEdit,
    DoviTool,
    Hdr10PlusTool,
}

/// <summary>
/// Lokalizacja narzędzi. Leżą w podfolderze tools\ obok Konwerteroinator.exe -
/// tak instaluje je instalator i tak samo kopiuje je kompilacja w Visual Studio.
/// </summary>
public sealed class ToolSet
{
    /// <summary>Narzędzia, bez których konwersja nie ruszy.</summary>
    public static readonly IReadOnlyList<Tool> Required = [Tool.Ffmpeg, Tool.MediaInfo, Tool.MkvMerge];

    /// <summary>
    /// dovi_tool i hdr10plus_tool są potrzebne tylko dla HDR z metadanymi dynamicznymi
    /// (Dolby Vision, HDR10+) - bez nich takie pliki skończą się błędem. Bez mkvpropedit
    /// wynik nie dostanie opisu (<see cref="Container.FileTags"/>), reszta działa.
    /// </summary>
    public static readonly IReadOnlyList<Tool> Optional = [Tool.DoviTool, Tool.Hdr10PlusTool, Tool.MkvPropEdit];

    /// <summary>Folder z narzędziami.</summary>
    public string Directory { get; }

    public ToolSet(string directory)
    {
        Directory = directory;
    }

    /// <summary>Narzędzia z folderu tools\ obok programu.</summary>
    public static ToolSet Default { get; } = new(Path.Combine(AppContext.BaseDirectory, "tools"));

    public static string FileName(Tool tool) => tool switch
    {
        Tool.Ffmpeg => "ffmpeg.exe",
        Tool.MediaInfo => "MediaInfo.exe",
        Tool.MkvMerge => "mkvmerge.exe",
        Tool.MkvPropEdit => "mkvpropedit.exe",
        Tool.DoviTool => "dovi_tool.exe",
        Tool.Hdr10PlusTool => "hdr10plus_tool.exe",
        // Nieznana wartość enuma - błąd programisty, a nie użytkownika
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null),
    };

    /// <summary>Pełna ścieżka do narzędzia (bez sprawdzania, czy plik istnieje).</summary>
    public string PathOf(Tool tool) => Path.Combine(Directory, FileName(tool));

    public bool IsAvailable(Tool tool) => File.Exists(PathOf(tool));

    /// <summary>Narzędzia z podanej listy, których brakuje na dysku.</summary>
    public IReadOnlyList<Tool> Missing(IEnumerable<Tool> tools) => tools.Where(t => !IsAvailable(t)).ToList();
}
