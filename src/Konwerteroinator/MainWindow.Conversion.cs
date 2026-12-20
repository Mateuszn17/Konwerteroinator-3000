using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// Panel KONWERSJA i pasek dolny: start, pauza, stop, dashboard i dziennik.
public partial class MainWindow
{
    /// <summary>Sterowanie pracującą kolejką; null, gdy konwersja nie trwa.</summary>
    private ConversionControl? _control;

    private bool _running;

    /// <summary>Kolejka faktycznie stoi w pauzie (a nie tylko ma ją zgłoszoną).</summary>
    private bool _pauseActive;

    private QueueEvent? _queueCounters;

    private GpuEncoderMonitor? _gpuMonitor;
    private ResourceCounters? _counters;

    /// <summary>Odświeżanie wskaźników obciążenia i stanu pauzy, 4 razy na sekundę.</summary>
    private readonly DispatcherTimer _dashboardTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private DateTime _lastPerfSample = DateTime.MinValue;
    private int _lastCpu, _lastDisk;

    /// <summary>Ostatni postęp - pasek odtwarza go po zmianie rozmiaru okna.</summary>
    private double _lastPercent;

    private int _logLength;

    // ---------------------------------------------------------------------
    //  Start
    // ---------------------------------------------------------------------

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;

        string root = TxtFolder.Text.Trim();
        if (root == "" || !Directory.Exists(root))
        {
            ShowMessage(Strings.Start_FolderMissing);
            return;
        }
        IReadOnlyList<Tool> missing = _tools.Missing(ToolSet.Required);
        if (missing.Count > 0)
        {
            ShowMessage(string.Format(Strings.Start_ToolMissing, string.Join(", ", missing.Select(ToolSet.FileName))));
            return;
        }

        bool ready;
        BtnStart.IsEnabled = false;   // na czas sprawdzeń - drugie kliknięcie nie uruchomi kolejki dwa razy
        try
        {
            ready = await ConfirmStopSizeTestAsync();
            if (ready)
            {
                await StopFrameScanAsync();
                await StopCropSurveyAsync();
                ready = await PrepareQueueAsync(root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            ShowMessage(string.Format(Strings.Start_PrepareFailed, ex.Message), icon: MessageBoxImage.Error);
            ready = false;
        }
        finally
        {
            BtnStart.IsEnabled = true;
            TxtStatus.Text = Strings.Status_Ready;
        }

        if (ready && !_closing)
        {
            await StopSizeTestAsync();   // test uruchomiony w trakcie sprawdzeń
            await RunQueueAsync(root);
        }
    }

    /// <summary>
    /// Sprawdzenia przed startem. Zwraca false, gdy nie ma czego konwertować
    /// albo użytkownik zrezygnował.
    /// </summary>
    private async Task<bool> PrepareQueueAsync(string root)
    {
        List<VideoFile> ready = await Task.Run(() => VideoLibrary.GetReadyFiles(root));
        if (ready.Count == 0)
        {
            ShowMessage(Strings.Start_NoReadyFiles);
            return false;
        }

        if (_tools.Missing(ToolSet.Optional).Count > 0 && !AskYesNo(Strings.Start_OptionalToolsMissing))
        {
            return false;
        }

        // Test NVENC przed startem: błąd wykryty tutaj kosztuje sekundę,
        // a wykryty w kroku [4] - godziny pracy całej kolejki
        List<VideoFile> gpuFiles = ready.Where(UsesGpu).ToList();
        if (gpuFiles.Count == 0) return true;

        TxtStatus.Text = Strings.Status_CheckingNvenc;
        NvencCheckResult nvenc = await NvencProbe.TestAsync(_tools.PathOf(Tool.Ffmpeg));
        if (nvenc.IsSupported) return true;

        bool switchToCpu = AskYesNo(string.Format(Strings.Gpu_Question, nvenc.Reason, gpuFiles.Count),
                                    Strings.Gpu_Title, MessageBoxImage.Warning,
                                    yes: Strings.Gpu_SwitchToCpu, no: Strings.Gpu_CancelStart);
        if (!switchToCpu) return false;

        int switched = ConversionQueue.SwitchToCpu(gpuFiles);
        ShowMessage(string.Format(Strings.Gpu_Switched, Plural.Files(switched)));
        await ScanFilesAsync();
        return true;
    }

    /// <summary>
    /// Ustawienia, których nie da się odczytać, traktujemy jak CPU - błąd
    /// zgłosi konwersja tego pliku.
    /// </summary>
    private static bool UsesGpu(VideoFile file)
    {
        try
        {
            return SettingsFile.Load(file.SettingsPath).EncodesOnGpu;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            return false;
        }
    }

    private async Task RunQueueAsync(string root)
    {
        var control = new ConversionControl();
        _control = control;
        _queueCounters = null;
        _pauseActive = false;
        _convertingItem = null;
        _pauseInfo = PauseInfo.Unset;
        _stagePaused = false;
        _lastPercent = 0;

        TxtLog.Clear();
        _logLength = 0;
        TxtCurrentFile.Text = "-";
        TxtStepText.Text = Strings.Convert_Preparing;
        ShowQueueCounters(0, 0, 0, 0);
        TxtPercent.Text = $"{0.0:N1} %";
        Anim.SnapBarWidth(PbBack, PbFill, 0);
        StopEtaSpinner();
        TxtFps.Text = TxtBitrate.Text = TxtSpeed.Text = TxtEta.Text = DisplayFormat.Unknown;
        ShowPauseInfo(PauseInfo.None);
        SetRunningState(true);
        SetPlannedStages(null);
        ShowIdleScene(Strings.Convert_Preparing);
        StartStepSpinner();
        StartProgressShine();
        StatusDot.Fill = DotRunning;
        Anim.StartPulse(StatusDot, to: 0.25, ms: 650);
        TxtStatus.Text = Strings.Status_Converting;
        ShowPanel(PanelConvert);
        BeginConversionProtection();

        // Pomiary rozmiarów ścieżek w tle działają dalej, ale ustępują konwersji
        // w dostępie do dysku - odczyt całego pliku nie spowalnia kodowania
        _sizeQueue.YieldToConversion = true;

        // Licznik dysku dla dysku z folderem roboczym; otwarcie licznika potrafi chwilę trwać
        ResourceCounters? counters = _counters;
        if (counters is not null) await Task.Run(() => counters.UseDiskOf(root));
        _gpuMonitor = GpuEncoderMonitor.TryStart();
        _dashboardTimer.Start();

        // Progress<T> utworzony w wątku okna sam przekazuje zdarzenia z wątków
        // w tle do okna - w tej samej kolejności, w jakiej zaszły
        var events = new Progress<ConversionEvent>(OnConversionEvent);
        var stopwatch = Stopwatch.StartNew();   // czas pracy kolejki do podsumowania (z pauzami)
        QueueSummary? summary = null;
        try
        {
            summary = await Task.Run(() => ConversionQueue.RunAsync(root, _tools, events, control));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog("[!] " + string.Format(Strings.Convert_QueueError, ex.Message));
        }
        finally
        {
            await CompleteConversionAsync(summary, stopwatch.Elapsed);
        }
    }

    // ---------------------------------------------------------------------
    //  Zdarzenia kolejki
    // ---------------------------------------------------------------------

    /// <summary>Wywoływane już w wątku okna, w kolejności zgłoszenia.</summary>
    private void OnConversionEvent(ConversionEvent e)
    {
        switch (e)
        {
            case LogEvent log:
                AppendLog(LogPrefix(log.Kind) + log.Text);
                break;

            case QueueEvent counters:
                _queueCounters = counters;
                ShowQueueCounters(counters.Processed, counters.Total, counters.Succeeded, counters.Failed);
                break;

            case FileEvent file:
                TxtCurrentFile.Text = file.File.Name;
                SyncSelectionToConverting(file.File);
                _activeStage = null;      // nowy plik nie zaczął jeszcze żadnego etapu
                SetPlannedStages(null);   // które etapy dotyczą pliku, wie dopiero jego analiza
                _stageDetails = null;
                ShowIdleScene(Strings.Step_WaitingForStart);
                break;

            case StagesEvent stages:
                SetPlannedStages(stages.Stages);
                _stageDetails = stages.Details;
                break;

            case FrameSizesEvent found:
                if (_files.FirstOrDefault(f => f.File == found.File) is FileItem varying) varying.FrameSizes = found.Sizes;
                UpdateFrameSizesUi();
                break;

            case StepEvent step:
                TxtStepText.Text = step.Text;
                if (step.Stage is ConversionStage stage)
                {
                    SetActiveStage(stage);
                    ShowStageScene(stage);
                }
                break;

            case StageWaitEvent wait:
                FadeOutSceneAfter(wait.Duration);
                break;

            case ProgressEvent progress:
                ShowProgress(progress.Progress);
                break;

            case PauseEvent pause:
                _pauseActive = pause.IsPaused;
                SetPauseVisuals(pause.IsPaused);
                UpdatePauseInfo();
                break;
        }
    }

    private void ShowQueueCounters(int processed, int total, int succeeded, int failed) =>
        TxtCounters.Text = string.Format(Strings.Convert_Counters, processed, total, succeeded, failed);

    private void ShowProgress(ProcessProgress p)
    {
        if (_pauseActive) return;

        _lastPercent = p.Percent;
        TxtPercent.Text = $"{p.Percent:N1} %";
        Anim.SetBarWidth(PbBack, PbFill, p.Percent);

        TxtFps.Text = p.Fps ?? DisplayFormat.Unknown;
        TxtBitrate.Text = DisplayFormat.Bitrate(p.Bitrate);
        TxtSpeed.Text = DisplayFormat.Speed(p.Speed);
        ShowEta(p);
    }

    private DigitDashSpinner? _etaSpinner;
    private DigitDashSpinner EtaSpinner => _etaSpinner ??= new DigitDashSpinner(TxtEta);

    /// <summary>Poprzedni raport postępu miał ETA "w trakcie liczenia".</summary>
    private bool _lastEtaPending;

    /// <summary>
    /// Przez pierwsze sekundy każdej operacji (kroku, przejścia x265) ETA dopiero
    /// się liczy - zamiast przypadkowej liczby albo "---" (= nieznane) po polach
    /// cyfr przeskakuje kreska. Nowa operacja = przejście z raportu "gotowe" na
    /// "w trakcie liczenia". Animacja ma limit czasu rozruchu: narzędzie, które
    /// nie podaje postępu, nie przyśle już raportu, który by ją zatrzymał.
    /// </summary>
    private void ShowEta(ProcessProgress p)
    {
        bool newOperation = p.EtaPending && !_lastEtaPending;
        _lastEtaPending = p.EtaPending;

        if (newOperation)
        {
            EtaSpinner.Start(EtaEstimator.WarmUp, textAfterLimit: DisplayFormat.Unknown);
        }
        else if (!p.EtaPending || !EtaSpinner.IsRunning)
        {
            EtaSpinner.Stop();
            TxtEta.Text = DisplayFormat.Duration(p.Eta);
        }
    }

    private void StopEtaSpinner()
    {
        _etaSpinner?.Stop();
        _lastEtaPending = false;
    }

    private void PbBack_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Anim.SnapBarWidth(PbBack, PbFill, _lastPercent);

    // ---------------------------------------------------------------------
    //  Pauza i stop
    // ---------------------------------------------------------------------

    private void BtnPause_Click(object sender, RoutedEventArgs e)
    {
        if (_control is null) return;

        if (_control.IsPauseRequested)
        {
            _control.Resume();
            BtnPause.Content = Strings.Convert_Pause;
            StatusDot.Fill = DotRunning;
        }
        else
        {
            _control.RequestPause();
            BtnPause.Content = Strings.Convert_Resume;
            StatusDot.Fill = DotPaused;
            AppendLog("[~] " + Strings.Convert_PauseRequestedLog);
        }
        UpdatePauseInfo();
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        if (_control is null) return;

        MessageBoxResult answer = MessageDialog.Show(this, Strings.Stop_Question, Strings.Stop_Title,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Warning,
            [Strings.Stop_Now, Strings.Stop_AfterFile, Strings.Dialog_Cancel]);

        if (_control is null) return;   // kolejka mogła się skończyć, gdy okno pytania było otwarte

        if (answer == MessageBoxResult.Yes)
        {
            AppendLog("[~] " + Strings.Stop_NowLog);
            _control.StopNow();
        }
        else if (answer == MessageBoxResult.No)
        {
            AppendLog("[~] " + Strings.Stop_AfterLog);
            _control.StopAfterCurrentFile();
        }
        UpdatePauseInfo();
    }

    /// <summary>Komunikat obok przycisków - pauza działa na granicy plików, więc trzeba ją objaśnić.</summary>
    private enum PauseInfo { Unset, None, Pending, Active, Unavailable, Last }

    private PauseInfo _pauseInfo = PauseInfo.Unset;

    /// <summary>
    /// Pauza zgłoszona, ale bieżący plik jeszcze się liczy - bez wyraźnego
    /// komunikatu wygląda to jak zawieszenie programu. Przy jednym pliku
    /// albo na ostatnim pliku pauza nie ma czego zatrzymać.
    /// </summary>
    private void UpdatePauseInfo()
    {
        if (_control is null) return;

        bool pending = _control.IsPauseRequested && !_pauseActive;
        PauseInfo state;
        bool pauseEnabled;

        if (_pauseActive) (state, pauseEnabled) = (PauseInfo.Active, true);
        else if (pending) (state, pauseEnabled) = (PauseInfo.Pending, true);
        else if (_control.IsStopRequested) (state, pauseEnabled) = (PauseInfo.None, false);
        else if (_queueCounters is not QueueEvent q) (state, pauseEnabled) = (PauseInfo.None, false);
        else if (q.Total <= 1) (state, pauseEnabled) = (PauseInfo.Unavailable, false);
        else if (q.Processed >= q.Total - 1) (state, pauseEnabled) = (PauseInfo.Last, false);
        else (state, pauseEnabled) = (PauseInfo.None, true);

        BtnPause.IsEnabled = pauseEnabled;
        ShowPauseInfo(state);
    }

    private void ShowPauseInfo(PauseInfo state)
    {
        if (state == _pauseInfo) return;
        _pauseInfo = state;

        Anim.StopPulse(TxtPauseInfo);
        if (state is PauseInfo.None or PauseInfo.Unset)
        {
            TxtPauseInfo.Visibility = Visibility.Collapsed;
            TxtPauseInfo.Text = "";
            return;
        }

        (string text, string color, int pulseMs) = state switch
        {
            PauseInfo.Pending => (Strings.Pause_Pending, "#F87171", 750),
            PauseInfo.Active => (Strings.Pause_Active, "#EF4444", 900),
            PauseInfo.Unavailable => (Strings.Pause_Unavailable, "#8A8A8A", 0),
            _ => (Strings.Pause_Last, "#8A8A8A", 0),
        };

        TxtPauseInfo.Text = text;
        TxtPauseInfo.Foreground = Anim.ToBrush(color);
        TxtPauseInfo.Visibility = Visibility.Visible;
        Anim.FadeSlideIn(TxtPauseInfo, fromY: 0, ms: 220);

        // Stany wymagające uwagi pulsują, informacyjne zostają statyczne
        if (pulseMs > 0) Anim.StartPulse(TxtPauseInfo, to: 0.3, ms: pulseMs, beginMs: 220);
    }

    private static readonly Brush DotRunning = Anim.ToBrush("#EF4444");
    private static readonly Brush DotPaused = Anim.ToBrush("#71717A");
    private static readonly Brush DotIdle = Anim.ToBrush("#9CA3AF");

    /// <summary>
    /// Przełączenie dashboardu w tryb "stoimy" i z powrotem. W pauzie nic się
    /// nie liczy, więc kręcący się spinner i połysk na pasku byłyby mylące,
    /// a wskaźniki obciążenia pokazywałyby wyłącznie szum tła.
    /// </summary>
    private void SetPauseVisuals(bool paused)
    {
        if (paused)
        {
            StopProgressShine();
            StopStepSpinner();
            Anim.StopPulse(StatusDot);
            StatusDot.Fill = DotPaused;
            TxtStatus.Text = Strings.Status_Paused;

            // Kolejny plik nie zaczął jeszcze żadnego etapu (pasek etapów
            // pokazuje go jako oczekujący) - pulsowanie zastyga
            _stagePaused = true;
            RenderStageStrip();
            UpdateSceneRunning();   // animacja etapu zastyga
            if (_convertingItem is not null) _convertingItem.Status = FileItemStatus.Paused;

            StopEtaSpinner();
            TxtFps.Text = TxtBitrate.Text = TxtSpeed.Text = TxtEta.Text = DisplayFormat.Unknown;
            TxtPercent.Text = $"{0.0:N1} %";
            _lastPercent = 0;
            Anim.SetBarWidth(PbBack, PbFill, 0, 400);
            ZeroResourceIndicators(400);
        }
        else
        {
            StartProgressShine();
            StartStepSpinner();
            StatusDot.Fill = DotRunning;
            Anim.StartPulse(StatusDot, to: 0.25, ms: 650);
            TxtStatus.Text = Strings.Status_Converting;
            _stagePaused = false;
            RenderStageStrip();
            UpdateSceneRunning();
            if (_convertingItem is not null) _convertingItem.Status = FileItemStatus.Converting;
        }
    }

    // ---------------------------------------------------------------------
    //  Wskaźniki obciążenia
    // ---------------------------------------------------------------------

    private void DashboardTimer_Tick(object? sender, EventArgs e)
    {
        if (_control is null) return;
        UpdatePauseInfo();
        TxtStatus.Text = _pauseActive ? Strings.Status_Paused : Strings.Status_Converting;

        // W pauzie zerujemy przy każdym odczycie, nie tylko przy wejściu w nią -
        // monitor GPU potrafi jeszcze przez chwilę oddawać stare wartości
        if (_pauseActive)
        {
            ZeroResourceIndicators(180);
            return;
        }

        int gpu = _gpuMonitor?.EncoderPercent ?? 0;
        TxtGpu.Text = $"{gpu} %";
        Anim.SetBarWidth(PbGpuBack, PbGpuFill, gpu, 180);

        // CPU i dysk co ~0.9 s - odczyt co 250 ms skakał zbyt szybko, żeby cokolwiek odczytać
        DateTime now = DateTime.Now;
        if ((now - _lastPerfSample).TotalMilliseconds > 900 && _counters is not null)
        {
            _lastPerfSample = now;
            _lastCpu = _counters.CpuPercent();
            _lastDisk = _counters.DiskPercent();
            TxtCpu.Text = $"{_lastCpu} %";
            TxtDisk.Text = $"{_lastDisk} %";
            Anim.SetBarWidth(PbCpuBack, PbCpuFill, _lastCpu, 600);
            Anim.SetBarWidth(PbDiskBack, PbDiskFill, _lastDisk, 600);
        }
    }

    private void ZeroResourceIndicators(int ms)
    {
        _lastCpu = _lastDisk = 0;
        TxtGpu.Text = TxtCpu.Text = TxtDisk.Text = "0 %";
        Anim.SetBarWidth(PbGpuBack, PbGpuFill, 0, ms);
        Anim.SetBarWidth(PbCpuBack, PbCpuFill, 0, ms);
        Anim.SetBarWidth(PbDiskBack, PbDiskFill, 0, ms);
    }

    // ---------------------------------------------------------------------
    //  Etapy pracy nad plikiem: spinner + chipy
    // ---------------------------------------------------------------------

    /// <summary>Chipy wszystkich etapów w kolejności wykonywania (tworzone raz, przy starcie okna).</summary>
    private readonly List<(ConversionStage Stage, Border Chip, TextBlock Text)> _stageChips = [];

    /// <summary>Etapy, przez które przejdzie bieżący plik; null = jeszcze nieznane (przed analizą).</summary>
    private HashSet<ConversionStage>? _plannedStages;

    /// <summary>Etap, który właśnie trwa; null = żaden (plik czeka na start).</summary>
    private ConversionStage? _activeStage;

    /// <summary>Kolejka skończona - wszystkie etapy oznaczone jako zrobione.</summary>
    private bool _stagesDone;

    private bool _stagePaused;

    /// <summary>
    /// Chip każdego możliwego etapu. Pasek ma zawsze ten sam układ - etapy, których
    /// bieżący plik nie dotyczy (np. Dolby Vision dla SDR), są wyszarzone i zakreskowane
    /// (<see cref="SetPlannedStages"/>), a nie ukryte.
    /// </summary>
    private void InitializeStageStrip()
    {
        var chipStyle = (Style)FindResource("StageChip");
        var textStyle = (Style)FindResource("StageText");
        foreach (ConversionStage stage in Enum.GetValues<ConversionStage>())
        {
            var text = new TextBlock { Text = StageLabel(stage), Style = textStyle };
            var chip = new Border { Style = chipStyle, Child = text };
            _stageChips.Add((stage, chip, text));
            StageStrip.Children.Add(chip);
        }
        RenderStageStrip();
    }

    /// <summary>
    /// Nazwa etapu na chipie. KODOWANIE jest pisane wielkimi literami, pozostałe
    /// zwykłym zapisem - najcięższy etap wyróżnia się od reszty.
    /// </summary>
    private static string StageLabel(ConversionStage stage) => stage switch
    {
        ConversionStage.Analysis => Strings.Stage_Analysis,
        ConversionStage.ExtractSource => Strings.Stage_ExtractSource,
        ConversionStage.DolbyVisionMetadata => Strings.Stage_DolbyVision,
        ConversionStage.Hdr10PlusMetadata => Strings.Stage_Hdr10Plus,
        ConversionStage.Encode => Strings.Stage_Encode,
        ConversionStage.ExtractEncoded => Strings.Stage_ExtractEncoded,
        ConversionStage.InjectDolbyVision => Strings.Stage_InjectDolbyVision,
        ConversionStage.InjectHdr10Plus => Strings.Stage_InjectHdr10Plus,
        ConversionStage.FrameTiming => Strings.Stage_FrameTiming,
        ConversionStage.Mux => Strings.Stage_Mux,
        ConversionStage.SyncCheck => Strings.Stage_SyncCheck,
        _ => Strings.Stage_FileTags,
    };

    /// <summary>
    /// Etapy bieżącego pliku (<see cref="StagesEvent"/>); pozostałe chipy zostają
    /// na swoim miejscu jako pominięte. null = plik jeszcze nieprzeanalizowany -
    /// żaden etap nie jest oznaczony jako pominięty.
    /// </summary>
    private void SetPlannedStages(IReadOnlyList<ConversionStage>? stages)
    {
        _plannedStages = stages is null ? null : [.. stages];
        _stagesDone = false;
        if (_activeStage is ConversionStage active && !IsPlanned(active)) _activeStage = null;
        RenderStageStrip();
    }

    private bool IsPlanned(ConversionStage stage) => _plannedStages?.Contains(stage) ?? true;

    /// <summary>Początek etapu; wcześniejsze etapy pliku są oznaczane jako zrobione.</summary>
    private void SetActiveStage(ConversionStage stage)
    {
        if (stage == _activeStage && !_stagesDone) return;   // kolejny krok tego samego etapu
        _activeStage = stage;
        _stagesDone = false;
        RenderStageStrip();
    }

    /// <summary>Koniec kolejki: wszystkie etapy pliku zrobione (pominięte zostają pominięte).</summary>
    private void MarkStagesDone()
    {
        _stagesDone = true;
        _activeStage = null;
        RenderStageStrip();
    }

    private static readonly Brush ChipDoneBorder = Anim.ToBrush("#3A3A3A");
    private static readonly Brush ChipDoneBack = Anim.ToBrush("#141414");
    private static readonly Brush ChipDoneText = Anim.ToBrush("#9CA3AF");
    private static readonly Brush ChipActiveBorder = Anim.ToBrush("#EF4444");
    private static readonly Brush ChipActiveBack = Anim.ToBrush("#1C0F10");
    private static readonly Brush ChipActiveText = Anim.ToBrush("#EAEAEA");
    private static readonly Brush ChipWaitingBorder = Anim.ToBrush("#2A2A2A");
    private static readonly Brush ChipWaitingText = Anim.ToBrush("#8A8A8A");
    private static readonly Brush ChipSkippedBorder = Anim.ToBrush("#1F1F1F");
    private static readonly Brush ChipSkippedText = Anim.ToBrush("#4A4A4A");

    /// <summary>
    /// Delikatne ukośne kreski pod etapem pominiętym. Gradient liniowy w jednostkach
    /// ekranu (Absolute) od (0,0) do (5,5), powtarzany (Repeat): pas ciemnej szarości,
    /// potem przerwa - linie prostopadłe do wektora gradientu, czyli pod kątem 45°.
    /// Freeze = pędzel niezmienny, współdzielony przez chipy bez kopiowania.
    /// </summary>
    private static readonly Brush ChipSkippedHatch = CreateHatch();

    private static Brush CreateHatch()
    {
        Color line = (Color)ColorConverter.ConvertFromString("#1C1C1C");
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(5, 5),
            SpreadMethod = GradientSpreadMethod.Repeat,
            GradientStops =
            [
                new GradientStop(line, 0),
                new GradientStop(line, 0.35),
                new GradientStop(Colors.Transparent, 0.35),
                new GradientStop(Colors.Transparent, 1),
            ],
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Wygląd chipów: etapy pliku przed aktywnym - zrobione, aktywny - czerwony, dalsze -
    /// oczekujące; etapy, których plik nie dotyczy - wyszarzone i zakreskowane.
    /// </summary>
    private void RenderStageStrip()
    {
        int active = _activeStage is ConversionStage stage ? _stageChips.FindIndex(c => c.Stage == stage) : -1;

        for (int i = 0; i < _stageChips.Count; i++)
        {
            var (chipStage, chip, text) = _stageChips[i];
            Anim.StopPulse(chip);
            chip.ToolTip = null;

            if (!IsPlanned(chipStage))
            {
                // etap pominięty - ten plik przez niego nie przechodzi
                chip.BorderBrush = ChipSkippedBorder;
                chip.Background = ChipSkippedHatch;
                text.Foreground = ChipSkippedText;
                chip.ToolTip = Strings.Stage_SkippedTooltip;
            }
            else if (_stagesDone || i < active)
            {
                // etap zrobiony
                chip.BorderBrush = ChipDoneBorder;
                chip.Background = ChipDoneBack;
                text.Foreground = ChipDoneText;
            }
            else if (i == active)
            {
                // etap aktywny - czerwony, pulsujący (w pauzie zastyga)
                chip.BorderBrush = ChipActiveBorder;
                chip.Background = ChipActiveBack;
                text.Foreground = ChipActiveText;
                if (!_stagePaused) Anim.StartPulse(chip, to: 0.5, ms: 600);
            }
            else
            {
                // etap oczekujący
                chip.BorderBrush = ChipWaitingBorder;
                chip.Background = Brushes.Transparent;
                text.Foreground = ChipWaitingText;
            }
        }
    }

    private void StartStepSpinner()
    {
        StepSpinner.Visibility = Visibility.Visible;
        Anim.StartSpin(StepSpinner);
    }

    private void StopStepSpinner()
    {
        Anim.StopSpin(StepSpinner);
        StepSpinner.Visibility = Visibility.Collapsed;
    }

    private TranslateTransform? _shineShift;

    /// <summary>Połysk przesuwający się po pasku - tylko gdy coś faktycznie trwa.</summary>
    private void StartProgressShine()
    {
        _shineShift = new TranslateTransform(-90, 0);
        PbShine.RenderTransform = _shineShift;
        PbShine.Visibility = Visibility.Visible;
        _shineShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-90, 1100, TimeSpan.FromSeconds(2.2))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }

    private void StopProgressShine()
    {
        _shineShift?.BeginAnimation(TranslateTransform.XProperty, null);
        _shineShift = null;
        PbShine.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------------
    //  Koniec kolejki
    // ---------------------------------------------------------------------

    private async Task CompleteConversionAsync(QueueSummary? summary, TimeSpan elapsed)
    {
        _dashboardTimer.Stop();
        _gpuMonitor?.Dispose();
        _gpuMonitor = null;

        bool stopped = _control?.IsStopRequested ?? false;
        _control?.Dispose();
        _control = null;
        ReleaseShutdownBlock();
        if (_closing)
        {
            EndKeepAwake();
            return;
        }

        _sizeQueue.YieldToConversion = false;
        SetRunningState(false);
        ShowPauseInfo(PauseInfo.None);
        _pauseActive = false;
        _stagePaused = false;
        Anim.StopPulse(StatusDot);
        StopStepSpinner();
        StopProgressShine();
        MarkStagesDone();
        ShowFinishedScene(completed: summary is not null && !stopped);

        // Wskaźniki chwilowe nie mają już źródła - gasimy je zamiast zostawiać
        // ostatni odczyt sprzed zakończenia
        StopEtaSpinner();
        TxtFps.Text = TxtBitrate.Text = TxtSpeed.Text = TxtEta.Text = DisplayFormat.Unknown;
        ZeroResourceIndicators(400);

        int failed = summary?.Failed ?? 0;
        StatusDot.Fill = failed > 0 || summary is null ? DotRunning : DotIdle;
        TxtStatus.Text = Strings.Common_Finished;
        TxtStepText.Text = Strings.Common_Finished;

        _convertingItem?.RefreshStatusFromDisk();
        _convertingItem = null;
        await ScanFilesAsync();

        var notes = new List<string>();
        if (summary is null) notes.Add(Strings.Summary_QueueError);
        else if (failed > 0) notes.Add(Strings.Summary_SomeFailed);
        if (stopped) notes.Add(Strings.Summary_Stopped);
        if (notes.Count == 0) notes.Add(Strings.Summary_AllDone);
        string note = string.Join("\n", notes);

        // Wyłączenie tylko po zakończeniu całej kolejki - STOP oznacza, że
        // użytkownik jest przy komputerze. Błędy pojedynczych plików nie
        // zatrzymują wyłączenia - taki plik zostaje GOTOWY i wznowi się przy
        // następnym START.
        if (ShutdownRequested && !stopped)
        {
            RunShutdownCountdown(summary?.Succeeded ?? 0, failed, elapsed, note);
        }
        else
        {
            MessageDialog.ShowSummary(this, summary?.Succeeded ?? 0, failed, elapsed, note);
        }
        EndKeepAwake();
    }

    private void SetRunningState(bool running)
    {
        _running = running;
        BtnStart.IsEnabled = !running;
        BtnScan.IsEnabled = !running;
        BtnBrowse.IsEnabled = !running;
        BtnSaveSettings.IsEnabled = !running;
        BtnPause.IsEnabled = running;
        BtnStop.IsEnabled = running;
        if (!running) BtnPause.Content = Strings.Convert_Pause;
        UpdateSizeTestUi();        // w trakcie konwersji test jest niedostępny
        UpdateFinishedActions();   // tak samo przenoszenie ukończonych plików
    }

    // ---------------------------------------------------------------------
    //  Dziennik
    // ---------------------------------------------------------------------

    /// <summary>Prefiksy wpisów - rodzaj wpisu da się rozpoznać także w skopiowanym tekście.</summary>
    private static string LogPrefix(LogKind kind) => kind switch
    {
        LogKind.Error => "[!] ",
        LogKind.Warning => "[~] ",
        LogKind.Ok => "[+] ",
        LogKind.Step => ">>  ",
        LogKind.Skip => "--  ",
        LogKind.Tool => "        ",
        _ => "    ",
    };

    private void AppendLog(string line)
    {
        TxtLog.AppendText(line + Environment.NewLine);
        _logLength += line.Length + Environment.NewLine.Length;

        // Długa kolejka produkuje megabajty dziennika, a TextBox zwalnia
        // z każdym znakiem - zostawiamy tylko końcówkę
        if (_logLength > 150_000)
        {
            TxtLog.Text = TxtLog.Text[^100_000..];
            _logLength = 100_000;
        }
        TxtLog.ScrollToEnd();
    }
}
