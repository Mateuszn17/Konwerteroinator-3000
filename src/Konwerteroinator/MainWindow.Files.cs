using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;
using Microsoft.Win32;

namespace Konwerteroinator;

// Folder roboczy i lista plików po lewej stronie okna.
public partial class MainWindow
{
    /// <summary>
    /// Pozycje listy. ObservableCollection powiadamia ListBox o dodaniu
    /// i usunięciu elementów, więc lista odświeża się sama.
    /// </summary>
    private readonly ObservableCollection<FileItem> _files = [];

    /// <summary>Folder, którego zawartość pokazuje lista.</summary>
    private string _scannedRoot = "";

    private FileItem? SelectedItem => LstFiles.SelectedItem as FileItem;

    private async void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Strings.Main_BrowseDialogTitle };
        string current = TxtFolder.Text.Trim();
        if (current != "" && Directory.Exists(current)) dialog.InitialDirectory = current;
        if (dialog.ShowDialog(this) != true) return;

        TxtFolder.Text = dialog.FolderName;
        await ScanFilesAsync();
    }

    private async void BtnScan_Click(object sender, RoutedEventArgs e) => await ScanFilesAsync();

    /// <summary>
    /// Wyszukuje filmy w folderze roboczym i odczytuje ich stan z dysku.
    /// Wyniki MediaInfo i crop z poprzedniego skanu są zachowywane, żeby nie
    /// analizować plików od nowa po każdym odświeżeniu.
    /// </summary>
    private async Task ScanFilesAsync()
    {
        string root = TxtFolder.Text.Trim();
        if (root == "" || !Directory.Exists(root))
        {
            TxtQueueSummary.Text = Strings.Main_PathMissing;
            return;
        }

        BtnScan.IsEnabled = false;
        try
        {
            // Przeszukiwanie dysku w tle - duży folder na wolnym dysku nie zamrozi okna
            List<(VideoFile File, FileItemStatus Status)> found = await Task.Run(() =>
                VideoLibrary.Scan(root).Select(f => (f, FileItem.StatusOnDisk(f))).ToList());

            // Plik znany z poprzedniego skanu zostaje tą samą pozycją listy - z wynikami
            // analiz, edycjami kontenera i miejscem w kolejce pomiarów; zmienia się
            // tylko stan odczytany z dysku
            Dictionary<string, FileItem> previous = _files.ToDictionary(f => f.File.Path, StringComparer.OrdinalIgnoreCase);
            _files.Clear();
            foreach (var (file, status) in found)
            {
                if (previous.TryGetValue(file.Path, out FileItem? item))
                {
                    item.File = file;
                    item.Status = status;
                }
                else
                {
                    item = new FileItem(file, status);
                }
                _files.Add(item);
            }
            _sizeQueue.RemoveMissing(_files);   // pliki spoza listy (inny folder, usunięte) nie są już mierzone
            CancelSizeTestOfMissing();

            _scannedRoot = root;
            UserPreferences.SaveLastFolder(root);
            UpdateQueueSummary();
            AnimateListItems();
            TxtFinishedInfo.Text = "";   // wynik przenoszenia dotyczył poprzedniego stanu folderu
            await RefreshFinishedAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TxtQueueSummary.Text = string.Format(Strings.Main_ScanFailed, ex.Message);
        }
        finally
        {
            BtnScan.IsEnabled = !_running;
        }
    }

    /// <summary>Pozycje listy wjeżdżają kolejno, jedna po drugiej.</summary>
    private void AnimateListItems()
    {
        // Elementy listy (ListBoxItem) powstają dopiero przy najbliższym
        // układaniu okna - stąd odłożenie animacji na priorytet Loaded
        Dispatcher.InvokeAsync(() =>
        {
            for (int i = 0; i < _files.Count; i++)
            {
                if (LstFiles.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem container)
                {
                    Anim.FadeSlideIn(container, delayMs: i * 45, fromY: 10, ms: 320);
                }
            }
        }, DispatcherPriority.Loaded);
    }

    private void UpdateQueueSummary()
    {
        if (_files.Count == 0)
        {
            TxtQueueSummary.Text = Strings.Main_NoVideos;
        }
        else
        {
            int fresh = _files.Count(f => f.Status == FileItemStatus.New);
            int ready = _files.Count(f => f.Status == FileItemStatus.Ready);
            int done = _files.Count(f => f.Status == FileItemStatus.Done);
            TxtQueueSummary.Text = string.Format(Strings.Main_QueueSummary, fresh, ready, done);
        }
        ShowMissingToolsInSummary();
    }

    /// <summary>Brakujące narzędzia to problem instalacji - pokazujemy go na stałe pod listą.</summary>
    private void ShowMissingToolsInSummary()
    {
        IReadOnlyList<Tool> missing = _tools.Missing(Enum.GetValues<Tool>());
        if (missing.Count == 0) return;

        string warning = string.Format(Strings.Main_MissingTools, string.Join(", ", missing.Select(ToolSet.FileName)));
        TxtQueueSummary.Text = TxtQueueSummary.Text == "" ? warning : TxtQueueSummary.Text + "\n" + warning;
    }

    // ---------------------------------------------------------------------
    //  Wybór pliku
    // ---------------------------------------------------------------------

    /// <summary>Plik, którego dane (MediaInfo, mkvmerge -J) właśnie się wczytują; null = żaden.</summary>
    private FileItem? _loadingItem;

    /// <summary>Zaznaczenie zmienia program (powrót do pliku w trakcie analizy) - bez reakcji.</summary>
    private bool _revertingSelection;

    private async void LstFiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_revertingSelection || !_uiReady) return;

        // W trakcie krótkiej analizy innego pliku (KADR, odczyt pliku) zaznaczenie
        // wraca na niego, a okno mówi dlaczego. Pusta lista (nowy skan) i zmiany
        // w trakcie konwersji przechodzą. Pomiar rozmiarów w KONTENERZE nie
        // blokuje - działa w tle, w kolejce pomiarów.
        if (SelectedItem is not null && e.RemovedItems.OfType<FileItem>().FirstOrDefault() is FileItem previous
            && BlockingAnalysis() is string reason)
        {
            _revertingSelection = true;
            LstFiles.SelectedItem = previous;
            _revertingSelection = false;
            // Okno komunikatu po zakończeniu obsługi zdarzenia listy, nie w jej środku
            _ = Dispatcher.InvokeAsync(() => ShowMessage(reason, Strings.Busy_Title));
            return;
        }

        // Podgląd poprzedniego pliku nie jest już potrzebny. Wyzerowanie pola:
        // przerwana analiza nie uzna się za bieżącą i nie schowa wczytywania nowego pliku
        _previewCts?.Cancel();
        _previewCts = null;
        _scanCts?.Cancel();
        SetCropMode(accurate: false);   // każdy plik zaczyna od szybkiej analizy kadru (przerywa dokładną)
        _sizeFrames = null;
        _requestedPreview = null;
        Anim.StopPulse(TxtPreviewStatus);
        _containerCts?.Cancel();   // to samo dla odczytu kontenera (pomiar rozmiarów trwa dalej w kolejce)
        _containerCts = null;

        if (SelectedItem is not FileItem item)
        {
            ShowNoSelection();
            return;
        }

        TxtSelName.Text = item.Name;
        ShowFileLoading(item);

        // MediaInfo i odczyt kontenera (mkvmerge -J) jednocześnie - oba wyniki
        // zostają w pozycji listy, więc ponowny wybór pliku jest natychmiastowy
        bool analyze = item.Analysis is null && !item.AnalysisFailed;
        Task analysis = analyze ? AnalyzeAsync(item) : Task.CompletedTask;
        Task container = item.Container is null && item.ContainerError is null
            ? IdentifyAsync(item, CancellationToken.None)
            : Task.CompletedTask;

        if (analyze) Anim.StartSpin(SelSpinner);
        SelSpinner.Visibility = analyze ? Visibility.Visible : Visibility.Collapsed;
        _loadingItem = item;
        try
        {
            await Task.WhenAll(analysis, container);
        }
        finally
        {
            if (_loadingItem == item) _loadingItem = null;
            if (SelectedItem == item || SelectedItem is null)
            {
                Anim.StopSpin(SelSpinner);
                SelSpinner.Visibility = Visibility.Collapsed;
            }
        }
        if (SelectedItem != item) return;   // lista odświeżona w międzyczasie
        ShowSelectedFile(item);
    }

    /// <summary>
    /// Powód, dla którego nie można teraz przejść na inny plik: trwająca analiza
    /// w KADRZE albo odczyt danych wybranego pliku. Null = można. W trakcie
    /// konwersji zaznaczenie przesuwa się za konwertowanym plikiem.
    /// </summary>
    private string? BlockingAnalysis()
    {
        if (_running) return null;
        if (_previewCts is not null) return Strings.Busy_Preview;
        if (_loadingItem is not null) return Strings.Busy_File;
        return null;
    }

    /// <summary>
    /// Od razu po kliknięciu pliku: dane poprzedniego pliku znikają z KADRU
    /// i KONTENERA, a w ich miejscu kręci się wczytywanie. Bez tego przez kilka
    /// sekund analizy (duży plik 4K) panele pokazywałyby stary plik albo pustkę
    /// i program wyglądałby na zawieszony. Nakładki pokazują się z krótkim
    /// opóźnieniem, więc przy plikach już przeanalizowanych nic nie miga.
    /// </summary>
    private void ShowFileLoading(FileItem item)
    {
        if (item != _previewItem)
        {
            ViewOriginal.Visibility = Visibility.Hidden;
            ViewCropped.Visibility = Visibility.Hidden;
            UpdateZoomWindow();
        }
        LoadPreview.Show(item.Analysis is null && !item.AnalysisFailed ? Strings.Loading_Analyzing : Strings.Loading_Frame);
        TxtPreviewStatus.Text = "";   // to samo mówi nakładka; stan poprzedniego pliku już nie pasuje
        UpdateFrameSizesUi();

        UpdateSelectedSizes();
        UpdateSizeTestUi();   // próby nowego pliku zamiast poprzedniego

        TxtContainerFile.Text = item.Name;
        TxtContainerFileInfo.Text = "";
        if (_shownEditor is not null && _shownEditor != item.ContainerEditor) ShowContainerEditor(null);
        ShowMeasureBar(null);
        UpdateContainerModeUi();
        SetContainerStatus(Strings.Container_Reading);
        LoadContainer.Show(Strings.Loading_Container);
    }

    /// <summary>
    /// Lista odświeżona albo pusta - czyścimy dane poprzedniego pliku. Ustawienia
    /// konwersji zostają, żeby można je było od razu zapisać dla kolejnego pliku.
    /// </summary>
    private void ShowNoSelection()
    {
        TxtSelName.Text = Strings.Settings_NoFile;
        TxtDims.Text = "";
        BdgHdr.Visibility = Visibility.Collapsed;
        TxtSaveInfo.Text = Strings.Settings_SaveInfo;

        ViewOriginal.Visibility = Visibility.Hidden;
        ViewCropped.Visibility = Visibility.Hidden;
        _previewItem = null;
        UpdateZoomWindow();
        LoadPreview.Hide();
        Anim.StopSpin(SelSpinner);
        SelSpinner.Visibility = Visibility.Collapsed;
        TxtPreviewStatus.Text = Strings.Crop_StatusHint;
        UpdateCropInfo();
        UpdateFrameSizesUi();
        UpdateBudgetInfo();
        ShowContainerNoSelection();
        UpdateSelectedSizes();
        UpdateSizeTestUi();
    }

    /// <summary>
    /// Rozmiar wybranego pliku i samego wideo w pierwszym kafelku USTAWIEŃ -
    /// punkt odniesienia dla testu rozmiaru. Rozmiar wideo bywa znany dopiero
    /// po pomiarze w tle; do tego czasu w jego miejscu jest postęp.
    /// </summary>
    private void UpdateSelectedSizes()
    {
        FileItem? item = SelectedItem;
        PnlSelSizes.Visibility = item is null ? Visibility.Collapsed : Visibility.Visible;
        if (item is null) return;

        var file = new FileInfo(item.File.Path);
        TxtSelFileSize.Text = DisplayFormat.Size(file.Exists ? file.Length : null);

        long? video = item.Container?.VideoBytes;
        TxtSelVideoSize.Text = video is null && _sizeQueue.Contains(item)
            ? string.Format(Strings.Settings_MeasuringVideo, _sizeQueue.PercentOf(item))
            : DisplayFormat.Size(video);
    }

    /// <summary>MediaInfo dla pliku - wynik zostaje zapamiętany w pozycji listy.</summary>
    private async Task AnalyzeAsync(FileItem item)
    {
        if (!_tools.IsAvailable(Tool.MediaInfo))
        {
            item.AnalysisFailed = true;
            return;
        }

        TxtStatus.Text = string.Format(Strings.Main_Analyzing, item.Name);
        try
        {
            item.Analysis = await MediaAnalysis.AnalyzeAsync(_tools.PathOf(Tool.MediaInfo), item.File.Path);
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException
                                      or System.Text.Json.JsonException)
        {
            item.AnalysisFailed = true;
        }
        finally
        {
            // W czasie konwersji napis na pasku ustawia timer dashboardu
            if (!_running) TxtStatus.Text = Strings.Status_Ready;
        }
    }

    /// <summary>Wypełnia panele danymi wybranego pliku.</summary>
    private void ShowSelectedFile(FileItem item)
    {
        MediaAnalysis? info = item.Analysis;

        TxtDims.Text = info is { Width: > 0 } ? $"{info.Width} x {info.Height}"
                     : _tools.IsAvailable(Tool.MediaInfo) ? "" : Strings.Main_NoMediaInfo;

        string badge = item.AnalysisFailed ? Strings.Main_AnalysisFailedBadge : info?.Hdr.DisplayName ?? "SDR";
        if (badge != "SDR")
        {
            TxtHdrBadge.Text = badge;
            BdgHdr.Visibility = Visibility.Visible;
            Anim.FadeSlideIn(BdgHdr, fromY: 6, ms: 260);
        }
        else
        {
            BdgHdr.Visibility = Visibility.Collapsed;
        }

        // Czas klatki: środek filmu. Czas wpisany ręcznie zostaje, dopóki
        // podgląd dotyczy tego samego pliku - innemu filmowi by nie pasował
        if (item != _previewItem) TxtFrameTime.Text = CropDetector.DefaultFrameTime(info?.DurationSeconds);

        // Crop startowy: zapamiętany w tej sesji albo pełna klatka
        if (item.Crop != "") TxtCrop.Text = item.Crop;
        else if (info is { Width: > 0 }) TxtCrop.Text = $"{info.Width}:{info.Height}";

        // Plik z zapisanymi ustawieniami -> ładujemy je do paneli. Dotyczy też
        // pliku konwertowanego - panele pokazują wtedy ustawienia tego pliku.
        ConversionSettings? saved = null;
        bool inQueue = item.Status is FileItemStatus.Ready or FileItemStatus.Converting or FileItemStatus.Paused;
        if (inQueue && File.Exists(item.File.SettingsPath))
        {
            try
            {
                saved = SettingsFile.Load(item.File.SettingsPath);
                ApplySettingsToUi(saved);
                TxtSaveInfo.Text = item.Status == FileItemStatus.Ready
                    ? Strings.Settings_LoadedExisting
                    : Strings.Settings_ConvertingPreview;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
            {
                TxtSaveInfo.Text = string.Format(Strings.Settings_ReadFailed, ex.Message);
            }
        }
        else if (item.Status == FileItemStatus.Done)
        {
            TxtSaveInfo.Text = Strings.Settings_DoneReadOnly;
        }
        else
        {
            TxtSaveInfo.Text = Strings.Settings_SaveInfo;
        }

        // Jawne odświeżenie - gdy nowy plik ma identyczny crop jak poprzedni,
        // TextChanged nie zadziała, a rozdzielczość źródła może być inna
        UpdateCropInfo();
        UpdateModeUi();

        // Kadr jest analizowany dopiero po wejściu w zakładkę KADR - bez tego zostaje pełna klatka
        UpdateFrameSizesUi();
        _requestedPreview = item;
        LoadPreview.Hide();
        StartRequestedPreview();

        // Zawartość kontenera w tle; zapisany plan (albo jego brak) jest wiążący jak crop
        StartContainerAnalysis(item, saved);
    }

    // ---------------------------------------------------------------------
    //  Zaznaczenie podąża za konwersją
    // ---------------------------------------------------------------------

    /// <summary>Plik aktualnie konwertowany (pulsuje na liście).</summary>
    private FileItem? _convertingItem;

    /// <summary>
    /// Gdy kolejka przechodzi do kolejnego pliku, lista sama przeskakuje na
    /// ten plik: podświetlenie, przewinięcie i jego ustawienia w panelach.
    /// Poprzedni plik dostaje stan odczytany z dysku (ukończony albo z
    /// powrotem gotowy, jeśli któryś krok się nie udał).
    /// </summary>
    private void SyncSelectionToConverting(VideoFile file)
    {
        _convertingItem?.RefreshStatusFromDisk();
        _convertingItem = null;

        // Dopasowanie po pełnej ścieżce (nazwy mogą się powtarzać w różnych
        // folderach), awaryjnie po nazwie
        FileItem? target = _files.FirstOrDefault(f => f.File.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase))
                        ?? _files.FirstOrDefault(f => f.Name.Equals(file.Name, StringComparison.OrdinalIgnoreCase));
        if (target is null) return;

        target.Status = _pauseActive ? FileItemStatus.Paused : FileItemStatus.Converting;
        _convertingItem = target;
        UpdateQueueSummary();   // poprzedni plik mógł właśnie przejść do ukończonych
        _ = RefreshFinishedAsync();

        if (LstFiles.SelectedItem != target) LstFiles.SelectedItem = target;
        LstFiles.ScrollIntoView(target);
    }
}
