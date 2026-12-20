using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// Panel KADR: wykrywanie letterboxa i podgląd przycięcia.
public partial class MainWindow
{
    /// <summary>Folder na klatki podglądu - każda klatka jest kasowana zaraz po wczytaniu.</summary>
    private static readonly string PreviewFolder = Path.Combine(Path.GetTempPath(), "konw3000_preview");

    /// <summary>Przerwanie trwającej analizy kadru, gdy użytkownik wybierze inny plik.</summary>
    private CancellationTokenSource? _previewCts;

    /// <summary>
    /// Koniec bieżącej analizy kadru - czeka na niego zapis ustawień: ffmpeg
    /// trzyma plik otwarty (nie da się go przenieść), a wykryty crop ma trafić do zapisu.
    /// </summary>
    private Task _previewDone = Task.CompletedTask;

    /// <summary>Plik, którego kadr ma zostać przeanalizowany po wejściu w zakładkę KADR; null = nic nie czeka.</summary>
    private FileItem? _requestedPreview;

    /// <summary>
    /// Analiza kadru wybranego pliku - dopiero, gdy ktoś na nią patrzy (zakładka KADR albo duży podgląd).
    /// Dla pliku z zapisanymi ustawieniami crop z settings.txt jest wiążący, a dla już analizowanego - ostatni
    /// ustalony; wtedy pobierana jest tylko klatka. Wykrywanie letterboxa rusza dla plików, których kadr nie jest znany.
    /// </summary>
    private void StartRequestedPreview()
    {
        if (_requestedPreview is not FileItem item || item != SelectedItem) return;
        if (PanelPreview.Visibility != Visibility.Visible && _zoomWindow is null) return;

        if (!_running) _requestedPreview = null;   // w trakcie konwersji tylko komunikat - analiza ruszy przy następnym wejściu
        bool hasSettings = File.Exists(item.File.SettingsPath);
        bool cropKnown = (hasSettings || item.CropDetected) && CropSize.TryParse(TxtCrop.Text, out _);
        StartPreviewAnalysis(item, detectCrop: !cropKnown, cropNote: hasSettings ? Strings.Crop_NoteSettings : Strings.Crop_NoteRemembered);
    }

    /// <summary>Plik, którego klatka jest teraz pokazana, jej rozmiar w pikselach i czas w filmie.</summary>
    private FileItem? _previewItem;
    private (int Width, int Height) _previewSize;
    private string _previewFrameTime = "";

    /// <summary>Duży podgląd klatek (osobne okno); null, gdy zamknięty.</summary>
    private FrameZoomWindow? _zoomWindow;

    /// <summary>Najmniejsza wysokość podglądu klatek; przy niższej zakładka KADR się przewija.</summary>
    private const double MinPreviewHeight = 240;

    private void PreviewPanel_SizeChanged(object sender, SizeChangedEventArgs e) => FitPreviewPanel();

    /// <summary>
    /// Podgląd klatek dostaje wysokość, która zostaje pod kartą ustawień kadru i paskiem miniatur dokładnej
    /// analizy. Wewnątrz ScrollViewera wiersz "*" nie ma czego dzielić, więc wysokość siatki ustawia kod.
    /// </summary>
    private void FitPreviewPanel()
    {
        double available = PanelPreview.ActualHeight;
        if (available <= 0 || CardCropTop.ActualHeight <= 0) return;

        double above = OuterHeight(CardCropTop) + (BoxSurvey.Visibility == Visibility.Visible ? OuterHeight(BoxSurvey) : 0);
        double needed = above + MinPreviewHeight;
        bool scrolls = needed > available;
        GridPreview.Height = scrolls ? needed : available;
        GridPreview.Margin = new Thickness(0, 0, scrolls ? 6 : 0, 0);   // odstęp od paska przewijania

        static double OuterHeight(FrameworkElement element) => element.ActualHeight + element.Margin.Top + element.Margin.Bottom;
    }

    /// <summary>Sprzątanie klatek, które mogły zostać po awarii poprzedniej sesji.</summary>
    private static void CleanUpPreviewFolder()
    {
        try
        {
            Directory.Delete(PreviewFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void TxtCrop_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady) return;

        // Crop wpisany ręcznie jest zapamiętywany dla pliku do końca sesji
        if (SelectedItem is FileItem item && CropSize.TryParse(TxtCrop.Text, out _))
        {
            item.Crop = TxtCrop.Text.Trim();
        }
        UpdateCropInfo();
        UpdateFrameSizesUi();
        UpdateCropOverlay();
        UpdateSurveyMarks();
        UpdateZoomWindow();
        UpdateBudgetInfo();
    }

    /// <summary>Pełna klatka - gdy wykrywanie przytnie za mocno albo czarne pasy mają zostać.</summary>
    private async void BtnFullFrame_Click(object sender, RoutedEventArgs e)
    {
        if (await SelectedAnalyzedItemAsync() is not FileItem item) return;
        if (item.Analysis is not { Width: > 0 } info)
        {
            TxtPreviewStatus.Text = Strings.Crop_ResolutionFailed;
            return;
        }

        TxtCrop.Text = $"{info.Width}:{info.Height}";
        item.CropDetected = true;
        TxtPreviewStatus.Text = Strings.Crop_FullFrameSet;
    }

    /// <summary>Wykrycie od nowa - w trybie, który jest wybrany (szybka: od czasu klatki, dokładna: cały film).</summary>
    private async void BtnDetectCrop_Click(object sender, RoutedEventArgs e)
    {
        if (await SelectedAnalyzedItemAsync() is not FileItem item) return;
        if (_cropAccurate) StartCropSurvey(item);
        else StartPreviewAnalysis(item, detectCrop: true);
    }

    private async void BtnGenPreview_Click(object sender, RoutedEventArgs e)
    {
        if (await SelectedAnalyzedItemAsync() is not FileItem item) return;
        if (!CropSize.TryParse(TxtCrop.Text, out _))
        {
            TxtPreviewStatus.Text = Strings.Crop_FormatInvalid;
            return;
        }
        StartPreviewAnalysis(item, detectCrop: false);
    }

    /// <summary>Wybrany plik z wynikiem MediaInfo (analizowany w razie potrzeby).</summary>
    private async Task<FileItem?> SelectedAnalyzedItemAsync()
    {
        if (SelectedItem is not FileItem item)
        {
            TxtPreviewStatus.Text = Strings.Settings_SelectFileFirst;
            return null;
        }
        if (item.Analysis is null && !item.AnalysisFailed) await AnalyzeAsync(item);
        return SelectedItem == item ? item : null;
    }

    /// <summary>
    /// Analiza kadru w tle: wykrycie letterboxa (opcjonalnie) i klatka
    /// podglądu. Oba ffmpeg działają jednocześnie. Nowe wywołanie przerywa
    /// poprzednie, więc przy szybkim przełączaniu plików wyniki się nie mieszają.
    /// </summary>
    /// <param name="cropNote">Skąd pochodzi crop z pola, gdy nie jest wykrywany (np. "zapamiętany").</param>
    private async void StartPreviewAnalysis(FileItem item, bool detectCrop, string? cropNote = null)
    {
        if (item.Analysis is not { Width: > 0 } info)
        {
            ViewOriginal.Visibility = Visibility.Hidden;
            ViewCropped.Visibility = Visibility.Hidden;
            _previewItem = null;
            UpdateZoomWindow();
            LoadPreview.Hide();
            TxtPreviewStatus.Text = Strings.Crop_ResolutionFailedNoPreview;
            return;
        }
        if (!_tools.IsAvailable(Tool.Ffmpeg))
        {
            LoadPreview.Hide();
            TxtPreviewStatus.Text = Strings.Crop_NoFfmpeg;
            return;
        }
        if (_running)
        {
            LoadPreview.Hide();
            TxtPreviewStatus.Text = Strings.Crop_ConversionRunning;
            return;
        }

        _previewCts?.Cancel();
        var cts = new CancellationTokenSource();
        _previewCts = cts;

        // TaskCompletionSource = zadanie kończone ręcznie (jak std::promise w C++)
        var done = new TaskCompletionSource();
        _previewDone = done.Task;

        string frameTime = TxtFrameTime.Text.Trim();
        string currentCrop = TxtCrop.Text.Trim();
        // Sama klatka z innego czasu nie zmienia tego, skąd jest kadr - opis wykrywania zostaje
        string previousStatus = TxtPreviewStatus.Text;
        if (item != _previewItem)
        {
            // Klatka poprzedniego pliku z kadrem nowego byłaby myląca
            ViewOriginal.Visibility = Visibility.Hidden;
            ViewCropped.Visibility = Visibility.Hidden;
            UpdateZoomWindow();
        }

        // Nakładka nad klatkami - przy dużym pliku 4K ffmpeg potrzebuje kilku sekund.
        // Przy odświeżaniu tego samego pliku przykrywa poprzednią klatkę. Podpis pod
        // klatkami jest na ten czas pusty - powtarzałby tekst nakładki.
        LoadPreview.Show(detectCrop ? Strings.Loading_FrameAndCrop : Strings.Loading_Frame);
        if (detectCrop || cropNote is not null) TxtPreviewStatus.Text = "";

        try
        {
            string ffmpeg = _tools.PathOf(Tool.Ffmpeg);
            Directory.CreateDirectory(PreviewFolder);
            string framePath = Path.Combine(PreviewFolder, $"{Guid.NewGuid():N}.bmp");

            Task<CropDetection?> detection = detectCrop
                ? DetectAsync()
                : Task.FromResult<CropDetection?>(null);
            Task<BitmapSource> frame = LoadFrameAsync(ffmpeg, item.File.Path, frameTime, framePath, cts.Token);
            Task<FrameSizes?> sizes = item.FrameSizes is null
                ? FrameSizes.SampleAsync(ffmpeg, item.File.Path, DurationOf(item), cts.Token)
                : Task.FromResult<FrameSizes?>(item.FrameSizes);
            await Task.WhenAll(detection, frame, sizes);

            if (cts != _previewCts || SelectedItem != item) return;   // nieaktualne

            item.FrameSizes ??= await sizes;
            UpdateFrameSizesUi();

            string message = cropNote is not null ? string.Format(Strings.Crop_StatusCropNote, currentCrop, cropNote)
                           : previousStatus != "" ? previousStatus
                           : string.Format(Strings.Crop_StatusCrop, currentCrop);
            if (await detection is CropDetection found)
            {
                TxtCrop.Text = found.Crop.ToString();
                item.CropDetected = true;
                message = $"{found.Message} {string.Format(Strings.Crop_DetectedQuick, frameTime, CropDetector.AnalyseDurationSeconds)}";
            }
            ShowPreviewFrame(item, await frame, info.Width, info.Height, frameTime);
            TxtPreviewStatus.Text = message;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // przerwane przez wybór innego pliku - nic do pokazania
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException
                                      or UnauthorizedAccessException or NotSupportedException or FormatException)
        {
            if (cts == _previewCts) TxtPreviewStatus.Text = string.Format(Strings.Crop_AnalysisError, ex.Message);
        }
        finally
        {
            if (cts == _previewCts)
            {
                Anim.StopPulse(TxtPreviewStatus);
                LoadPreview.Hide();
                _previewCts = null;
            }
            cts.Dispose();
            done.TrySetResult();
        }

        async Task<CropDetection?> DetectAsync() =>
            await CropDetector.DetectAsync(_tools.PathOf(Tool.Ffmpeg), item.File.Path, frameTime, info.Width, info.Height, cts.Token);
    }

    /// <summary>Wyodrębnia klatkę i wczytuje ją do pamięci (plik od razu znika z dysku).</summary>
    private static async Task<BitmapSource> LoadFrameAsync(string ffmpeg, string videoPath, string time,
                                                           string framePath, CancellationToken ct)
    {
        try
        {
            await CropDetector.ExtractFrameAsync(ffmpeg, videoPath, time, framePath, ct);
            return await Task.Run(() => LoadBitmap(framePath), ct);
        }
        finally
        {
            try
            {
                File.Delete(framePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Wczytanie obrazu w całości do pamięci. Freeze pozwala przekazać go
    /// z wątku w tle do okna i nie blokuje pliku na dysku.
    /// </summary>
    private static BitmapSource LoadBitmap(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = new MemoryStream(File.ReadAllBytes(path));
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void ShowPreviewFrame(FileItem item, BitmapSource frame, int width, int height, string frameTime)
    {
        // Siatki mają rozmiar klatki w pikselach filmu - Viewbox skaluje je do okna
        FrameOriginal.Width = FrameCropped.Width = width;
        FrameOriginal.Height = FrameCropped.Height = height;
        ImgOriginal.Source = frame;
        ImgCropped.Source = frame;

        _previewItem = item;
        _previewSize = (width, height);
        _previewFrameTime = frameTime;
        UpdateCropOverlay();

        ViewOriginal.Visibility = Visibility.Visible;
        ViewCropped.Visibility = Visibility.Visible;
        Anim.FadeSlideIn(ViewOriginal, fromY: 8, ms: 300);
        Anim.FadeSlideIn(ViewCropped, fromY: 8, ms: 300);
        UpdateZoomWindow();
    }

    // ---------------------------------------------------------------------
    //  Duży podgląd klatek
    // ---------------------------------------------------------------------

    private void BtnZoom_Click(object sender, RoutedEventArgs e)
    {
        if (_previewItem is null || ViewOriginal.Visibility != Visibility.Visible)
        {
            TxtPreviewStatus.Text = Strings.Crop_WaitForFrame;
            return;
        }
        _sizeFrames = null;
        OpenZoomWindow();
    }

    /// <summary>Otwiera duży podgląd albo wysuwa go na wierzch; treść zależy od <see cref="_sizeFrames"/>.</summary>
    private void OpenZoomWindow()
    {
        if (_zoomWindow is null)
        {
            // Bez właściciela: okno może przykryć program i dać się schować pod nim.
            // Pozycja programu = ten sam monitor, na nim okno się zmaksymalizuje.
            _zoomWindow = new FrameZoomWindow { Left = Left, Top = Top };
            _zoomWindow.Closed += (_, _) => _zoomWindow = null;
            _zoomWindow.Show();
        }
        else
        {
            if (_zoomWindow.WindowState == WindowState.Minimized) _zoomWindow.WindowState = WindowState.Maximized;
            _zoomWindow.Activate();
        }
        UpdateZoomWindow();
    }

    /// <summary>
    /// Przekazuje do dużego podglądu to, co pokazuje panel KADR: klatkę, kadr
    /// (ten sam obszar co Clip klatki po przycięciu) i opisy. Bez aktualnej
    /// klatki okno pokazuje komunikat zamiast poprzedniego pliku.
    /// </summary>
    private void UpdateZoomWindow()
    {
        if (_zoomWindow is null) return;

        if (_sizeFrames is not null)
        {
            if (_sizeFrames.Count == 0) _zoomWindow.ShowWaiting(Strings.Zoom_LoadingSizes);
            else _zoomWindow.ShowSizes(_sizeFrames, CropSize.TryParse(TxtCrop.Text, out CropSize wanted) ? wanted : null);
            return;
        }

        if (_previewItem is null || ViewOriginal.Visibility != Visibility.Visible ||
            ImgOriginal.Source is not BitmapSource frame)
        {
            _zoomWindow.ShowWaiting(SelectedItem is null ? Strings.Zoom_SelectFile : Strings.Zoom_Loading);
            return;
        }

        var (width, height) = _previewSize;
        Rect? kept = ImgCropped.Clip is RectangleGeometry clip ? clip.Rect : null;
        string originalInfo = string.Format(Strings.Zoom_OriginalInfo, width, height, _previewFrameTime, _previewItem.Name);
        string croppedInfo = kept is Rect r
            ? $"{r.Width:0} x {r.Height:0}   {TxtCropDelta.Text.TrimStart(',', ' ')}"
            : Strings.Zoom_CropInvalid;
        _zoomWindow.ShowFrame(frame, width, height, kept, originalInfo, croppedInfo);
    }

    /// <summary>
    /// Zaznaczenie kadru na klatce: po lewej różowe pasy na obszarze, który
    /// zostanie obcięty, po prawej sam obraz po przycięciu na białym tle.
    /// Przycięcie jest wyśrodkowane, tak jak w filtrze crop ffmpeg.
    /// </summary>
    private void UpdateCropOverlay()
    {
        var (width, height) = _previewSize;
        if (_previewItem is null || width <= 0) return;

        if (!CropSize.TryParse(TxtCrop.Text, out CropSize crop) ||
            crop.Width <= 0 || crop.Height <= 0 || crop.Width > width || crop.Height > height)
        {
            CropShade.Data = null;
            ImgCropped.Clip = null;
            return;
        }

        var (x, y) = crop.CenteredIn(width, height);
        var kept = new Rect(x, y, crop.Width, crop.Height);

        // EvenOdd: wypełnienie całej klatki z "dziurą" w miejscu kadru
        CropShade.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children = { new RectangleGeometry(new Rect(0, 0, width, height)), new RectangleGeometry(kept) },
        };
        ImgCropped.Clip = new RectangleGeometry(kept);
    }

    /// <summary>Porównanie rozdzielczości źródła z kadrem - ile pikseli odetnie crop.</summary>
    private void UpdateCropInfo()
    {
        if (SelectedItem?.Analysis is not { Width: > 0 } info)
        {
            TxtSrcRes.Text = "-";
            TxtCropRes.Text = "-";
            TxtCropDelta.Text = "";
            return;
        }

        TxtSrcRes.Text = $"{info.Width}×{info.Height}";
        if (!CropSize.TryParse(TxtCrop.Text, out CropSize crop))
        {
            TxtCropRes.Text = "?";
            TxtCropDelta.Text = string.Format(Strings.Crop_FormatHint, info.Width, info.Height);
            return;
        }

        TxtCropRes.Text = $"{crop.Width}×{crop.Height}";
        int dw = info.Width - crop.Width;
        int dh = info.Height - crop.Height;

        if (dw == 0 && dh == 0)
        {
            TxtCropDelta.Text = Strings.Crop_DeltaFull;
        }
        else if (dw < 0 || dh < 0)
        {
            TxtCropDelta.Text = Strings.Crop_DeltaTooBig;
        }
        else
        {
            double percent = 100.0 - crop.Width * (double)crop.Height / (info.Width * (double)info.Height) * 100.0;
            var parts = new List<string>();
            if (dh > 0) parts.Add(string.Format(Strings.Crop_DeltaVertical, dh, dh / 2));
            if (dw > 0) parts.Add(string.Format(Strings.Crop_DeltaHorizontal, dw));
            TxtCropDelta.Text = string.Format(Strings.Crop_DeltaCut, string.Join(", ", parts), percent);
        }
    }
}
