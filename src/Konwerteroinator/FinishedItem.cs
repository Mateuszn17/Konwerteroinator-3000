using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>
/// Wiersz zakładki PRZEKONWERTOWANE: ukończony plik i jego źródło, o ile nadal
/// leży obok. Rozmiary plików są znane od razu, a rozmiary wideo i opis
/// obrazu dochodzą po odczycie obu plików.
/// </summary>
public sealed class FinishedItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public FinishedItem(FinishedVideo video)
    {
        Video = video;
        var final = new FileInfo(video.FinalPath);
        FinalBytes = final.Length;
        FinishedAt = final.LastWriteTime;
        SourceBytes = video.Source is VideoFile source ? new FileInfo(source.Path).Length : null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public FinishedVideo Video { get; }
    public long FinalBytes { get; }
    public DateTime FinishedAt { get; }

    /// <summary>Rozmiar pliku źródłowego; null, gdy źródła już nie ma.</summary>
    public long? SourceBytes { get; }

    /// <summary>Pozycja listy plików ze źródłem - trzyma odczytany kontener i wynik pomiaru ścieżek.</summary>
    public FileItem? Source { get; set; }

    /// <summary>Kontener ukończonego pliku; null, dopóki nie został odczytany.</summary>
    public ContainerInfo? Container { get; set; }

    /// <summary>Analiza obrazu ukończonego pliku (wymiary, HDR); null = brak.</summary>
    public MediaAnalysis? Analysis { get; set; }

    /// <summary>Ukończony plik był już czytany (także z błędem) - nie czytamy go przy każdym pokazaniu zakładki.</summary>
    public bool DetailsRead { get; set; }

    /// <summary>Zaznaczony do przeniesienia do wspólnego folderu.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public string Name => Video.Name;
    public string FinalPath => Video.FinalPath;

    /// <summary>Np. "3840 x 2160 → 1920 x 804 · 02:22:11 · Dolby Vision + HDR10 · 16.12.2026 18:05".</summary>
    public string DetailsText { get; private set; } = "";

    public string SourceText { get; private set; } = "";
    public string FinalText { get; private set; } = "";
    public string PercentText { get; private set; } = "";
    public string BytesText { get; private set; } = "";
    public Brush DeltaBrush { get; private set; } = Brushes.White;

    public string SourceVideoText { get; private set; } = "";
    public string FinalVideoText { get; private set; } = "";
    public string VideoPercentText { get; private set; } = "";
    public string VideoBytesText { get; private set; } = "";
    public Brush VideoDeltaBrush { get; private set; } = Brushes.White;

    /// <summary>Przelicza teksty wiersza.</summary>
    /// <param name="measurePercent">Postęp pomiaru wideo w źródle; null = źródło nie jest mierzone.</param>
    public void Refresh(double? measurePercent)
    {
        var file = new SizeDelta(SourceBytes, FinalBytes);
        SourceText = DisplayFormat.Size(SourceBytes);
        FinalText = DisplayFormat.Size(FinalBytes);
        (PercentText, BytesText, DeltaBrush) = (file.PercentText, file.BytesText, file.Brush);

        long? sourceVideo = Source?.Container?.VideoBytes;
        long? finalVideo = Container?.VideoBytes;
        var video = new SizeDelta(sourceVideo, finalVideo);
        SourceVideoText = sourceVideo is null && measurePercent is double p ? $"{p:N0} %..." : DisplayFormat.Size(sourceVideo);
        FinalVideoText = DisplayFormat.Size(finalVideo);
        (VideoPercentText, VideoBytesText, VideoDeltaBrush) = (video.PercentText, video.BytesText, video.Brush);

        DetailsText = DescribeDetails();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));   // pusta nazwa = odśwież cały wiersz
    }

    private string DescribeDetails()
    {
        var parts = new List<string>();
        if (Analysis is { Width: > 0 } final)
        {
            string size = $"{final.Width} x {final.Height}";
            string? before = Source?.Container?.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video)?.Dimensions?.Replace("x", " x ");
            parts.Add(before is null || before == size ? size : $"{before} → {size}");
        }
        if ((Analysis?.DurationSeconds ?? Container?.DurationSeconds) is double seconds)
        {
            parts.Add(DisplayFormat.Duration(TimeSpan.FromSeconds(seconds)));
        }
        if (Analysis is not null) parts.Add(Analysis.Hdr.DisplayName);
        parts.Add($"{FinishedAt:g}");
        if (Video.Source is null) parts.Add(Strings.Finished_NoSource);
        return string.Join(" · ", parts);
    }
}
