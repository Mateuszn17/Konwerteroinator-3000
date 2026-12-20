using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>Stan pozycji na liście plików. Dwa ostatnie istnieją tylko w czasie konwersji.</summary>
public enum FileItemStatus
{
    New,
    Ready,
    Done,
    Converting,
    Paused,
}

/// <summary>
/// Pozycja listy plików. Lista w XAML pobiera z niej tekst i kolor przez
/// wiązanie danych ({Binding StatusText}) - wystarczy zmienić Status, a
/// interfejs odświeży się sam dzięki zdarzeniu PropertyChanged.
/// </summary>
public sealed class FileItem(VideoFile file, FileItemStatus status) : INotifyPropertyChanged
{
    private static readonly Brush NewBrush = Anim.ToBrush("#9CA3AF");
    private static readonly Brush ReadyBrush = Anim.ToBrush("#F87171");
    private static readonly Brush DoneBrush = Anim.ToBrush("#E5E5E5");
    private static readonly Brush ConvertingBrush = Anim.ToBrush("#EF4444");
    private static readonly Brush PausedBrush = Anim.ToBrush("#A1A1AA");

    private FileItemStatus _status = status;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Plik na dysku. Zmienia się po przeniesieniu do własnego folderu.</summary>
    public VideoFile File { get; set; } = file;

    public string Name => File.Name;

    /// <summary>Wynik MediaInfo; null, dopóki plik nie został przeanalizowany.</summary>
    public MediaAnalysis? Analysis { get; set; }

    /// <summary>Analiza się nie udała - nie ponawiamy jej przy każdym kliknięciu.</summary>
    public bool AnalysisFailed { get; set; }

    /// <summary>Ostatni crop tego pliku w tej sesji ("W:H"); pusty = jeszcze nieustalony.</summary>
    public string Crop { get; set; } = "";

    /// <summary>
    /// Kadr został już ustalony (wykryty albo wybrany przez użytkownika) - przy
    /// ponownym wyborze pliku nie wykrywamy go od nowa, żeby nie skasować
    /// ręcznej poprawki.
    /// </summary>
    public bool CropDetected { get; set; }

    /// <summary>Wynik dokładnej analizy kadru w tej sesji (z klatkami na dysku); null = jeszcze jej nie było.</summary>
    public CropSurveyResult? CropSurvey { get; set; }

    /// <summary>Rozmiary obrazu w filmie (z próbek, z całego filmu albo z konwersji); null = jeszcze niesprawdzone.</summary>
    public FrameSizes? FrameSizes { get; set; }

    /// <summary>Zawartość kontenera (mkvmerge -J); null, dopóki nie została odczytana.</summary>
    public ContainerInfo? Container { get; set; }

    /// <summary>Opis błędu odczytu kontenera - nie ponawiamy go przy każdym kliknięciu.</summary>
    public string? ContainerError { get; set; }

    /// <summary>
    /// Stan zakładki KONTENER w tej sesji (wiersze, przełącznik, tytuł); null,
    /// dopóki plik nie został w niej pokazany.
    /// </summary>
    public ContainerEditor? ContainerEditor { get; set; }

    /// <summary>
    /// Użytkownik przerwał analizę kontenera (pomiar rozmiarów) - do ponownej
    /// analizy rozmiary ścieżek zostają nieznane, a pomiar nie rusza sam (edycja
    /// kontenera działa normalnie).
    /// </summary>
    public bool ContainerAnalysisCancelled { get; set; }

    /// <summary>Rozmiary ścieżek zmierzone przez ffmpeg (a nie wzięte z tagów statystyk kontenera).</summary>
    public bool ContainerSizesMeasured { get; set; }

    /// <summary>Opis błędu pomiaru rozmiarów - pomiar nie rusza sam ponownie; null = brak błędu.</summary>
    public string? ContainerMeasureError { get; set; }

    /// <summary>Próby testu rozmiaru tego pliku z bieżącej sesji - zostają do zamknięcia programu.</summary>
    public ObservableCollection<SizeTestEntry> SizeTests { get; } = [];

    /// <summary>Numer ostatniej próby - numery nie wracają po usunięciu próby z listy.</summary>
    public int SizeTestCounter { get; set; }

    public FileItemStatus Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusBrush));
            OnPropertyChanged(nameof(IsPulsing));
        }
    }

    public string StatusText => Status switch
    {
        FileItemStatus.New => Strings.FileStatus_New,
        FileItemStatus.Ready => Strings.FileStatus_Ready,
        FileItemStatus.Done => VideoLibrary.WasMovedOut(File) ? Strings.FileStatus_MovedOut : Strings.FileStatus_Done,
        FileItemStatus.Converting => Strings.FileStatus_Converting,
        _ => Strings.FileStatus_Paused,
    };

    public Brush StatusBrush => Status switch
    {
        FileItemStatus.New => NewBrush,
        FileItemStatus.Ready => ReadyBrush,
        FileItemStatus.Done => DoneBrush,
        FileItemStatus.Converting => ConvertingBrush,
        _ => PausedBrush,
    };

    /// <summary>Pozycja pulsuje, gdy plik jest właśnie konwertowany.</summary>
    public bool IsPulsing => Status == FileItemStatus.Converting;

    /// <summary>Ustawia stan odczytany z dysku (nowy / gotowy / ukończony).</summary>
    public void RefreshStatusFromDisk()
    {
        Status = StatusOnDisk(File);
        OnPropertyChanged(nameof(StatusText));   // ukończony plik mógł zostać przeniesiony - opis jest inny, stan ten sam
    }

    public static FileItemStatus StatusOnDisk(VideoFile file) => VideoLibrary.GetStatus(file) switch
    {
        VideoFileStatus.Ready => FileItemStatus.Ready,
        VideoFileStatus.Done => FileItemStatus.Done,
        _ => FileItemStatus.New,
    };

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
