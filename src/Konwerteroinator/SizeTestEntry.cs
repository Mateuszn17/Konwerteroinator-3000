using System.ComponentModel;
using System.Windows.Media;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Ffmpeg;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>
/// Jedna próba testu rozmiaru: ustawienia, z którymi była robiona, i szacowany
/// wynik. Próby zostają w pozycji listy plików (<see cref="FileItem.SizeTests"/>)
/// do zamknięcia programu, żeby dało się je porównać.
/// </summary>
public sealed class SizeTestEntry : INotifyPropertyChanged
{
    public SizeTestEntry(int number, ConversionSettings settings, SizeTestResult result, MediaAnalysis? media)
    {
        Number = number;
        Settings = settings;
        Result = result;
        Title = DescribeEncoding(settings);
        Details = DescribeDetails(settings, result, media);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Number { get; }
    public ConversionSettings Settings { get; }
    public SizeTestResult Result { get; }

    /// <summary>Tryb i enkoder, np. "JAKOŚĆ · x265 slow · CRF 18".</summary>
    public string Title { get; }

    /// <summary>Zakres próby i obraz, np. "3 x 20 s · 1920 x 804 · odszumianie: lekki".</summary>
    public string Details { get; }

    /// <summary>Szacowany rozmiar samego wideo.</summary>
    public long VideoBytes { get; private set; }

    public string VideoText { get; private set; } = DisplayFormat.Unknown;
    public string DeltaText { get; private set; } = DisplayFormat.Unknown;

    /// <summary>Zmiana rozmiaru wideo, np. "−318,5 MB"; pusty, gdy nieznana.</summary>
    public string DeltaBytesText { get; private set; } = "";

    public Brush DeltaBrush { get; private set; } = Brushes.White;

    /// <summary>Skąd wziął się szacunek - podpowiedź przy rozmiarze wideo.</summary>
    public string BasisText { get; private set; } = "";

    /// <summary>Dlaczego nie ma porównania ze źródłem; null = jest.</summary>
    public string? DeltaHint { get; private set; }

    /// <summary>Najmniejszy wynik spośród prób tego pliku.</summary>
    public bool IsSmallest { get; private set; }

    /// <summary>Przelicza szacunek - po teście i po pomiarze wideo źródła.</summary>
    /// <param name="sourceVideoBytes">Rozmiar wideo w źródle; null = nieznany.</param>
    public void UpdateEstimate(long? sourceVideoBytes)
    {
        VideoBytes = Result.EstimateVideoBytes(sourceVideoBytes);
        VideoText = (Result.IsWholeFilm ? "" : "~") + DisplayFormat.Size(VideoBytes);
        BasisText = Result.IsWholeFilm ? Strings.SizeTest_BasisWhole
                  : sourceVideoBytes > 0 && Result.SourceBytes > 0 ? Strings.SizeTest_BasisSource
                  : Strings.SizeTest_BasisTime;

        var delta = new SizeDelta(sourceVideoBytes ?? 0, sourceVideoBytes is null ? null : VideoBytes);
        DeltaHint = sourceVideoBytes is null ? Strings.SizeTest_DeltaUnknown : null;
        DeltaText = delta.PercentText;
        DeltaBytesText = delta.Bytes is null ? "" : delta.BytesText;   // jedna kreska (przy procencie) wystarczy
        DeltaBrush = delta.Brush;
        NotifyAll();
    }

    public void MarkSmallest(bool isSmallest)
    {
        if (IsSmallest == isSmallest) return;
        IsSmallest = isSmallest;
        NotifyAll();
    }

    /// <summary>Pusta nazwa właściwości = "zmieniło się wszystko" - okno odświeża cały wiersz.</summary>
    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));

    private static string DescribeEncoding(ConversionSettings s)
    {
        string encoder = $"{(s.UseGpu ? "NVENC" : "x265")} {s.PresetName}";
        string quality = s.UseGpu ? $"CRF {s.Crf} (CQ {EncoderParameters.MapCrfToCq(s.Crf)})" : $"CRF {s.Crf}";
        return $"{Strings.Settings_ModeQuality} · {encoder} · {quality}";
    }

    private static string DescribeDetails(ConversionSettings s, SizeTestResult result, MediaAnalysis? media)
    {
        var parts = new List<string>
        {
            result.IsWholeFilm ? Strings.SizeTest_WholeFilm
            : $"{result.Fragments.Count} x {result.Fragments[0].Length:0} s",
        };

        CropSize? crop = CropSize.TryParse(s.Crop, out CropSize c) ? c : null;
        BudgetEstimate output = BudgetEstimate.Calculate(0, media?.Width ?? 0, media?.Height ?? 0, crop, s.ResolutionIndex, 0);
        if (output.OutputWidth > 0) parts.Add($"{output.OutputWidth} x {output.OutputHeight}");

        if (s.DenoiseIndex > 0)
        {
            parts.Add(string.Format(Strings.SizeTest_Denoise, Presets.DenoiseLabels[s.DenoiseIndex].ToLower(System.Globalization.CultureInfo.CurrentUICulture)));
        }
        if (s.Deinterlace == DeinterlaceMode.Always) parts.Add(Strings.SizeTest_DeinterlaceAlways);
        else if (s.Deinterlace == DeinterlaceMode.Never && media?.IsInterlaced == true) parts.Add(Strings.SizeTest_DeinterlaceNever);

        return string.Join(" · ", parts);
    }
}
