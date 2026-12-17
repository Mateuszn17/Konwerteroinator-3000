using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator;

// Zmienny rozmiar obrazu (KADR): informacja, sprawdzenie całego filmu na życzenie
// i porównanie klatek o różnych rozmiarach w dużym podglądzie.
public partial class MainWindow
{
    /// <summary>Trwające sprawdzanie całego filmu; null = nie trwa.</summary>
    private CancellationTokenSource? _scanCts;

    /// <summary>Koniec sprawdzania - ffmpeg trzyma plik otwarty, więc czeka na niego przeniesienie filmu.</summary>
    private Task _scanDone = Task.CompletedTask;

    private double _scanPercent;

    /// <summary>Klatki pokazane w porównaniu rozmiarów; null = duży podgląd pokazuje zwykły kadr.</summary>
    private IReadOnlyList<SizeFrame>? _sizeFrames;

    /// <summary>Opis, ostrzeżenie i przyciski - według tego, co wiadomo o wybranym pliku.</summary>
    private void UpdateFrameSizesUi()
    {
        FileItem? item = SelectedItem;
        FrameSizes? sizes = item?.FrameSizes;
        bool scanning = _scanCts is not null;

        TxtFrameSizes.Text =
            scanning ? string.Format(Strings.Crop_Scanning, _scanPercent)
            : sizes is null ? ""
            : sizes.Varies ? string.Format(Strings.Crop_SizesVary, sizes.Distinct.Count)
            : sizes.IsComplete ? Strings.Crop_SizeConstant
            : Strings.Crop_SizeConstantSampled;

        BtnScanSizes.Content = scanning ? Strings.Crop_ScanCancel : Strings.Crop_Scan;
        bool canScan = item?.Analysis is MediaAnalysis media && FrameSizes.CanScan(media) && sizes is { IsComplete: false } && !_running;
        BtnScanSizes.Visibility = scanning || canScan ? Visibility.Visible : Visibility.Collapsed;

        BoxFrameSizes.Visibility = sizes is { Varies: true } ? Visibility.Visible : Visibility.Collapsed;
        if (sizes is not { Varies: true }) return;

        TxtFrameSizesWarning.Text = sizes.FindCropProblem(TxtCrop.Text)
            ?? string.Format(Strings.Crop_SizesWarning, sizes.SizesText, sizes.LargestCommonCrop);
        BtnCommonCrop.IsEnabled = TxtCrop.Text.Trim() != sizes.LargestCommonCrop.ToString();
    }

    private async void BtnScanSizes_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is not null)
        {
            _scanCts.Cancel();
            return;
        }
        if (_running || SelectedItem is not FileItem item || item.Analysis is not MediaAnalysis media || !_tools.IsAvailable(Tool.Ffmpeg)) return;

        var cts = new CancellationTokenSource();
        var done = new TaskCompletionSource();
        _scanCts = cts;
        _scanDone = done.Task;
        _scanPercent = 0;
        UpdateFrameSizesUi();

        var progress = new Progress<ProcessProgress>(p =>
        {
            if (_scanCts != cts) return;
            _scanPercent = p.Percent;
            UpdateFrameSizesUi();
        });
        try
        {
            Directory.CreateDirectory(PreviewFolder);
            string list = Path.Combine(PreviewFolder, $"{Guid.NewGuid():N}.txt");
            item.FrameSizes = await FrameSizes.ScanAsync(_tools.PathOf(Tool.Ffmpeg), item.File.Path, media, VideoLibrary.IsAnnexB(item.File),
                                                         DurationOf(item), list, progress, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Przerwane przyciskiem albo wyborem innego pliku - zostaje to, co było wiadomo
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (SelectedItem == item) TxtPreviewStatus.Text = string.Format(Strings.Crop_AnalysisError, ex.Message);
        }
        finally
        {
            _scanCts = null;
            cts.Dispose();
            done.SetResult();
            UpdateFrameSizesUi();
        }
    }

    /// <summary>Przerywa sprawdzanie i czeka, aż ffmpeg zamknie plik.</summary>
    private async Task StopFrameScanAsync()
    {
        _scanCts?.Cancel();
        await _scanDone;
    }

    /// <summary>Kadr, który mieści się w każdym rozmiarze filmu.</summary>
    private void BtnCommonCrop_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is not { FrameSizes: FrameSizes sizes } item) return;
        item.CropDetected = true;
        TxtCrop.Text = sizes.LargestCommonCrop.ToString();
    }

    // ---------------------------------------------------------------------
    //  Porównanie klatek
    // ---------------------------------------------------------------------

    /// <summary>Tyle rozmiarów mieści się czytelnie w jednym oknie.</summary>
    private const int MaxComparedSizes = 6;

    /// <summary>Po jednej klatce na każdy rozmiar obrazu, obok siebie w dużym podglądzie.</summary>
    private async void BtnCompareSizes_Click(object sender, RoutedEventArgs e)
    {
        if (_running || _previewCts is not null || SelectedItem is not { FrameSizes: FrameSizes sizes } item) return;

        BtnCompareSizes.IsEnabled = false;
        _sizeFrames = [];   // pusta lista = klatki w drodze
        OpenZoomWindow();
        try
        {
            Directory.CreateDirectory(PreviewFolder);
            var frames = new List<SizeFrame>();
            foreach (FrameSizeRange range in sizes.Distinct.Take(MaxComparedSizes))
            {
                // Z próbek granice fragmentów są przybliżone - pewne jest tylko miejsce, w którym zauważono rozmiar
                double time = sizes.IsComplete ? (range.StartSeconds + range.EndSeconds) / 2
                            : range.StartSeconds > 0 ? range.StartSeconds : DurationOf(item) * 0.05;
                string framePath = Path.Combine(PreviewFolder, $"{Guid.NewGuid():N}.bmp");
                BitmapSource frame = await LoadFrameAsync(_tools.PathOf(Tool.Ffmpeg), item.File.Path,
                                                          time.ToString("0.###", CultureInfo.InvariantCulture), framePath, CancellationToken.None);
                frames.Add(new SizeFrame(frame, range));
            }
            if (SelectedItem != item || _zoomWindow is null || _sizeFrames is null) return;
            _sizeFrames = frames;
            UpdateZoomWindow();
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException or UnauthorizedAccessException
                                      or NotSupportedException)
        {
            _sizeFrames = null;
            TxtPreviewStatus.Text = string.Format(Strings.Crop_AnalysisError, ex.Message);
            UpdateZoomWindow();
        }
        finally
        {
            BtnCompareSizes.IsEnabled = true;
        }
    }
}
