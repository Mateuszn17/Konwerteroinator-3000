using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Ffmpeg;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;
using Path = System.IO.Path;

namespace Konwerteroinator;

// Karta TEST ROZMIARU w USTAWIENIACH: szybkie kodowanie kilku fragmentów filmu
// ustawieniami z okna (także niezapisanymi) i lista prób do porównania.
public partial class MainWindow
{
    /// <summary>Trwający test - jeden naraz, działa w tle także po przejściu na inny plik.</summary>
    private sealed class SizeTestRun(FileItem item, IReadOnlyList<SizeTestFragment> fragments)
    {
        public FileItem Item { get; } = item;
        public IReadOnlyList<SizeTestFragment> Fragments { get; } = fragments;
        public CancellationTokenSource Cts { get; } = new();
        public SizeTestProgress Progress { get; set; } = new(1, fragments.Count, 0, null);

        /// <summary>Etap 1: odczyt rozmiaru wideo w źródle (kolejka pomiarów); potem kodowanie fragmentów.</summary>
        public bool IsMeasuring { get; set; }

        /// <summary>Test ma oba etapy - rozmiar wideo nie był znany od razu.</summary>
        public bool HasTwoStages { get; set; }

        /// <summary>Kończy się razem z testem (ffmpeg zamknął już plik filmu).</summary>
        public TaskCompletionSource Finished { get; } = new();
    }

    private SizeTestRun? _sizeTest;

    /// <summary>Test zlecony, czeka na koniec analizy kadru albo zapisu ustawień.</summary>
    private bool _sizeTestPending;

    /// <summary>Komunikat o ostatniej czynności (błąd, przerwanie, przywrócenie ustawień) i plik, którego dotyczy.</summary>
    private (FileItem? Item, string Text)? _sizeTestNote;

    private SizeTestOptions SelectedSizeTestOptions => new(
        SizeTestOptions.MinPoints + CmbTestPoints.SelectedIndex,
        SizeTestOptions.MinSeconds + CmbTestSeconds.SelectedIndex * SizeTestSecondsStep);

    private const int SizeTestSecondsStep = 10;

    private void InitializeSizeTest()
    {
        for (int n = SizeTestOptions.MinPoints; n <= SizeTestOptions.MaxPoints; n++) CmbTestPoints.Items.Add($"{n}");
        for (int s = SizeTestOptions.MinSeconds; s <= SizeTestOptions.MaxSeconds; s += SizeTestSecondsStep) CmbTestSeconds.Items.Add($"{s} s");

        CmbTestPoints.SelectedIndex = SizeTestOptions.Default.Points - SizeTestOptions.MinPoints;
        CmbTestSeconds.SelectedIndex = (SizeTestOptions.Default.FragmentSeconds - SizeTestOptions.MinSeconds) / SizeTestSecondsStep;
    }

    private static double DurationOf(FileItem item) =>
        item.Analysis?.DurationSeconds ?? item.Container?.DurationSeconds ?? 0;

    // ---------------------------------------------------------------------
    //  Przebieg testu
    // ---------------------------------------------------------------------

    private async void BtnSizeTest_Click(object sender, RoutedEventArgs e)
    {
        if (_sizeTest is not null)
        {
            _sizeTest.Cts.Cancel();   // dalszy ciąg w RunSizeTestAsync
            return;
        }
        if (_sizeTestPending || _running) return;

        _sizeTestNote = null;
        if (SelectedItem is not FileItem item)
        {
            ShowSizeTestNote(null, Strings.Settings_SelectFileFirst);
            return;
        }

        // Wykryty kadr ma wejść do testu, a zapis ustawień może właśnie przenosić
        // film do innego folderu - test rusza sam, gdy jedno i drugie się skończy
        _sizeTestPending = true;
        UpdateSizeTestUi();
        try
        {
            while (_previewCts is not null || _surveyCts is not null || _loadingItem is not null || _saving)
            {
                await (_previewCts is not null ? _previewDone : _surveyCts is not null ? _surveyDone : Task.Delay(100));
            }
        }
        finally
        {
            _sizeTestPending = false;
            UpdateSizeTestUi();
        }
        if (SelectedItem != item || _running || _closing) return;

        if (TryReadSettings(item, out string problem) is not ConversionSettings settings)
        {
            ShowSizeTestNote(item, problem);
            return;
        }
        double duration = DurationOf(item);
        if (item.Analysis is not MediaAnalysis media || duration <= 0)
        {
            ShowSizeTestNote(item, Strings.SizeTest_NotAnalyzed);
            return;
        }

        await RunSizeTestAsync(item, settings, media, duration);
    }

    private async Task RunSizeTestAsync(FileItem item, ConversionSettings settings, MediaAnalysis media, double duration)
    {
        // Zewnętrzny plik Dolby Vision obok filmu przełącza konwersję na kodowanie w HDR
        bool externalDolbyVision = File.Exists(Path.Combine(_scannedRoot, item.File.BaseName + ".bin"));
        EncodePlan plan = EncodePlan.Create(settings, media, externalDolbyVision ? true : null);

        var run = new SizeTestRun(item, SizeTest.PlanFragments(duration, SelectedSizeTestOptions));
        _sizeTest = run;
        UpdateSizeTestUi();

        var progress = new Progress<SizeTestProgress>(p =>
        {
            if (_sizeTest != run) return;   // raport doszedł po zakończeniu testu
            run.Progress = p;
            UpdateSizeTestUi();
        });
        try
        {
            await MeasureSourceVideoAsync(run);

            string ffmpeg = _tools.PathOf(Tool.Ffmpeg);
            SizeTestResult result = await Task.Run(() => SizeTest.RunAsync(ffmpeg, item.File, plan, duration, run.Fragments,
                                                                           progress, run.Cts.Token));
            AddSizeTest(item, settings, result);
        }
        catch (OperationCanceledException)
        {
            _sizeTestNote = (item, Strings.SizeTest_Cancelled);
        }
        catch (Exception ex) when (ex is ToolFailedException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _sizeTestNote = (item, string.Format(Strings.SizeTest_Failed, ex.Message));
        }
        finally
        {
            _sizeTest = null;
            run.Cts.Dispose();
            run.Finished.SetResult();
            UpdateSizeTestUi();
        }
    }

    /// <summary>
    /// Etap 1 testu: wynik jest porównywany z wideo w źródle, więc jego rozmiar musi być znany. Gdy kontener go nie
    /// podaje, plik idzie na początek kolejki pomiarów (bieżący pomiar innego pliku czeka i potem rusza dalej).
    /// Nieudany pomiar nie zatrzymuje testu - szacunek jest wtedy liczony według czasu.
    /// </summary>
    private async Task MeasureSourceVideoAsync(SizeTestRun run)
    {
        FileItem item = run.Item;
        if (item.Container is not { VideoBytes: null } || !_tools.IsAvailable(Tool.Ffmpeg)) return;

        item.ContainerAnalysisCancelled = false;
        item.ContainerMeasureError = null;
        run.IsMeasuring = run.HasTwoStages = true;
        try
        {
            _sizeQueue.Enqueue(item);
            _sizeQueue.Prioritize(item);
            UpdateSizeTestUi();
            while (_sizeQueue.Contains(item)) await Task.Delay(150, run.Cts.Token);
        }
        finally
        {
            run.IsMeasuring = false;
            UpdateSizeTestUi();
        }
    }

    /// <summary>Przerywa trwający test i czeka, aż ffmpeg zwolni plik.</summary>
    private async Task StopSizeTestAsync()
    {
        if (_sizeTest is not SizeTestRun run) return;
        run.Cts.Cancel();
        await run.Finished.Task;
    }

    /// <summary>
    /// Pytanie przed startem kolejki: test zająłby enkoder i plik potrzebny
    /// konwersji. Zwraca false, gdy użytkownik woli dokończyć test.
    /// </summary>
    private async Task<bool> ConfirmStopSizeTestAsync()
    {
        if (_sizeTest is null) return true;
        if (!AskYesNo(string.Format(Strings.SizeTest_StartQuestion, _sizeTest.Item.Name), Strings.SizeTest_Title,
                      yes: Strings.SizeTest_StartAnyway, no: Strings.Dialog_Cancel))
        {
            return false;
        }
        await StopSizeTestAsync();   // test mógł się skończyć, gdy okno pytania było otwarte
        return true;
    }

    /// <summary>
    /// Zapis ustawień musi przenieść film, który test właśnie czyta (otwartego
    /// pliku Windows nie przeniesie) - przy "zastosuj dla wszystkich" także inny.
    /// </summary>
    private bool SizeTestBlocksSave(FileItem item, bool applyAll) =>
        _sizeTest is SizeTestRun run && !run.Item.File.IsInOwnFolder && (run.Item == item || applyAll);

    /// <summary>Pliku nie ma już na liście (inny folder) - jego test nie ma komu pokazać wyniku.</summary>
    private void CancelSizeTestOfMissing()
    {
        if (_sizeTest is not null && !_files.Contains(_sizeTest.Item)) _sizeTest.Cts.Cancel();
    }

    // ---------------------------------------------------------------------
    //  Lista prób
    // ---------------------------------------------------------------------

    private void AddSizeTest(FileItem item, ConversionSettings settings, SizeTestResult result)
    {
        // Ten sam test drugi raz (te same ustawienia i miejsca filmu) zastępuje poprzedni wynik
        SizeTestEntry? same = item.SizeTests.FirstOrDefault(t => t.Settings == settings && t.Result.Fragments.SequenceEqual(result.Fragments));
        var entry = new SizeTestEntry(same?.Number ?? ++item.SizeTestCounter, settings, result, item.Analysis);
        if (same is null) item.SizeTests.Add(entry);
        else item.SizeTests[item.SizeTests.IndexOf(same)] = entry;
        UpdateSizeTestEstimates();
        UpdateSizeTestUi();
    }

    /// <summary>Przelicza próby pokazanego pliku - rozmiar wideo w źródle bywa znany dopiero po pomiarze.</summary>
    private void UpdateSizeTestEstimates()
    {
        if (SelectedItem is not FileItem item || item.SizeTests.Count == 0) return;

        foreach (SizeTestEntry entry in item.SizeTests) entry.UpdateEstimate(item.Container?.VideoBytes);
        long smallest = item.SizeTests.Min(t => t.VideoBytes);
        SizeTestEntry first = item.SizeTests.First(t => t.VideoBytes == smallest);
        foreach (SizeTestEntry entry in item.SizeTests) entry.MarkSmallest(item.SizeTests.Count > 1 && entry == first);
    }

    private void BtnSizeTestRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_running || _saving || SelectedItem is not FileItem item || (sender as FrameworkElement)?.DataContext is not SizeTestEntry entry) return;

        ApplySettingsToUi(entry.Settings);
        ShowSizeTestNote(item, string.Format(Strings.SizeTest_Restored, entry.Number));
    }

    private void BtnSizeTestRemove_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is not FileItem item || (sender as FrameworkElement)?.DataContext is not SizeTestEntry entry) return;

        item.SizeTests.Remove(entry);
        UpdateSizeTestEstimates();
        UpdateSizeTestUi();
    }

    // ---------------------------------------------------------------------
    //  Wygląd karty
    // ---------------------------------------------------------------------

    private void CmbSizeTest_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        _sizeTestNote = null;
        UpdateSizeTestUi();
    }

    private void ShowSizeTestNote(FileItem? item, string text)
    {
        _sizeTestNote = (item, text);
        UpdateSizeTestUi();
    }

    /// <summary>Przycisk, opis stanu, pasek postępu, oś filmu i lista prób pokazanego pliku.</summary>
    private void UpdateSizeTestUi()
    {
        FileItem? item = SelectedItem;
        SizeTestRun? run = _sizeTest;

        // W trybie ROZMIAR wynik jest z góry znany (budżet) - karta tylko to wyjaśnia
        TxtSizeTestDesc.Visibility = PnlSizeTestControls.Visibility = _mode == ConversionMode.Quality || run is not null ? Visibility.Visible : Visibility.Collapsed;
        BtnSizeTest.Content = run is null ? Strings.SizeTest_Run : Strings.SizeTest_Cancel;
        BtnSizeTest.IsEnabled = !_running && !_sizeTestPending;
        CmbTestPoints.IsEnabled = CmbTestSeconds.IsEnabled = run is null;
        TxtSizeTestStatus.Text = DescribeSizeTestState(item, run);

        PbSizeTestBack.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        if (run is null) Anim.SnapBarWidth(PbSizeTestBack, PbSizeTestFill, 0);
        else Anim.SetBarWidth(PbSizeTestBack, PbSizeTestFill, run.IsMeasuring ? _sizeQueue.PercentOf(run.Item) : run.Progress.Percent);

        ObservableCollection<SizeTestEntry>? tests = item?.SizeTests;
        if (!ReferenceEquals(LstSizeTests.ItemsSource, tests)) LstSizeTests.ItemsSource = tests;
        PnlSizeTests.Visibility = tests is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;

        DrawSizeTestAxis();
    }

    private string DescribeSizeTestState(FileItem? item, SizeTestRun? run)
    {
        if (run is not null)
        {
            SizeTestProgress p = run.Progress;
            string text = run.IsMeasuring
                ? string.Format(Strings.SizeTest_Measuring, _sizeQueue.PercentOf(run.Item))
                : (run.HasTwoStages ? Strings.SizeTest_SecondStage : "") +
                  string.Format(Strings.SizeTest_Progress, p.Fragment, p.FragmentCount, p.Percent, DisplayFormat.Duration(p.Eta));
            return run.Item == item ? text : $"{run.Item.Name}: {text}";
        }
        if (_running) return Strings.SizeTest_Converting;
        if (_sizeTestPending) return Strings.SizeTest_WaitingForCrop;
        if (_sizeTestNote is var (noteItem, note) && noteItem == item) return note;
        if (item is null) return Strings.SizeTest_NoFile;

        double duration = DurationOf(item);
        if (duration <= 0) return "";
        if (_mode == ConversionMode.Size)
        {
            double limit = InvariantNumber.ParseOrDefault(TxtSizeLimit.Text, Defaults.SizeLimitGiBPerHour);
            long bytes = (long)(RateControl.Plan(ConversionMode.Size, limit, Math.Max(0, CmbVbv.SelectedIndex)).TargetKbps * 125.0 * duration);
            return string.Format(Strings.SizeTest_BudgetInfo, DisplayFormat.Size(bytes), limit);
        }
        IReadOnlyList<SizeTestFragment> fragments = SizeTest.PlanFragments(duration, SelectedSizeTestOptions);
        return fragments.Count == 1
            ? Strings.SizeTest_ShortFilm
            : string.Format(Strings.SizeTest_Scope, fragments.Sum(f => f.Length), DisplayFormat.Duration(TimeSpan.FromSeconds(duration)));
    }

    private static readonly Brush AxisTrack = Anim.ToBrush("#1C1C1C");
    private static readonly Brush AxisLabel = Anim.ToBrush("#8A8A8A");
    private static readonly Brush AxisWaiting = Anim.ToBrush("#6B2426");
    private static readonly Brush AxisDone = Anim.ToBrush("#A1A1AA");
    private static readonly Brush AxisActive = Anim.ToBrush("#EF4444");

    /// <summary>Stan, dla którego oś jest narysowana - postęp procentowy jej nie zmienia.</summary>
    private (double Width, double Duration, SizeTestOptions? Options, int Active) _drawnAxis;

    private void SizeTestAxis_SizeChanged(object sender, SizeChangedEventArgs e) => DrawSizeTestAxis();

    /// <summary>Oś filmu z miejscami, z których są brane fragmenty; w trakcie testu bieżący jest jasny.</summary>
    private void DrawSizeTestAxis()
    {
        double duration = SelectedItem is FileItem item ? DurationOf(item) : 0;
        bool visible = duration > 0 && _mode == ConversionMode.Quality;
        SizeTestAxis.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        double width = SizeTestAxis.ActualWidth;
        if (!visible || width <= 0) return;

        int active = _sizeTest is SizeTestRun run && run.Item == SelectedItem && !run.IsMeasuring ? run.Progress.Fragment : 0;
        SizeTestOptions options = SelectedSizeTestOptions;
        var state = (width, duration, (SizeTestOptions?)options, active);
        if (state == _drawnAxis && SizeTestAxis.Children.Count > 0) return;
        _drawnAxis = state;

        SizeTestAxis.Children.Clear();
        AddBar(0, width, 4, 8, AxisTrack);
        AddLabel(0, 0, center: false);
        AddLabel(duration, width, center: false);

        IReadOnlyList<SizeTestFragment> fragments = SizeTest.PlanFragments(duration, options);
        for (int i = 0; i < fragments.Count; i++)
        {
            // 20 s z dwugodzinnego filmu to ułamek piksela - znacznik ma minimalną szerokość
            double barWidth = Math.Max(10, fragments[i].Length / duration * width);
            double x = fragments[i].Center / duration * width;
            Brush brush = i + 1 == active ? AxisActive : i + 1 < active ? AxisDone : AxisWaiting;
            AddBar(x - barWidth / 2, barWidth, 1, 14, brush);
            if (fragments.Count > 1) AddLabel(fragments[i].Center, x, center: true);
        }

        void AddBar(double left, double barWidth, double top, double height, Brush brush)
        {
            var bar = new Rectangle { Width = barWidth, Height = height, RadiusX = 3, RadiusY = 3, Fill = brush };
            Canvas.SetLeft(bar, left);
            Canvas.SetTop(bar, top);
            SizeTestAxis.Children.Add(bar);
        }

        void AddLabel(double seconds, double x, bool center)
        {
            var label = new TextBlock
            {
                Text = DisplayFormat.Duration(TimeSpan.FromSeconds(seconds)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Foreground = AxisLabel,
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double labelWidth = label.DesiredSize.Width;
            Canvas.SetLeft(label, Math.Clamp(center ? x - labelWidth / 2 : x, 0, Math.Max(0, width - labelWidth)));
            Canvas.SetTop(label, 19);
            SizeTestAxis.Children.Add(label);
        }
    }
}
