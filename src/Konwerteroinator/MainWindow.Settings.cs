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

    /// <summary>Nagłówek sekcji, widoczne pola trybu i podgląd mapowania CRF -> CQ.</summary>
    private void UpdateModeUi()
    {
        bool quality = _mode == ConversionMode.Quality;
        bool gpuOn = ChkGpu.IsChecked == true;

        UpdateModeCards();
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
        UpdateSizeTestUi();         // w trybie ROZMIAR test liczy wynik z budżetu
    }

    private bool TryReadCrf(out int crf) =>
        int.TryParse(TxtCrf.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out crf);

    // ---------------------------------------------------------------------
    //  Ustawienia <-> kontrolki
    // ---------------------------------------------------------------------

    private ConversionSettings ReadSettingsFromUi(int crf, string crop) => new()
    {
        Mode = _mode ?? Defaults.Mode,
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

    /// <summary>
    /// Ustawienia pliku z pól okna (bez planu kontenera). Null, gdy któreś pole
    /// jest niepoprawne - <paramref name="problem"/> mówi wtedy, które.
    /// </summary>
    private ConversionSettings? TryReadSettings(FileItem item, out string problem)
    {
        problem = "";
        if (_mode is null)
        {
            problem = Strings.Settings_ChooseMode;
            return null;
        }
        if (_mode == ConversionMode.Copy && CopyCropProblem(item, TxtCrop.Text) is string cropProblem)
        {
            problem = cropProblem;
            return null;
        }

        // Bez kodowania pola CRF nie widać - niepoprawna wartość nie może blokować zapisu
        if (!TryReadCrf(out int crf) && _mode == ConversionMode.Copy) crf = Defaults.Crf;
        else if (crf is < 0 or > 51 || !TryReadCrf(out _))
        {
            problem = Strings.Settings_CrfInvalid;
            return null;
        }

        if (item.FrameSizes is { Varies: true } sizes)
        {
            bool fullFrame = item.Analysis is { } media && TxtCrop.Text.Trim() == $"{media.Width}:{media.Height}";
            string? sizeProblem = _mode != ConversionMode.Copy ? sizes.FindCropProblem(TxtCrop.Text)
                                : fullFrame ? null : Strings.Error_CopyCropVariable;
            if (sizeProblem is not null)
            {
                problem = sizeProblem;
                return null;
            }
        }

        string crop = TxtCrop.Text.Trim();
        if (!CropSize.TryParse(crop, out _))
        {
            if (item.Analysis is not { Width: > 0 } info)
            {
                problem = Strings.Settings_CropInvalid;
                return null;
            }
            crop = $"{info.Width}:{info.Height}";
            TxtCrop.Text = crop;
        }
        return ReadSettingsFromUi(crf, crop);
    }

    private void ApplySettingsToUi(ConversionSettings settings)
    {
        bool modeChanged = _mode != settings.Mode;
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
        if (modeChanged) AnimateModeOptions();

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
    private void ChkApplyAll_Changed(object sender, RoutedEventArgs e)
    {
        PnlApplyScope.IsEnabled = ChkApplyAll.IsChecked == true;
        PnlApplyTitleYear.IsEnabled = ChkApplyContainer.IsChecked == true;   // tytuł i rok są częścią planu kontenera
    }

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
        // Dokładna analiza trwa dłużej, ale też ustala kadr do zapisu - zapis czeka i na nią
        if (_previewCts is not null || _surveyCts is not null)
        {
            ShowSaveInfo(_surveyCts is not null ? Strings.Settings_WaitingForSurvey : Strings.Settings_WaitingForCrop);
            _saving = true;
            BtnSaveSettings.IsEnabled = false;
            try
            {
                // W międzyczasie mogła ruszyć kolejna analiza
                while (_previewCts is not null || _surveyCts is not null) await (_previewCts is not null ? _previewDone : _surveyDone);
            }
            finally
            {
                _saving = false;
                BtnSaveSettings.IsEnabled = !_running;
            }
            if (SelectedItem != item || _running) return;
        }
        if (TryReadSettings(item, out string settingsProblem) is not ConversionSettings settings)
        {
            ShowSaveInfo(settingsProblem);
            return;
        }

        bool applyAll = ChkApplyAll.IsChecked == true;
        bool applyEncoding = ChkApplyEncoding.IsChecked == true;
        bool applyContainer = ChkApplyContainer.IsChecked == true;
        if (applyAll && !applyEncoding && !applyContainer)
        {
            ShowSaveInfo(Strings.Settings_ApplyAllNothing);
            return;
        }
        if (SizeTestBlocksSave(item, applyAll))
        {
            ShowSaveInfo(string.Format(Strings.SizeTest_SaveBlocked, _sizeTest!.Item.Name));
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

        settings = settings with { Container = plan };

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
                targetPlan = await AdaptContainerPlanAsync(plan, planSource!, target, includeTitle: ChkApplyTitle.IsChecked == true,
                                                           includeYear: ChkApplyYear.IsChecked == true);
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
            ShowProblems(Strings.ApplyAll_ContainerMismatch, problems, Strings.ApplyAll_Title);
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
        if (move)
        {
            await StopFrameScanAsync();
            await StopCropSurveyAsync();
            await _sizeQueue.HoldAsync(item);
        }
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
