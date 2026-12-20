using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// KADR: szybka albo dokładna analiza kadru. Szybka (domyślna dla każdego pliku) to CropDetector - jeden
// fragment od czasu klatki. Dokładna to CropSurvey - miejsca z całego filmu, miniatury i ostrzeżenie,
// gdy kadr zmienia się między scenami (np. sceny IMAX).
public partial class MainWindow
{
    /// <summary>Wybrany plik jest analizowany dokładnie; każdy wybrany plik zaczyna od szybkiej.</summary>
    private bool _cropAccurate;

    /// <summary>Trwająca dokładna analiza; null = nie trwa.</summary>
    private CancellationTokenSource? _surveyCts;

    /// <summary>Koniec dokładnej analizy - ffmpeg trzyma plik otwarty, a wynik ma trafić do zapisu.</summary>
    private Task _surveyDone = Task.CompletedTask;

    /// <summary>Miniatury miejsc dokładnej analizy (przycisk i znak "!") w kolejności miejsc.</summary>
    private readonly List<(Button Button, TextBlock Mark)> _surveyThumbs = [];

    /// <summary>Miejsce, którego klatka jest teraz w podglądzie; -1 = żadne.</summary>
    private int _surveyShown = -1;

    private static readonly Brush SurveyIdleBorder = Anim.ToBrush("#2A2A2A");
    private static readonly Brush SurveyCutBorder = Anim.ToBrush("#7F2A2C");
    private static readonly Brush SurveyShownBorder = Anim.ToBrush("#EF4444");

    private void BtnCropFast_Click(object sender, RoutedEventArgs e)
    {
        if (!_cropAccurate) return;
        SetCropMode(accurate: false);
        if (SelectedItem is FileItem item && item.Analysis is not null) StartPreviewAnalysis(item, detectCrop: true);
    }

    private async void BtnCropAccurate_Click(object sender, RoutedEventArgs e)
    {
        if (_cropAccurate || _running) return;
        if (await SelectedAnalyzedItemAsync() is not FileItem item) return;
        SetCropMode(accurate: true);
        if (item.CropSurvey is CropSurveyResult known) await ShowSurveyAsync(item, known);
        else StartCropSurvey(item);
    }

    /// <summary>
    /// Tryb analizy kadru. Powrót do szybkiej przerywa dokładną i chowa jej wyniki; wyzerowanie pola
    /// sprawia, że przerwana analiza nie schowa wczytywania, które zaraz pokaże szybka.
    /// </summary>
    private void SetCropMode(bool accurate)
    {
        _cropAccurate = accurate;
        StyleSegment(BtnCropFast, !accurate);
        StyleSegment(BtnCropAccurate, accurate);
        if (accurate) return;

        _surveyCts?.Cancel();
        _surveyCts = null;
        HideSurvey();
        UpdateCropButtons();
    }

    private void HideSurvey()
    {
        BoxSurvey.Visibility = Visibility.Collapsed;
        TxtCropVaries.Visibility = Visibility.Collapsed;
        TxtSurveyHint.Visibility = Visibility.Visible;
        SurveyStrip.Children.Clear();
        _surveyThumbs.Clear();
        _surveyShown = -1;
    }

    /// <summary>W trakcie dokładnej analizy wykrywanie i klatka z innego czasu czekają - jedno wczytywanie naraz.</summary>
    private void UpdateCropButtons()
    {
        bool idle = _surveyCts is null;
        BtnDetectCrop.IsEnabled = idle;
        BtnGenPreview.IsEnabled = idle;
    }

    /// <summary>Przerywa dokładną analizę i czeka, aż ffmpeg zamknie plik (START, przeniesienie filmu).</summary>
    private async Task StopCropSurveyAsync()
    {
        _surveyCts?.Cancel();
        await _surveyDone;
    }

    /// <summary>Dokładna analiza całego filmu w tle; wybór innego pliku albo powrót do szybkiej ją przerywa.</summary>
    private async void StartCropSurvey(FileItem item)
    {
        if (item.Analysis is not { Width: > 0 } info)
        {
            TxtPreviewStatus.Text = Strings.Crop_ResolutionFailedNoPreview;
            return;
        }
        if (!_tools.IsAvailable(Tool.Ffmpeg))
        {
            TxtPreviewStatus.Text = Strings.Crop_NoFfmpeg;
            return;
        }
        if (_running)
        {
            TxtPreviewStatus.Text = Strings.Crop_ConversionRunning;
            return;
        }

        // Szybka analiza tego pliku nie jest już potrzebna; poprzednia dokładna - też nie
        _previewCts?.Cancel();
        _previewCts = null;
        _surveyCts?.Cancel();
        var cts = new CancellationTokenSource();
        _surveyCts = cts;
        var done = new TaskCompletionSource();
        _surveyDone = done.Task;

        DeleteSurveyFrames(item.CropSurvey);
        item.CropSurvey = null;
        HideSurvey();
        UpdateCropButtons();
        LoadPreview.Show(string.Format(Strings.Loading_CropSurvey, 0, CropSurvey.Points));
        TxtPreviewStatus.Text = "";

        string folder = Path.Combine(PreviewFolder, $"survey-{Guid.NewGuid():N}");
        var progress = new Progress<int>(n =>
        {
            if (_surveyCts == cts) LoadPreview.Show(string.Format(Strings.Loading_CropSurvey, n, CropSurvey.Points));
        });
        try
        {
            CropSurveyResult result = await CropSurvey.RunAsync(_tools.PathOf(Tool.Ffmpeg), item.File.Path, DurationOf(item),
                                                                info.Width, info.Height, folder, progress, cts.Token);
            item.CropSurvey = result;
            if (cts == _surveyCts && SelectedItem == item)
            {
                LoadPreview.Hide();
                await ShowSurveyAsync(item, result);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Przerwana (inny plik, szybka analiza, START) - zostaje to, co było
            DeleteFolder(folder);
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            DeleteFolder(folder);
            if (cts == _surveyCts) TxtPreviewStatus.Text = string.Format(Strings.Crop_AnalysisError, ex.Message);
        }
        finally
        {
            if (cts == _surveyCts)
            {
                LoadPreview.Hide();
                _surveyCts = null;
            }
            cts.Dispose();
            done.TrySetResult();
            UpdateCropButtons();
        }
    }

    /// <summary>Wynik dokładnej analizy: proponowany kadr, ostrzeżenie, miniatury i klatka z najszerszym obrazem.</summary>
    private async Task ShowSurveyAsync(FileItem item, CropSurveyResult result)
    {
        if (item.Analysis is not { Width: > 0 } info) return;

        // Miniatury dekodowane w tle - 40 klatek 4K wstrzymałoby okno na chwilę
        BitmapSource?[] thumbs = await Task.Run(() => result.Samples.Select(s => LoadThumbnail(s.FramePath)).ToArray());
        if (SelectedItem != item || !_cropAccurate) return;

        if (result.Bars is not null)
        {
            TxtCrop.Text = result.Crop.ToString();
            item.CropDetected = true;
        }
        TxtCropVaries.Visibility = result.Varies ? Visibility.Visible : Visibility.Collapsed;
        TxtSurveyHint.Visibility = result.Varies ? Visibility.Collapsed : Visibility.Visible;

        SurveyStrip.Children.Clear();
        _surveyThumbs.Clear();
        for (int i = 0; i < result.Samples.Count; i++)
        {
            // Bez podpisu - pasek ma zostawić miejsce na podgląd; czas i pasy są w podpowiedzi, a "!" w rogu
            CropSample sample = result.Samples[i];
            var mark = new TextBlock
            {
                Text = "!", FontWeight = FontWeights.Bold, FontSize = 12, Foreground = Brushes.White, Background = SurveyShownBorder,
                Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            };
            var content = new Grid();
            content.Children.Add(new Image { Source = thumbs[i], Height = 28, Stretch = Stretch.Uniform });
            content.Children.Add(mark);

            int index = i;   // osobna kopia dla każdego przycisku - zmienna pętli zmienia się dalej
            var button = new Button
            {
                Content = content, Style = (Style)FindResource("SegButton"), Padding = new Thickness(2),
                Margin = new Thickness(0, 0, 4, 4), BorderThickness = new Thickness(1.5),
                ToolTip = string.Format(Strings.Crop_SurveyThumbTooltip, DisplayFormat.Duration(TimeSpan.FromSeconds(sample.FrameSeconds)),
                                        sample.Top is int top ? string.Format(Strings.Crop_SurveyBars, top, sample.Bottom) : Strings.Crop_SurveyNoPicture),
            };
            button.Click += (_, _) => ShowSurveyFrame(item, index);
            SurveyStrip.Children.Add(button);
            _surveyThumbs.Add((button, mark));
        }
        BoxSurvey.Visibility = Visibility.Visible;

        TxtPreviewStatus.Text = result.Bars switch
        {
            null => string.Format(Strings.Crop_SurveyNothing, result.Samples.Count),
            0 => string.Format(Strings.Crop_SurveyNoBars, result.Detected, result.Samples.Count),
            int bars => string.Format(Strings.Crop_SurveyFound, result.Detected, result.Samples.Count, bars, result.Crop),
        };

        // Na początek klatka, w której obraz sięga najdalej w stronę pasów - to ona wyznacza kadr
        int first = Enumerable.Range(0, result.Samples.Count)
            .Where(i => result.Samples[i].FramePath is not null)
            .OrderBy(i => result.Samples[i].Top is int t ? Math.Min(t, result.Samples[i].Bottom!.Value) : int.MaxValue)
            .DefaultIfEmpty(-1).First();
        if (first >= 0) ShowSurveyFrame(item, first);
        UpdateSurveyMarks();
    }

    /// <summary>Klatka wybranego miejsca w podglądzie (i w dużym podglądzie) z zaznaczonym kadrem.</summary>
    private async void ShowSurveyFrame(FileItem item, int index)
    {
        if (item.CropSurvey is not CropSurveyResult result || item.Analysis is not { Width: > 0 } info) return;
        CropSample sample = result.Samples[index];
        if (sample.FramePath is not string path)
        {
            TxtPreviewStatus.Text = Strings.Crop_SurveyNoFrame;
            return;
        }
        try
        {
            BitmapSource frame = await Task.Run(() => LoadBitmap(path));
            if (SelectedItem != item || !_cropAccurate) return;
            string time = DisplayFormat.Duration(TimeSpan.FromSeconds(sample.FrameSeconds));
            TxtFrameTime.Text = time;   // "Generuj podgląd" i szybka analiza zaczną od tego miejsca
            ShowPreviewFrame(item, frame, info.Width, info.Height, time);
            _surveyShown = index;
            UpdateSurveyMarks();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException)
        {
            TxtPreviewStatus.Text = string.Format(Strings.Crop_AnalysisError, ex.Message);
        }
    }

    /// <summary>Znak "!" przy miejscach, w których kadr z pola odcina obraz; ramka wskazuje pokazaną klatkę.</summary>
    private void UpdateSurveyMarks()
    {
        if (_surveyThumbs.Count == 0 || SelectedItem is not { CropSurvey: CropSurveyResult result, Analysis: { Height: > 0 } info }) return;
        bool cropValid = CropSize.TryParse(TxtCrop.Text, out CropSize crop);
        for (int i = 0; i < _surveyThumbs.Count && i < result.Samples.Count; i++)
        {
            bool cut = cropValid && result.Samples[i].IsCutBy(crop, info.Height);
            var (button, mark) = _surveyThumbs[i];
            mark.Visibility = cut ? Visibility.Visible : Visibility.Collapsed;
            button.BorderBrush = i == _surveyShown ? SurveyShownBorder : cut ? SurveyCutBorder : SurveyIdleBorder;
        }
    }

    /// <summary>Miniatura do paska - zdekodowana od razu w małym rozmiarze; null = brak klatki.</summary>
    private static BitmapSource? LoadThumbnail(string? path)
    {
        if (path is null) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 192;
            bitmap.StreamSource = new MemoryStream(File.ReadAllBytes(path));
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Klatki poprzedniej dokładnej analizy pliku nie są już potrzebne.</summary>
    private static void DeleteSurveyFrames(CropSurveyResult? result)
    {
        if (result?.Samples.FirstOrDefault(s => s.FramePath is not null)?.FramePath is string frame)
        {
            DeleteFolder(Path.GetDirectoryName(frame)!);
        }
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
