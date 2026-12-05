using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Core.Ffmpeg;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// Panel USTAWIENIA: tryb, parametry enkodera, podgląd budżetu i zapis settings.txt
// (razem z planem kontenera z zakładki KONTENER).
public partial class MainWindow
{
    private static readonly ConversionSettings Defaults = new();

    /// <summary>Wybrany tryb - wskazują go dwa przyciski-karty, a nie lista.</summary>
    private ConversionMode _mode = Defaults.Mode;

    private void InitializeSettingsPanel()
    {
        Fill(CmbDenoise, Presets.DenoiseLabels);
        Fill(CmbDeint, Presets.DeinterlaceLabels);
        Fill(CmbResolution, Presets.ResolutionLabels);
        Fill(CmbVbv, Presets.VbvLabels);

        TxtCrf.Text = Defaults.Crf.ToString(CultureInfo.InvariantCulture);
        CmbDenoise.SelectedIndex = Defaults.DenoiseIndex;
        CmbDeint.SelectedIndex = (int)Defaults.Deinterlace;
        CmbResolution.SelectedIndex = Defaults.ResolutionIndex;
        CmbVbv.SelectedIndex = Defaults.VbvProtectionIndex;
        TxtSizeLimit.Text = InvariantNumber.Format(Defaults.SizeLimitGiBPerHour);
        FillPresetCombo(gpuOn: false, keepIndex: Defaults.PresetIndex);

        static void Fill(ComboBox combo, IEnumerable<string> labels)
        {
            foreach (string label in labels) combo.Items.Add(label);
        }
    }

    /// <summary>
    /// Lista presetów zależy od enkodera (x265: placebo..ultrafast, NVENC: p7..p1).
    /// Przy przełączeniu zostaje ta sama pozycja na liście, o ile istnieje;
    /// w przeciwnym razie preset zalecany (x265 slow, NVENC p5).
    /// </summary>
    private void FillPresetCombo(bool gpuOn, int keepIndex)
    {
        IReadOnlyList<string> labels = gpuOn ? Presets.NvencLabels : Presets.X265Labels;
        int recommended = gpuOn ? 2 : 3;

        CmbPreset.Items.Clear();
        foreach (string label in labels) CmbPreset.Items.Add(label);
        CmbPreset.SelectedIndex = keepIndex >= 0 && keepIndex < labels.Count ? keepIndex : recommended;
    }

    private void ChkGpu_Changed(object sender, RoutedEventArgs e)
    {
        FillPresetCombo(ChkGpu.IsChecked == true, CmbPreset.SelectedIndex);
        UpdateModeUi();
    }

    private void BtnModeQuality_Click(object sender, RoutedEventArgs e) => SetMode(ConversionMode.Quality);

    private void BtnModeSize_Click(object sender, RoutedEventArgs e) => SetMode(ConversionMode.Size);

    private void SetMode(ConversionMode mode)
    {
        _mode = mode;
        UpdateModeUi();
    }

    private void TxtCrf_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_uiReady) UpdateModeUi();
    }

    private void TxtSizeLimit_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady) return;
        UpdateBudgetInfo();
        UpdateContainerSummary();
    }

    private void CmbResolution_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_uiReady) UpdateBudgetInfo();
    }

    // ---------------------------------------------------------------------
    //  Widoczność pól zależnie od trybu
    // ---------------------------------------------------------------------

    private static readonly Brush ModeActiveBack = Anim.ToBrush("#1C0F10");
    private static readonly Brush ModeActiveBorder = Anim.ToBrush("#EF4444");
    private static readonly Brush ModeInactiveBack = Anim.ToBrush("#0E0E0E");
    private static readonly Brush ModeInactiveBorder = Anim.ToBrush("#2A2A2A");

    /// <summary>Nagłówek sekcji, widoczne pola trybu i podgląd mapowania CRF -> CQ.</summary>
    private void UpdateModeUi()
    {
        bool quality = _mode == ConversionMode.Quality;
        bool gpuOn = ChkGpu.IsChecked == true;

        BtnModeQuality.Background = quality ? ModeActiveBack : ModeInactiveBack;
        BtnModeQuality.BorderBrush = quality ? ModeActiveBorder : ModeInactiveBorder;
        BtnModeSize.Background = quality ? ModeInactiveBack : ModeActiveBack;
        BtnModeSize.BorderBrush = quality ? ModeInactiveBorder : ModeActiveBorder;

        TxtModeSettingsHeader.Text = quality ? Strings.Settings_ModeSettingsQuality : Strings.Settings_ModeSettingsSize;

        PnlCrf.Visibility = quality ? Visibility.Visible : Visibility.Collapsed;
        LblCrf.Text = gpuOn ? Strings.Settings_CrfLabelGpu : Strings.Settings_CrfLabelCpu;

        if (quality && gpuOn)
        {
            TxtCqMapped.Text = TryReadCrf(out int crf)
                ? string.Format(Strings.Settings_CqMapped, crf, EncoderParameters.MapCrfToCq(crf))
                : Strings.Settings_CqMappedAuto;
        }
        else
        {
            TxtCqMapped.Text = "";
        }

        // Budżet i ochrona scen akcji tylko w trybie ROZMIAR - w trybie
        // JAKOŚĆ o wszystkim decyduje CRF
        PnlSize.Visibility = quality ? Visibility.Collapsed : Visibility.Visible;
        PnlVbv.Visibility = PnlSize.Visibility;
        UpdateBudgetInfo();
        UpdateContainerSummary();   // szacowany rozmiar wyniku zależy od trybu i budżetu
    }

    /// <summary>
    /// Żywy podgląd budżetu: ile to Mb/s, jaka będzie rozdzielczość wyjściowa
    /// i ile bitrate przypada na megapiksel. Ostrzega, gdy target przekracza
    /// bitrate źródła - 2-pass ABR wydaje CAŁY budżet, więc plik mógłby urosnąć.
    /// </summary>
    private void UpdateBudgetInfo()
    {
        if (_mode != ConversionMode.Size) return;

        double limit = InvariantNumber.ParseOrDefault(TxtSizeLimit.Text, Defaults.SizeLimitGiBPerHour);
        MediaAnalysis? info = SelectedItem?.Analysis;
        CropSize? crop = CropSize.TryParse(TxtCrop.Text, out CropSize c) ? c : null;

        BudgetEstimate budget = BudgetEstimate.Calculate(limit, info?.Width ?? 0, info?.Height ?? 0, crop,
                                                         CmbResolution.SelectedIndex, info?.VideoBitrateKbps ?? 0,
                                                         info?.OverallBitrateKbps ?? 0);

        var lines = new List<string> { string.Format(Strings.Settings_BudgetLine, limit, budget.TargetMbps) };
        if (budget.MbpsPerMegapixel is double perMegapixel)
        {
            lines.Add(string.Format(Strings.Settings_OutputLine,
                                    budget.OutputWidth, budget.OutputHeight, budget.OutputMegapixels, perMegapixel));
        }
        if (budget.PercentOfSource is double percent)
        {
            double sourceMbps = budget.SourceVideoKbps / 1000.0;
            string source = budget.SourceIsWholeFile
                ? string.Format(Strings.Settings_SourceWholeFile, sourceMbps)
                : string.Format(Strings.Settings_SourceVideo, sourceMbps);
            lines.Add(string.Format(Strings.Settings_SourceLine, source, percent));
        }
        TxtBudgetInfo.Text = string.Join("\n", lines);

        TxtBudgetWarn.Text = budget.ExceedsSource ? Strings.Settings_BudgetWarn : "";
        TxtBudgetWarn.Visibility = budget.ExceedsSource ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool TryReadCrf(out int crf) =>
        int.TryParse(TxtCrf.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out crf);

    // ---------------------------------------------------------------------
    //  Ustawienia <-> kontrolki
    // ---------------------------------------------------------------------

    private ConversionSettings ReadSettingsFromUi(int crf, string crop) => new()
    {
        Mode = _mode,
        Crf = crf,
        PresetIndex = CmbPreset.SelectedIndex,
        UseGpu = ChkGpu.IsChecked == true,
        DenoiseIndex = CmbDenoise.SelectedIndex,
        Deinterlace = (DeinterlaceMode)CmbDeint.SelectedIndex,
        ResolutionIndex = CmbResolution.SelectedIndex,
        VbvProtectionIndex = CmbVbv.SelectedIndex,
        SizeLimitGiBPerHour = InvariantNumber.ParseOrDefault(TxtSizeLimit.Text, Defaults.SizeLimitGiBPerHour),
        Crop = crop,
    };

    private void ApplySettingsToUi(ConversionSettings settings)
    {
        _mode = settings.Mode;

        // Najpierw GPU - zmiana pola przełącza listę presetów
        ChkGpu.IsChecked = settings.UseGpu;
        SelectIfInRange(CmbPreset, settings.PresetIndex);

        TxtCrf.Text = settings.Crf.ToString(CultureInfo.InvariantCulture);
        SelectIfInRange(CmbDenoise, settings.DenoiseIndex);
        SelectIfInRange(CmbDeint, (int)settings.Deinterlace);
        SelectIfInRange(CmbResolution, settings.ResolutionIndex);
        SelectIfInRange(CmbVbv, settings.VbvProtectionIndex);
        TxtSizeLimit.Text = InvariantNumber.Format(settings.SizeLimitGiBPerHour);
        TxtCrop.Text = settings.Crop;
        UpdateModeUi();

        static void SelectIfInRange(ComboBox combo, int index)
        {
            if (index >= 0 && index < combo.Items.Count) combo.SelectedIndex = index;
        }
    }

    // ---------------------------------------------------------------------
    //  Zapis settings.txt
    // ---------------------------------------------------------------------

    /// <summary>Zapis trwa (dopasowanie planu kontenera do innych plików) - drugie kliknięcie nic nie robi.</summary>
    private bool _saving;

    private void ShowSaveInfo(string text) => TxtSaveInfo.Text = text;

    /// <summary>Wybór zakresu "Zastosuj dla wszystkich" ma sens tylko przy zaznaczonym polu.</summary>
    private void ChkApplyAll_Changed(object sender, RoutedEventArgs e) =>
        PnlApplyScope.IsEnabled = ChkApplyAll.IsChecked == true;

    /// <summary>
    /// Zapis ustawień wybranego pliku (konwersja, kadr i plan kontenera) oraz
    /// opcjonalnie "Zastosuj dla wszystkich" w wybranym zakresie. Pozostałe
    /// pliki są najpierw przygotowane i sprawdzone, a zapis rusza dopiero, gdy
    /// wszystko się zgadza - przy błędzie nie zmienia się żaden plik.
    /// </summary>
    private async void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_saving) return;
        if (_running)
        {
            ShowSaveInfo(Strings.Settings_SaveBlocked);
            return;
        }
        if (SelectedItem is not FileItem item)
        {
            ShowSaveInfo(Strings.Settings_SelectFileFirst);
            return;
        }
        if (item.Status == FileItemStatus.Done)
        {
            ShowSaveInfo(Strings.Settings_DoneNothing);
            return;
        }

        // Trwa analiza kadru tego pliku (zwykle kilka sekund): ffmpeg trzyma plik
        // otwarty, więc nie dałoby się go przenieść, a wykryty crop ma trafić do
        // zapisu. W tym czasie nie można przejść na inny plik (BlockingAnalysis).
        if (_previewCts is not null)
        {
            ShowSaveInfo(Strings.Settings_WaitingForCrop);
            _saving = true;
            BtnSaveSettings.IsEnabled = false;
            try
            {
                while (_previewCts is not null) await _previewDone;   // w międzyczasie mogła ruszyć kolejna analiza
            }
            finally
            {
                _saving = false;
                BtnSaveSettings.IsEnabled = !_running;
            }
            if (SelectedItem != item || _running) return;
        }
        if (!TryReadCrf(out int crf) || crf is < 0 or > 51)
        {
            ShowSaveInfo(Strings.Settings_CrfInvalid);
            return;
        }

        string crop = TxtCrop.Text.Trim();
        if (!CropSize.TryParse(crop, out _))
        {
            if (item.Analysis is not { Width: > 0 } info)
            {
                ShowSaveInfo(Strings.Settings_CropInvalid);
                return;
            }
            crop = $"{info.Width}:{info.Height}";
            TxtCrop.Text = crop;
        }

        bool applyAll = ChkApplyAll.IsChecked == true;
        bool applyEncoding = ChkApplyEncoding.IsChecked == true;
        bool applyContainer = ChkApplyContainer.IsChecked == true;
        if (applyAll && !applyEncoding && !applyContainer)
        {
            ShowSaveInfo(Strings.Settings_ApplyAllNothing);
            return;
        }

        // Plan kontenera zapisuje się taki, jak jest wybrany w KONTENERZE - także
        // w trakcie pomiaru rozmiarów (plan nie zależy od rozmiarów, a pomiar trwa
        // dalej w tle). Sprawdzany przed zapisem - np. usunięty w międzyczasie dodany plik.
        ContainerPlan? plan = ReadContainerPlan(item);
        if (plan is not null && item.Container is ContainerInfo source && plan.FindProblem(source) is string problem)
        {
            ShowSaveInfo(string.Format(Strings.Settings_ContainerProblem, problem));
            return;
        }

        ConversionSettings settings = ReadSettingsFromUi(crf, crop) with { Container = plan };

        _saving = true;
        BtnSaveSettings.IsEnabled = false;
        try
        {
            // "Zastosuj dla wszystkich": przygotowanie pozostałych plików PRZED zapisem
            ApplyAllPlan applyAllPlan = ApplyAllPlan.None;
            if (applyAll)
            {
                ApplyAllPlan? prepared = await PrepareApplyAllAsync(item, settings, applyEncoding, applyContainer);
                if (prepared is null) return;   // rezygnacja albo błąd - komunikat już pokazany
                applyAllPlan = prepared;
            }

            try
            {
                await SaveSettingsAsync(item, settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowSaveInfo(string.Format(Strings.Settings_SaveError, ex.Message));
                return;
            }

            int saved = 1, failed = 0;
            foreach ((FileItem other, ConversionSettings otherSettings) in applyAllPlan.Targets)
            {
                try
                {
                    await SaveSettingsAsync(other, otherSettings);
                    if (applyAllPlan.ContainerApplied) other.ContainerEditor = null;   // przy następnym wyborze plan z dysku
                    saved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                }
            }

            UpdateQueueSummary();
            string message = string.Format(Strings.Settings_Saved, Plural.Files(saved)) +
                             (failed > 0 ? string.Format(Strings.Settings_SaveFailedCount, Plural.Files(failed)) : "") +
                             (applyAllPlan.SkippedNew > 0 ? string.Format(Strings.Settings_SkippedNew, Plural.Files(applyAllPlan.SkippedNew)) : "");
            ShowSaveInfo(message);
        }
        finally
        {
            _saving = false;
            BtnSaveSettings.IsEnabled = !_running;
        }
    }

    /// <summary>
    /// Pozostałe pliki z gotowymi do zapisu ustawieniami. <c>record</c> z listą
    /// parametrów w nawiasie to skrót: kompilator sam tworzy konstruktor
    /// i właściwości tylko do odczytu - jak struktura z polami const w C++.
    /// </summary>
    /// <param name="ContainerApplied">Plany kontenera innych plików zostały zastąpione.</param>
    /// <param name="SkippedNew">Pliki bez ustawień pominięte przy samym planie kontenera.</param>
    private sealed record ApplyAllPlan(IReadOnlyList<(FileItem Item, ConversionSettings Settings)> Targets,
                                       bool ContainerApplied, int SkippedNew)
    {
        public static ApplyAllPlan None { get; } = new([], false, 0);
    }

    /// <summary>
    /// Ustawienia dla pozostałych plików według zakresu:
    /// <list type="bullet">
    ///   <item>ustawienia konwersji i kadr - nadpisują te części, a plan kontenera pliku zostaje;</item>
    ///   <item>plan kontenera - zastępuje plan, a ustawienia konwersji i crop pliku zostają.
    ///   Plan pasuje tylko do pliku o tym samym układzie ścieżek - inny układ
    ///   przerywa cały zapis z komunikatem błędu.</item>
    /// </list>
    /// Zwraca null, gdy użytkownik zrezygnował albo coś się nie zgadza.
    /// </summary>
    private async Task<ApplyAllPlan?> PrepareApplyAllAsync(FileItem source, ConversionSettings settings,
                                                           bool encoding, bool container)
    {
        List<FileItem> fresh = _files.Where(f => f != source && f.Status == FileItemStatus.New).ToList();
        List<FileItem> ready = _files.Where(f => f != source && f.Status == FileItemStatus.Ready).ToList();

        List<FileItem> targets;
        int skippedNew = 0;
        if (encoding)
        {
            targets = ChooseApplyAllTargets(fresh, ready);
        }
        else
        {
            // Sam plan kontenera: tylko pliki z zapisanymi ustawieniami. Nowym
            // brakowałoby ustawień konwersji, więc nie trafiłyby do kolejki.
            skippedNew = fresh.Count;
            if (ready.Count > 0 && !AskYesNo(string.Format(Strings.ApplyAll_ContainerQuestion, ready.Count, fresh.Count),
                                             Strings.ApplyAll_Title, yes: Strings.ApplyAll_ReplacePlans, no: Strings.Dialog_Cancel))
            {
                return null;
            }
            targets = ready;
        }

        // Układ ścieżek porównywany z plikiem, dla którego powstał plan
        ContainerInfo? planSource = null;
        if (container && settings.Container is not null)
        {
            if (source.Container is null && source.ContainerError is null) await IdentifyAsync(source, CancellationToken.None);
            planSource = source.Container;
            if (planSource is null)
            {
                ShowMessage(string.Format(Strings.ApplyAll_SourceUnreadable, source.ContainerError), Strings.ApplyAll_Title,
                            MessageBoxImage.Error);
                return null;
            }
        }

        var prepared = new List<(FileItem, ConversionSettings)>();
        var problems = new List<string>();
        foreach (FileItem target in targets)
        {
            // Bez zakresu "ustawienia konwersji" plik zachowuje własne ustawienia i crop
            ConversionSettings baseSettings = settings;
            if (!encoding)
            {
                try
                {
                    baseSettings = SettingsFile.Load(target.File.SettingsPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
                {
                    problems.Add(string.Format(Strings.ApplyAll_ProblemSettings, target.Name, ex.Message));
                    continue;
                }
            }

            ContainerPlan? targetPlan;
            if (!container)
            {
                targetPlan = ReadContainerPlan(target);   // plan pliku zostaje
            }
            else if (settings.Container is not ContainerPlan plan)
            {
                targetPlan = null;                        // "przepisz bez zmian" pasuje do każdego pliku
            }
            else
            {
                targetPlan = await AdaptContainerPlanAsync(plan, planSource!, target);
                if (targetPlan is null)
                {
                    problems.Add(target.ContainerError is null
                        ? string.Format(Strings.ApplyAll_ProblemLayout, target.Name)
                        : string.Format(Strings.ApplyAll_ProblemRead, target.Name, target.ContainerError));
                    continue;
                }
            }
            prepared.Add((target, baseSettings with { Container = targetPlan }));
        }

        if (problems.Count > 0)
        {
            // Okno komunikatu rośnie z treścią - długa lista (np. cały sezon) wypchnęłaby przycisk poza ekran
            const int MaxListed = 8;
            List<string> lines = [.. problems.Take(MaxListed).Select(p => "•  " + p)];
            if (problems.Count > MaxListed) lines.Add(string.Format(Strings.ApplyAll_ProblemMore, problems.Count - MaxListed));

            ShowMessage(string.Format(Strings.ApplyAll_ContainerMismatch, string.Join("\n", lines)),
                        Strings.ApplyAll_Title, MessageBoxImage.Error);
            return null;
        }
        return new ApplyAllPlan(prepared, container, skippedNew);
    }

    /// <summary>
    /// Przenosi film do własnego folderu roboczego i zapisuje jego settings.txt.
    /// Pomiar rozmiarów trzyma plik otwarty, a otwartego pliku Windows nie
    /// przeniesie - na czas przeniesienia pomiar tego pliku jest przerywany
    /// i wraca do kolejki (zacznie od nowa, już w nowym miejscu).
    /// </summary>
    private async Task SaveSettingsAsync(FileItem item, ConversionSettings settings)
    {
        bool move = !item.File.IsInOwnFolder;
        if (move) await _sizeQueue.HoldAsync(item);
        try
        {
            item.File = VideoLibrary.MoveToOwnFolder(item.File, _scannedRoot);
        }
        finally
        {
            if (move) _sizeQueue.Release();
        }

        SettingsFile.Save(item.File.SettingsPath, settings);
        item.Status = FileItemStatus.Ready;
        item.Crop = settings.Crop;
        item.CropDetected = true;
    }

    /// <summary>
    /// Pliki, do których trafią ustawienia przy "Zastosuj dla wszystkich":
    /// zawsze nowe, a gotowe (z własnymi ustawieniami) tylko po potwierdzeniu,
    /// żeby przypadkowe kliknięcie nie skasowało indywidualnych cropów.
    /// Ukończone pomijamy zawsze.
    /// </summary>
    private List<FileItem> ChooseApplyAllTargets(List<FileItem> fresh, List<FileItem> ready)
    {
        if (ready.Count == 0) return fresh;

        bool overwrite = AskYesNo(string.Format(Strings.ApplyAll_Question, ready.Count, fresh.Count),
                                  Strings.ApplyAll_Title, yes: Strings.ApplyAll_OverwriteAll, no: Strings.ApplyAll_NewOnly);
        return overwrite ? [.. fresh, .. ready] : fresh;
    }
}
