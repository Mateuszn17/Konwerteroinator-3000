using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;
using Microsoft.Win32;

namespace Konwerteroinator;

// Panel KONTENER: zawartość pliku wynikowego - ścieżki audio i napisów
// (wybór, kolejność, język, nazwa, flagi), dodane pliki, załączniki,
// rozdziały, tytuł i rozmiary wszystkich elementów.
public partial class MainWindow
{
    /// <summary>Odczyt kontenera i przygotowanie edytora dla pokazanego pliku; wybór innego pliku go przerywa.</summary>
    private CancellationTokenSource? _containerCts;

    /// <summary>
    /// Pomiary rozmiarów ścieżek w tle - po kolei, niezależnie od tego, który
    /// plik jest wybrany. Tworzona w konstruktorze okna (potrzebuje ścieżki ffmpeg).
    /// </summary>
    private readonly ContainerSizeQueue _sizeQueue;

    /// <summary>Edytor pokazany w panelu - edytor wybranego pliku; null = brak danych.</summary>
    private ContainerEditor? _shownEditor;

    /// <summary>Tytuł i rok wpisywane przez kod (zmiana pliku albo trybu) - wtedy TextChanged nie zmienia edytora.</summary>
    private bool _settingContainerTitle;

    /// <summary>Zapisany plan pokazanego pliku nie pasuje do pliku (opis problemu); null = pasuje albo brak planu.</summary>
    private string? _containerPlanProblem;

    /// <summary>Napis stanu pulsuje - kolejne zmiany tekstu nie restartują animacji.</summary>
    private bool _containerStatusPulsing;

    // ---------------------------------------------------------------------
    //  Odczyt zawartości i pomiar rozmiarów
    // ---------------------------------------------------------------------

    /// <summary>
    /// Pokazuje zawartość kontenera wybranego pliku ("mkvmerge -J", ułamek
    /// sekundy). Gdy kontener nie ma tagów statystyk, plik trafia do kolejki
    /// pomiarów rozmiarów w tle - można w tym czasie przejść na inny plik.
    /// Wyniki zostają zapamiętane w pozycji listy.
    /// </summary>
    /// <param name="saved">
    /// Zapisane ustawienia pliku; null = plik bez ustawień. Zapisany plan
    /// (albo jego brak) jest wiążący - tak jak crop z settings.txt.
    /// </param>
    private async void StartContainerAnalysis(FileItem item, ConversionSettings? saved)
    {
        _containerCts?.Cancel();
        var cts = new CancellationTokenSource();
        _containerCts = cts;
        _containerPlanProblem = null;

        TxtContainerFile.Text = item.Name;
        TxtContainerFileInfo.Text = "";
        if (_shownEditor is not null && _shownEditor != item.ContainerEditor) ShowContainerEditor(null);

        try
        {
            if (item.Container is null && item.ContainerError is null)
            {
                SetContainerStatus(Strings.Container_Reading, pulse: true);
                await IdentifyAsync(item, cts.Token);
            }
            if (cts != _containerCts || SelectedItem != item) return;   // w międzyczasie wybrano inny plik

            if (item.Container is not ContainerInfo info)
            {
                ShowContainerEditor(null);
                return;   // napis o błędzie odczytu ustawi finally
            }

            TxtContainerFileInfo.Text = string.Format(Strings.Container_FileInfo, DisplayFormat.Size(info.FileSizeBytes),
                DisplayFormat.Duration(info.DurationSeconds is double d ? TimeSpan.FromSeconds(d) : null), info.Tracks.Count);

            string? planProblem = await PrepareEditorAsync(item, info, saved, cts.Token);
            if (cts != _containerCts || SelectedItem != item) return;

            // Kontener bez tagów statystyk - pomiar do kolejki w tle. Plik, którego
            // zapisany plan nie pasuje, nie jest mierzony: napis mówi wtedy o planie.
            _containerPlanProblem = planProblem;
            if (planProblem is null && NeedsSizeMeasure(item)) _sizeQueue.Enqueue(item);
            item.ContainerEditor?.SetMeasuring(_sizeQueue.Contains(item));
            ShowContainerEditor(item.ContainerEditor);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Wybrano inny plik - jego odczyt już trwa
        }
        finally
        {
            if (cts == _containerCts)
            {
                _containerCts = null;
                LoadContainer.Hide();
                UpdateContainerStatus();
                UpdateAnalysisButtons();
            }
            cts.Dispose();
        }
    }

    /// <summary>Plik czeka na pomiar rozmiarów: kontener bez tagów statystyk, pomiar nie przerwany i nie zakończony błędem.</summary>
    private bool NeedsSizeMeasure(FileItem item) =>
        item.Container is { HasUnknownSizes: true } && !item.ContainerAnalysisCancelled
        && item.ContainerMeasureError is null && _tools.IsAvailable(Tool.Ffmpeg);

    /// <summary>
    /// PRZERWIJ ANALIZĘ, gdy plik jest w kolejce pomiarów (czeka, jest mierzony
    /// albo wstrzymany), ANALIZUJ PONOWNIE po przerwaniu albo błędzie.
    /// Przerwanie nie zmienia planu kontenera - edycja zostaje dostępna, bo plan
    /// nie zależy od rozmiarów; brakuje tylko rozmiarów ścieżek.
    /// </summary>
    private void BtnContainerAnalysis_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is not FileItem item) return;

        if (_sizeQueue.Contains(item))
        {
            item.ContainerAnalysisCancelled = true;
            _sizeQueue.Cancel(item);   // zdarzenie Changed odświeży napis i przyciski
            return;
        }

        if (!item.ContainerAnalysisCancelled && item.ContainerMeasureError is null) return;
        item.ContainerAnalysisCancelled = false;
        item.ContainerMeasureError = null;
        StartContainerAnalysis(item, LoadSavedSettings(item));
    }

    /// <summary>
    /// NADAJ PRIORYTET: pomiar tego pliku rusza od razu, a bieżący zostaje
    /// wstrzymany i wróci do pracy od miejsca, w którym stanął, gdy ten się skończy.
    /// </summary>
    private void BtnContainerPriority_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is FileItem item) _sizeQueue.Prioritize(item);
    }

    /// <summary>Zmiana w kolejce pomiarów - także pomiaru innego pliku, bo napis pliku czekającego podaje jego postęp.</summary>
    private void SizeQueue_Changed()
    {
        if (_closing) return;
        UpdateContainerStatus();
        UpdateAnalysisButtons();
        UpdateSelectedSizes();
        if (_sizeTest?.IsMeasuring == true) UpdateSizeTestUi();   // test czeka na rozmiar wideo w źródle
        if (PanelFinished.Visibility == Visibility.Visible) UpdateFinished();   // postęp pomiaru źródeł
    }

    /// <summary>Zapisane ustawienia pliku (w kolejce) - jak przy wyborze pliku; null = brak albo nieczytelne.</summary>
    private static ConversionSettings? LoadSavedSettings(FileItem item)
    {
        bool inQueue = item.Status is FileItemStatus.Ready or FileItemStatus.Converting or FileItemStatus.Paused;
        if (!inQueue || !File.Exists(item.File.SettingsPath)) return null;
        try
        {
            return SettingsFile.Load(item.File.SettingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            return null;
        }
    }

    /// <summary>mkvmerge -J; błąd zostaje zapamiętany w pozycji listy (bez ponawiania przy każdym kliknięciu).</summary>
    private async Task IdentifyAsync(FileItem item, CancellationToken ct)
    {
        if (!_tools.IsAvailable(Tool.MkvMerge))
        {
            item.ContainerError = Strings.Container_NoMkvmerge;
            return;
        }

        try
        {
            ContainerInfo info = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), item.File.Path, ct);
            if (_tools.IsAvailable(Tool.Ffmpeg))
            {
                info = info with { ReleaseDate = await FileTags.ReadReleaseDateAsync(_tools.PathOf(Tool.Ffmpeg), item.File.Path, ct) };
            }
            item.Container = info;
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException or JsonException)
        {
            item.ContainerError = ex.Message;
        }
    }

    /// <summary>
    /// Edytor dla pliku. Plik z zapisanymi ustawieniami dostaje stan z dysku:
    /// zapisany plan (edycja włączona) albo przepisanie bez zmian. Plik bez
    /// ustawień zachowuje edycje z tej sesji. Zwraca opis niezgodności, gdy
    /// zapisany plan nie pasuje już do pliku.
    /// </summary>
    private async Task<string?> PrepareEditorAsync(FileItem item, ContainerInfo info, ConversionSettings? saved,
                                                   CancellationToken ct)
    {
        if (saved?.Container is ContainerPlan plan)
        {
            string? problem = plan.FindSourceProblem(info);
            if (problem is null)
            {
                item.ContainerEditor = ContainerEditor.FromPlan(info, plan, await IdentifyExternalsAsync(plan, ct));
                return null;
            }
            item.ContainerEditor = ContainerEditor.FromSource(info);
            return problem;
        }

        item.ContainerEditor ??= ContainerEditor.FromSource(info);
        if (saved is not null) item.ContainerEditor.SetEnabled(false);
        return null;
    }

    /// <summary>Opis dodanych plików z planu (do listy); plik, którego nie da się odczytać, jest pomijany.</summary>
    private async Task<Dictionary<string, ContainerInfo>> IdentifyExternalsAsync(ContainerPlan plan, CancellationToken ct)
    {
        var result = new Dictionary<string, ContainerInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in plan.Tracks.Where(t => t.IsExternal).Select(t => t.File).Distinct())
        {
            if (!File.Exists(file)) continue;
            try
            {
                result[file] = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), file, ct);
            }
            catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException or JsonException)
            {
                // Brak szczegółów w wierszu; problem zgłosi zapis albo konwersja
            }
        }
        return result;
    }

    // ---------------------------------------------------------------------
    //  Pokazywanie
    // ---------------------------------------------------------------------

    /// <summary>
    /// Napis stanu i pasek pomiaru dla pokazanego pliku, wyliczane od nowa
    /// z jego stanu i stanu kolejki pomiarów. W trakcie odczytu pliku zostaje
    /// napis "Odczytuję..." (nakładka wczytywania i tak zasłania panel).
    /// </summary>
    private void UpdateContainerStatus()
    {
        if (_containerCts is not null || _loadingItem is not null) return;
        if (SelectedItem is not FileItem item)
        {
            ShowMeasureBar(null);
            SetContainerStatus(Strings.Container_StatusHint);
            return;
        }

        SizeMeasureState? state = _sizeQueue.StateOf(item);
        double percent = _sizeQueue.PercentOf(item);
        double? bar = null;
        bool pulse = false;
        string text;

        if (item.Container is not ContainerInfo info)
        {
            text = string.Format(Strings.Container_ReadFailed, item.ContainerError);
        }
        else if (_containerPlanProblem is not null)
        {
            text = string.Format(Strings.Container_PlanMismatch, _containerPlanProblem);
        }
        else if (state == SizeMeasureState.Running)
        {
            text = string.Format(_sizeQueue.YieldToConversion ? Strings.Container_MeasuringYielding : Strings.Container_MeasuringPercent,
                                 percent);
            (bar, pulse) = (percent, true);
        }
        else if (state == SizeMeasureState.Suspended)
        {
            text = string.Format(Strings.Container_MeasureSuspended, percent) + CurrentMeasureNote();
            bar = percent;
        }
        else if (state == SizeMeasureState.Waiting)
        {
            text = string.Format(Strings.Container_MeasureWaiting, _sizeQueue.WaitingAhead(item)) + CurrentMeasureNote();
            pulse = true;
        }
        else if (!info.HasUnknownSizes)
        {
            text = item.ContainerSizesMeasured ? Strings.Container_SizesMeasured : Strings.Container_SizesFromTags;
        }
        else if (item.ContainerAnalysisCancelled)
        {
            text = Strings.Container_AnalysisCancelled;   // nie rusza sam - do wyboru ANALIZUJ PONOWNIE
        }
        else if (item.ContainerMeasureError is string error)
        {
            text = string.Format(Strings.Container_MeasureFailed, error);
        }
        else
        {
            text = _tools.IsAvailable(Tool.Ffmpeg) ? "" : Strings.Crop_NoFfmpeg;
        }

        ShowMeasureBar(bar);
        SetContainerStatus(text, pulse);
    }

    /// <summary>" Teraz mierzony: plik - 45 %." - dla pliku, który czeka albo jest wstrzymany.</summary>
    private string CurrentMeasureNote() =>
        _sizeQueue.Current is FileItem current
            ? " " + string.Format(Strings.Container_MeasureNow, current.Name, _sizeQueue.PercentOf(current))
            : "";

    /// <summary>Ostatni postęp pomiaru - pasek odtwarza go po zmianie rozmiaru (np. przy powrocie na zakładkę).</summary>
    private double _measurePercent;

    /// <summary>Pasek postępu pomiaru rozmiarów; null chowa pasek.</summary>
    private void ShowMeasureBar(double? percent)
    {
        if (percent is not double p)
        {
            PbMeasureBack.Visibility = Visibility.Collapsed;
            return;
        }
        _measurePercent = p;
        if (PbMeasureBack.Visibility != Visibility.Visible)
        {
            PbMeasureBack.Visibility = Visibility.Visible;
            Anim.SnapBarWidth(PbMeasureBack, PbMeasureFill, p);
            return;
        }
        Anim.SetBarWidth(PbMeasureBack, PbMeasureFill, p);
    }

    private void PbMeasureBack_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Anim.SnapBarWidth(PbMeasureBack, PbMeasureFill, _measurePercent);

    private void ShowContainerNoSelection()
    {
        _containerCts?.Cancel();
        _containerPlanProblem = null;
        LoadContainer.Hide();
        ShowMeasureBar(null);
        ShowContainerEditor(null);
        TxtContainerFile.Text = Strings.Settings_NoFile;
        TxtContainerFileInfo.Text = "";
        SetContainerStatus(Strings.Container_StatusHint);
    }

    /// <summary>Podpina edytor pod listę i kafelki; null = pusta lista.</summary>
    private void ShowContainerEditor(ContainerEditor? editor)
    {
        if (_shownEditor is not null) _shownEditor.Changed -= ContainerEditor_Changed;
        _shownEditor = editor;
        if (editor is not null) editor.Changed += ContainerEditor_Changed;

        LstContainer.ItemsSource = editor?.Rows;
        LstContainerSources.ItemsSource = editor?.Sources;
        UpdateContainerModeUi();
        UpdateContainerSummary();
        if (editor is not null) Anim.FadeSlideIn(LstContainer, fromY: 8, ms: 260);
    }

    private void ContainerEditor_Changed(object? sender, EventArgs e) => UpdateContainerSummary();

    private void SetContainerStatus(string text, bool pulse = false)
    {
        TxtContainerStatus.Text = text;
        if (pulse == _containerStatusPulsing) return;   // postęp pomiaru zmienia tylko tekst

        _containerStatusPulsing = pulse;
        if (pulse) Anim.StartPulse(TxtContainerStatus, to: 0.45, ms: 600);
        else Anim.StopPulse(TxtContainerStatus);
    }

    /// <summary>Karty przełącznika jak karty trybu w USTAWIENIACH; przy wyłączonej edycji lista tylko pokazuje stan źródła.</summary>
    private void UpdateContainerModeUi()
    {
        bool hasEditor = _shownEditor is not null;
        bool editing = _shownEditor?.IsEnabled == true;

        // Bez edycji pola pokazują to, co odczytano z pliku - właśnie to trafi do wyniku
        _settingContainerTitle = true;
        TxtContainerTitle.Text = (editing ? _shownEditor?.Title : _shownEditor?.Source.Title) ?? "";
        TxtContainerYear.Text = (editing ? _shownEditor?.Year : _shownEditor?.Source.Year) ?? "";
        _settingContainerTitle = false;
        TxtContainerTitleHint.Text = editing ? Strings.Container_TitleHintEdit : Strings.Container_NotInFile;
        TxtContainerYearHint.Text = editing ? Strings.Container_YearHintEdit : Strings.Container_NotInFile;
        TxtContainerTitle.IsReadOnly = TxtContainerYear.IsReadOnly = !editing;   // nie "wyłączone" - wyszarzony tekst słabo widać
        TxtContainerTitle.IsEnabled = TxtContainerYear.IsEnabled = hasEditor;
        UpdateContainerTitleHints();

        BtnContainerKeep.Background = editing ? ModeInactiveBack : ModeActiveBack;
        BtnContainerKeep.BorderBrush = editing ? ModeInactiveBorder : ModeActiveBorder;
        BtnContainerEdit.Background = editing ? ModeActiveBack : ModeInactiveBack;
        BtnContainerEdit.BorderBrush = editing ? ModeActiveBorder : ModeInactiveBorder;

        BtnContainerKeep.IsEnabled = BtnContainerEdit.IsEnabled = hasEditor;
        BtnContainerAdd.IsEnabled = BtnContainerReset.IsEnabled = editing;
        UpdateAnalysisButtons();
    }

    /// <summary>
    /// Przyciski pod przełącznikiem: PRZERWIJ ANALIZĘ, gdy plik jest w kolejce
    /// pomiarów, ANALIZUJ PONOWNIE po przerwaniu albo błędzie, NADAJ PRIORYTET,
    /// gdy plik czeka albo jest wstrzymany (mierzony jest inny plik).
    /// </summary>
    private void UpdateAnalysisButtons()
    {
        FileItem? item = _containerCts is null && _loadingItem is null ? SelectedItem : null;   // w trakcie odczytu pliku bez przycisków
        SizeMeasureState? state = item is null ? null : _sizeQueue.StateOf(item);
        bool queued = state is not null;
        bool retry = item is not null && _shownEditor is not null && !queued
                     && (item.ContainerAnalysisCancelled || item.ContainerMeasureError is not null);

        BtnContainerAnalysis.Content = queued ? Strings.Container_CancelAnalysis : Strings.Container_RetryAnalysis;
        BtnContainerAnalysis.ToolTip = queued ? Strings.Container_CancelAnalysisTooltip : Strings.Container_RetryAnalysisTooltip;
        BtnContainerAnalysis.Visibility = queued || retry ? Visibility.Visible : Visibility.Collapsed;

        BtnContainerPriority.Visibility = state is SizeMeasureState.Waiting or SizeMeasureState.Suspended
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// Ile danych ubędzie i przybędzie względem filmu (nad listą ścieżek) oraz wszystko, co zależy
    /// od zawartości kontenera i rozmiarów jego ścieżek.
    /// </summary>
    private void UpdateContainerSummary()
    {
        UpdateSelectedSizes();
        UpdateCopyInfo();
        UpdateContainerVideo();
        UpdateSizeTestEstimates();   // rozmiar wideo w źródle mógł się właśnie zmierzyć

        ContainerSummary? sizes = _shownEditor?.Summarize();
        TxtSumRemoved.Text = DisplayFormat.Size(sizes?.RemovedBytes);
        TxtSumAdded.Text = DisplayFormat.Size(sizes?.AddedBytes);
    }

    /// <summary>
    /// Wiersz wideo filmu: czy obraz będzie kodowany, czy przepisany, i co z niego
    /// powstanie - rozmiar po przycięciu i skalowaniu oraz enkoder.
    /// </summary>
    private void UpdateContainerVideo()
    {
        if (_shownEditor is not ContainerEditor editor) return;
        MediaAnalysis? media = SelectedItem?.Analysis;

        if (_mode is null)
        {
            editor.SetVideoOutcome(ContainerOutcome.Undecided, "");
            return;
        }
        if (_mode == ConversionMode.Copy)
        {
            StreamCrop? crop = media is { Width: > 0 } && CropSize.TryParse(TxtCrop.Text, out CropSize wanted)
                ? StreamCrop.For(media, wanted)
                : null;
            string result = "";
            if (crop is { IsEmpty: false })
            {
                CropSize size = crop.ApplyTo(media!);
                result = string.Format(Strings.Container_VideoNewCrop, $"{size.Width}x{size.Height}");
            }
            editor.SetVideoOutcome(ContainerOutcome.Copied, result);
            return;
        }

        bool gpu = ChkGpu.IsChecked == true;
        CropSize? frame = CropSize.TryParse(TxtCrop.Text, out CropSize c) ? c : null;
        BudgetEstimate output = BudgetEstimate.Calculate(Defaults.SizeLimitGiBPerHour, media?.Width ?? 0, media?.Height ?? 0, frame,
                                                         CmbResolution.SelectedIndex, 0, 0);
        string dimensions = output.OutputWidth > 0 ? $" {output.OutputWidth}x{output.OutputHeight}" : "";
        editor.SetVideoOutcome(ContainerOutcome.Encoded, $"HEVC{dimensions} ({(gpu ? "NVENC" : "x265")})");
    }

    // ---------------------------------------------------------------------
    //  Przyciski
    // ---------------------------------------------------------------------

    private void BtnContainerKeep_Click(object sender, RoutedEventArgs e) => SetContainerEditing(false);

    private void BtnContainerEdit_Click(object sender, RoutedEventArgs e) => SetContainerEditing(true);

    private void SetContainerEditing(bool enabled)
    {
        _shownEditor?.SetEnabled(enabled);
        UpdateContainerModeUi();
    }

    private void TxtContainerTitle_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!_settingContainerTitle && _shownEditor is not null) _shownEditor.Title = TxtContainerTitle.Text;
        UpdateContainerTitleHints();
    }

    private void TxtContainerYear_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!_settingContainerTitle && _shownEditor is not null) _shownEditor.Year = TxtContainerYear.Text;
        UpdateContainerTitleHints();
    }

    /// <summary>W polu roku dają się wpisać tylko cyfry.</summary>
    private void TxtContainerYear_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e) =>
        e.Handled = !e.Text.All(char.IsAsciiDigit);

    /// <summary>Szary napis w pustym polu: czego nie ma w pliku albo co oznacza puste pole.</summary>
    private void UpdateContainerTitleHints()
    {
        bool hasEditor = _shownEditor is not null;
        TxtContainerTitleHint.Visibility = hasEditor && TxtContainerTitle.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtContainerYearHint.Visibility = hasEditor && TxtContainerYear.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Dodanie ścieżek audio i napisów z innych plików (np. lektor .ac3, napisy .srt).</summary>
    private async void BtnContainerAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_shownEditor is not ContainerEditor editor || SelectedItem is not FileItem item) return;

        var dialog = new OpenFileDialog
        {
            Title = Strings.Container_AddDialogTitle,
            Filter = Strings.Container_AddFilter,
            Multiselect = true,
            InitialDirectory = item.File.Directory,
        };
        if (dialog.ShowDialog(this) != true) return;

        BtnContainerAdd.IsEnabled = false;
        var messages = new List<string>();
        try
        {
            foreach (string path in dialog.FileNames)
            {
                string name = Path.GetFileName(path);
                try
                {
                    ContainerInfo info = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), path);
                    info = await MeasureExternalAsync(path, info);
                    int added = editor.AddExternal(path, info);
                    messages.Add(string.Format(added > 0 ? Strings.Container_Added
                                               : info.AudioAndSubtitles.Any() ? Strings.Container_AlreadyAdded
                                               : Strings.Container_AddedNothing, name, added));
                }
                catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException or JsonException)
                {
                    messages.Add(string.Format(Strings.Container_AddFailed, name, ex.Message));
                }
            }
        }
        finally
        {
            UpdateContainerModeUi();
        }
        SetContainerStatus(string.Join("  ", messages));
    }

    /// <summary>
    /// Dodawany plik z kilkoma ścieżkami i bez tagów statystyk (np. MKV z ffmpeg)
    /// jest mierzony od razu - to zwykle małe pliki audio i napisów. Plik
    /// z jedną ścieżką nie potrzebuje pomiaru (rozmiar ścieżki = rozmiar pliku).
    /// Nieudany pomiar nie blokuje dodania - rozmiar zostaje nieznany.
    /// </summary>
    private async Task<ContainerInfo> MeasureExternalAsync(string path, ContainerInfo info)
    {
        if (!info.HasUnknownSizes || info.Tracks.Count < 2 || !_tools.IsAvailable(Tool.Ffmpeg)) return info;

        SetContainerStatus(string.Format(Strings.Container_MeasuringFile, Path.GetFileName(path)), pulse: true);
        try
        {
            return await StreamSizeMeter.MeasureAsync(_tools.PathOf(Tool.Ffmpeg), path, info, info.DurationSeconds ?? 0);
        }
        catch (ToolFailedException)
        {
            return info;
        }
    }

    private void BtnContainerReset_Click(object sender, RoutedEventArgs e)
    {
        if (_shownEditor is null) return;
        _shownEditor.Reset();
        ShowContainerEditor(_shownEditor);   // odświeża tytuł
        SetContainerStatus(Strings.Container_ResetDone);
    }

    /// <summary>
    /// Zapis jest jeden, w USTAWIENIACH - plan kontenera zapisuje się razem
    /// z ustawieniami konwersji i tam też wybiera się, co zastosować dla
    /// wszystkich plików. Przycisk przenosi do niego i przewija panel.
    /// </summary>
    private void BtnContainerGoToSave_Click(object sender, RoutedEventArgs e)
    {
        ShowPanel(PanelSettings);
        // Przewinięcie dopiero po ułożeniu panelu - wcześniej nie ma jeszcze jego rozmiaru
        Dispatcher.InvokeAsync(() => BtnSaveSettings.BringIntoView(), DispatcherPriority.Loaded);
    }

    // Przyciski w wierszach: wiersz to DataContext przycisku (obiekt z listy)

    private void BtnRowUp_Click(object sender, RoutedEventArgs e) => WithRow(sender, row => _shownEditor?.Move(row, -1));

    private void BtnRowDown_Click(object sender, RoutedEventArgs e) => WithRow(sender, row => _shownEditor?.Move(row, +1));

    private void BtnRowRemove_Click(object sender, RoutedEventArgs e) => WithRow(sender, row => _shownEditor?.Remove(row));

    /// <summary>✕ na liście plików źródłowych: znika dodany plik ze wszystkimi swoimi ścieżkami.</summary>
    private void BtnSourceRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ContainerSource source }) _shownEditor?.RemoveSource(source);
    }

    private static void WithRow(object sender, Action<ContainerRow> action)
    {
        if (sender is FrameworkElement { DataContext: ContainerRow row }) action(row);
    }

    // ---------------------------------------------------------------------
    //  Plan do zapisu ustawień
    // ---------------------------------------------------------------------

    /// <summary>
    /// Plan kontenera do settings.txt: stan edytora, gdy edycja jest włączona.
    /// Gdy edytor pliku jeszcze się nie wczytał, zostaje plan zapisany
    /// wcześniej - szybki zapis po wybraniu pliku nie może go skasować.
    /// </summary>
    private static ContainerPlan? ReadContainerPlan(FileItem item)
    {
        if (item.ContainerEditor is ContainerEditor editor) return editor.IsEnabled ? editor.ToPlan() : null;
        if (!File.Exists(item.File.SettingsPath)) return null;

        try
        {
            return SettingsFile.Load(item.File.SettingsPath).Container;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Plan dla innego pliku przy "Zastosuj dla wszystkich": tylko przy tym
    /// samym układzie ścieżek (np. odcinki serialu); null = inny układ albo
    /// kontener, którego nie da się odczytać (opis w target.ContainerError).
    /// </summary>
    private async Task<ContainerPlan?> AdaptContainerPlanAsync(ContainerPlan plan, ContainerInfo planSource, FileItem target,
                                                              bool includeTitle, bool includeYear)
    {
        if (target.Container is null && target.ContainerError is null) await IdentifyAsync(target, CancellationToken.None);
        return target.Container is ContainerInfo info ? plan.AdaptTo(planSource, info, includeTitle, includeYear) : null;
    }
}
