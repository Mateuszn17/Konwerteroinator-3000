using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// Zakładka PRZEKONWERTOWANE: ukończone pliki FINAL_*.mkv znalezione w folderze
// roboczym i porównanie ich rozmiaru ze źródłem. Stan czytany jest z dysku,
// tak jak stan plików na liście - nie ma osobnego rejestru konwersji.
public partial class MainWindow
{
    private readonly ObservableCollection<FinishedItem> _finished = [];

    /// <summary>Numer ostatniego odświeżenia - wynik starszego, wolniejszego jest pomijany.</summary>
    private int _finishedScan;

    /// <summary>Odczyt szczegółów; gdy trwa, pętla sama weźmie pozycje dodane w międzyczasie.</summary>
    private Task _finishedReading = Task.CompletedTask;

    /// <summary>Trwa przenoszenie do wspólnego folderu - w tym czasie nikt nie może trzymać plików otwartych.</summary>
    private bool _movingFinished;

    /// <summary>
    /// Wyszukuje ukończone pliki w folderze roboczym. Pozycje bez zmian na dysku
    /// zostają razem z odczytanymi szczegółami; najnowsze są na górze.
    /// </summary>
    private async Task RefreshFinishedAsync()
    {
        int scan = ++_finishedScan;
        string root = _scannedRoot;
        Dictionary<string, FinishedItem> known = _finished.ToDictionary(f => f.FinalPath, StringComparer.OrdinalIgnoreCase);

        List<FinishedItem> found;
        try
        {
            found = await Task.Run(() => VideoLibrary.ScanFinished(root)
                                                     .Select(v => Describe(v, known)).OfType<FinishedItem>()
                                                     .OrderByDescending(f => f.FinishedAt).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;   // folder zniknął w trakcie - powie o tym skan listy plików
        }
        if (scan != _finishedScan || _closing) return;

        _finished.Clear();
        foreach (FinishedItem item in found)
        {
            item.Source = item.Video.Source is VideoFile source
                ? _files.FirstOrDefault(f => f.File.Path.Equals(source.Path, StringComparison.OrdinalIgnoreCase))
                : null;
            item.PropertyChanged -= FinishedItem_PropertyChanged;   // pozycja z poprzedniego skanu jest już podpięta
            item.PropertyChanged += FinishedItem_PropertyChanged;
            _finished.Add(item);
        }
        UpdateFinished();
        StartReadingFinished();

        // Działa w puli wątków (odczyt rozmiarów z dysku), więc nie dotyka okna
        static FinishedItem? Describe(FinishedVideo video, Dictionary<string, FinishedItem> known)
        {
            try
            {
                var fresh = new FinishedItem(video);
                bool same = known.TryGetValue(video.FinalPath, out FinishedItem? old) && old.Video == video
                            && (old.FinalBytes, old.FinishedAt, old.SourceBytes) == (fresh.FinalBytes, fresh.FinishedAt, fresh.SourceBytes);
                return same ? old : fresh;
            }
            catch (IOException)
            {
                return null;   // plik usunięty między wyszukaniem a odczytem rozmiaru
            }
        }
    }

    /// <summary>Uruchamia odczyt szczegółów, o ile zakładka jest widoczna i odczyt jeszcze nie trwa.</summary>
    private void StartReadingFinished()
    {
        if (_finishedReading.IsCompleted) _finishedReading = ReadFinishedDetailsAsync();
    }

    /// <summary>
    /// Rozmiary wideo i opis obrazu - czytane dopiero przy pokazaniu zakładki,
    /// plik po pliku. Źródło bez statystyk ścieżek trafia do tej samej kolejki
    /// pomiarów w tle co w KONTENERZE.
    /// </summary>
    private async Task ReadFinishedDetailsAsync()
    {
        while (!_closing && !_movingFinished && PanelFinished.Visibility == Visibility.Visible
               && _finished.FirstOrDefault(f => !f.DetailsRead) is FinishedItem item)
        {
            item.DetailsRead = true;
            Task source = item.Source is { Container: null, ContainerError: null } unread
                ? IdentifyAsync(unread, CancellationToken.None)
                : Task.CompletedTask;
            await Task.WhenAll(source, ReadFinalAsync(item));
            if (_closing) return;

            if (item.Source is FileItem known && _files.Contains(known) && NeedsSizeMeasure(known)) _sizeQueue.Enqueue(known);
            UpdateFinished();
        }
    }

    /// <summary>Kontener i obraz ukończonego pliku; czego nie da się odczytać, zostaje w wierszu jako "---".</summary>
    private async Task ReadFinalAsync(FinishedItem item)
    {
        try
        {
            if (_tools.IsAvailable(Tool.MkvMerge))
            {
                item.Container = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), item.FinalPath);
            }
            if (_tools.IsAvailable(Tool.MediaInfo))
            {
                item.Analysis = await MediaAnalysis.AnalyzeAsync(_tools.PathOf(Tool.MediaInfo), item.FinalPath);
            }
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException or JsonException)
        {
            // Plik uszkodzony albo usunięty w trakcie odczytu - rozmiar całego pliku i tak jest znany
        }
    }

    /// <summary>Wiersze i podsumowanie - po skanie, odczycie szczegółów i przy postępie pomiaru.</summary>
    private void UpdateFinished()
    {
        foreach (FinishedItem item in _finished)
        {
            bool measuring = item.Source is FileItem source && _sizeQueue.Contains(source);
            item.Refresh(measuring ? _sizeQueue.PercentOf(item.Source!) : null);
        }

        bool any = _finished.Count > 0;
        PnlFinished.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        TxtFinishedEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        // Sumy tylko z plików, które mają z czym się porównać
        List<FinishedItem> comparable = [.. _finished.Where(f => f.SourceBytes is not null)];
        var total = new SizeDelta(comparable.Sum(f => f.SourceBytes), comparable.Sum(f => f.FinalBytes));
        bool hasTotal = comparable.Count > 0;
        TxtFinishedCount.Text = $"{_finished.Count}";
        TxtFinishedBefore.Text = hasTotal ? DisplayFormat.Size(total.Before) : DisplayFormat.Unknown;
        TxtFinishedAfter.Text = hasTotal ? DisplayFormat.Size(total.After) : DisplayFormat.Unknown;
        TxtFinishedDelta.Text = hasTotal ? total.BytesText : DisplayFormat.Unknown;
        TxtFinishedPercent.Text = hasTotal ? total.PercentText : DisplayFormat.Unknown;
        TxtFinishedDelta.Foreground = TxtFinishedPercent.Foreground = total.Brush;

        int withoutSource = _finished.Count - comparable.Count;
        TxtFinishedNote.Text = withoutSource > 0 ? string.Format(Strings.Finished_WithoutSource, Plural.Files(withoutSource)) : "";
        TxtFinishedNote.Visibility = withoutSource > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFinishedActions();
    }

    // ---------------------------------------------------------------------
    //  Przenoszenie do wspólnego folderu
    // ---------------------------------------------------------------------

    /// <summary>Przyciski przenoszenia i pole "zaznacz wszystkie" według zaznaczonych wierszy.</summary>
    private void UpdateFinishedActions()
    {
        int selected = _finished.Count(f => f.IsSelected);
        bool canMove = !_running && !_movingFinished;

        BtnMoveAll.IsEnabled = canMove && _finished.Count > 0;
        BtnMoveSelected.IsEnabled = canMove && selected > 0;
        BtnMoveSelected.Content = string.Format(Strings.Finished_MoveSelected, selected);
        ChkFinishedAll.IsChecked = selected == 0 ? false : selected == _finished.Count ? true : null;   // null = część

        TxtFinishedTarget.Text = _running
            ? Strings.Finished_MoveBlocked
            : string.Format(Strings.Finished_Target, FinishedFolder.PathFor(_scannedRoot));
    }

    /// <summary>Zmiana zaznaczenia wiersza - także z klawiatury i przez czytnik ekranu, bez zdarzenia Click.</summary>
    private void FinishedItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FinishedItem.IsSelected)) UpdateFinishedActions();
    }

    private void ChkFinishedAll_Click(object sender, RoutedEventArgs e)
    {
        bool select = _finished.Any(f => !f.IsSelected);   // część albo nic -> wszystkie, wszystkie -> nic
        foreach (FinishedItem item in _finished) item.IsSelected = select;
        UpdateFinishedActions();
    }

    private async void BtnMoveAll_Click(object sender, RoutedEventArgs e) => await MoveFinishedAsync([.. _finished]);

    private async void BtnMoveSelected_Click(object sender, RoutedEventArgs e) =>
        await MoveFinishedAsync([.. _finished.Where(f => f.IsSelected)]);

    /// <summary>
    /// Przenosi ukończone pliki z folderów filmów do wspólnego folderu, który
    /// program dalej pomija. Plik, którego nie da się przenieść (np. otwarty
    /// w odtwarzaczu), zostaje na miejscu i nie zatrzymuje pozostałych.
    /// </summary>
    private async Task MoveFinishedAsync(List<FinishedItem> items)
    {
        if (items.Count == 0 || _running || _movingFinished) return;

        _movingFinished = true;
        UpdateFinishedActions();
        string root = _scannedRoot;
        var problems = new List<string>();
        int moved = 0;
        try
        {
            await _finishedReading;   // mkvmerge albo MediaInfo mogą właśnie czytać któryś z plików
            foreach (FinishedItem item in items)
            {
                try
                {
                    await Task.Run(() => FinishedFolder.MoveIn(item.Video, root));
                    moved++;
                    item.Source?.RefreshStatusFromDisk();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    problems.Add($"{Path.GetFileName(item.FinalPath)}: {ex.Message}");
                }
            }
        }
        finally
        {
            _movingFinished = false;
        }
        if (_closing) return;

        TxtFinishedInfo.Text = moved > 0
            ? string.Format(Strings.Finished_Moved, Plural.Files(moved), FinishedFolder.PathFor(root))
            : "";
        await RefreshFinishedAsync();
        if (problems.Count > 0) ShowProblems(Strings.Finished_MoveFailed, problems, Strings.Finished_MoveTitle);
    }
}
