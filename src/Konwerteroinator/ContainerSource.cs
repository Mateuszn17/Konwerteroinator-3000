using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>
/// Plik, z którego pochodzą ścieżki w zakładce KONTENER: film albo dodany plik.
/// Każdy ma swój kolor - ten sam przy pliku i przy wszystkich jego ścieżkach.
/// Film jest szary, więc kolor na liście zawsze oznacza ścieżkę z innego pliku.
/// </summary>
public sealed class ContainerSource : INotifyPropertyChanged
{
    private static readonly string[] AddedColors = ["#F59E0B", "#2DD4BF", "#A78BFA", "#60A5FA", "#A3E635", "#F472B6"];
    private const string FilmColor = "#A1A1AA";

    private string _usedText = "";
    private bool _canRemove;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Pełna ścieżka dodanego pliku; pusta = film (tak jak PlannedTrack.File).</summary>
    public string File { get; }

    /// <summary>Numer koloru w palecie dodanych plików; -1 = film.</summary>
    public int ColorIndex { get; }

    public bool IsFilm => File.Length == 0;

    /// <summary>Nazwa pliku na liście plików.</summary>
    public string Name { get; }

    /// <summary>Podpis przy ścieżce: "FILM" albo nazwa dodanego pliku.</summary>
    public string Label => IsFilm ? Strings.Container_SourceFilm : Name;

    public string KindLabel => IsFilm ? Strings.Container_SourceFilm : Strings.Container_SourceAdded;

    /// <summary>Pełna ścieżka do podpowiedzi.</summary>
    public string FullPath { get; }

    /// <summary>Rozmiar i liczba ścieżek pliku.</summary>
    public string Info { get; }

    public Brush Color { get; }

    /// <summary>Tło i ramka wierszy tego pliku - kolor przygaszony do czerni; wiersze filmu są neutralne.</summary>
    public Brush RowBack { get; }
    public Brush RowLine { get; }

    /// <summary>"w wyniku: 2 z 3".</summary>
    public string UsedText
    {
        get => _usedText;
        set
        {
            if (_usedText == value) return;
            _usedText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UsedText)));
        }
    }

    /// <summary>Włączona edycja - dodany plik można usunąć.</summary>
    public bool CanRemove
    {
        get => _canRemove;
        set
        {
            if (_canRemove == value) return;
            _canRemove = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanRemove)));
        }
    }

    public Visibility RemoveVisibility => IsFilm ? Visibility.Hidden : Visibility.Visible;

    private ContainerSource(string file, string fullPath, string info, int colorIndex)
    {
        File = file;
        FullPath = fullPath;
        Name = Path.GetFileName(fullPath);
        Info = info;
        ColorIndex = colorIndex;

        Color color = Anim.ToColor(colorIndex < 0 ? FilmColor : AddedColors[colorIndex % AddedColors.Length]);
        Color = Frozen(color);
        RowBack = colorIndex < 0 ? Anim.ToBrush("#0A0A0A") : Frozen(Dim(color, 0.09));
        RowLine = colorIndex < 0 ? Anim.ToBrush("#1E1E1E") : Frozen(Dim(color, 0.45));
    }

    public static ContainerSource Film(ContainerInfo film) => new("", film.Path, Describe(film), -1);

    /// <param name="file">Pełna ścieżka dodanego pliku.</param>
    /// <param name="info">Zawartość pliku; null = pliku nie ma albo nie da się go odczytać.</param>
    /// <param name="taken">Pliki już na liście - nowy dostaje pierwszy wolny kolor.</param>
    public static ContainerSource Added(string file, ContainerInfo? info, IEnumerable<ContainerSource> taken)
    {
        HashSet<int> used = [.. taken.Select(s => s.ColorIndex)];
        int color = Enumerable.Range(0, used.Count + 1).First(i => !used.Contains(i));
        return new ContainerSource(file, file, info is null ? Strings.Container_SourceMissing : Describe(info), color);
    }

    private static string Describe(ContainerInfo info) =>
        string.Format(Strings.Container_SourceInfo, DisplayFormat.Size(info.FileSizeBytes), info.Tracks.Count);

    /// <summary>Kolor zmieszany z czernią tła; strength 0-1.</summary>
    private static Color Dim(Color color, double strength) =>
        System.Windows.Media.Color.FromRgb((byte)(color.R * strength), (byte)(color.G * strength), (byte)(color.B * strength));

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();   // zamrożony pędzel jest tańszy i może być wspólny dla wielu wierszy
        return brush;
    }
}
