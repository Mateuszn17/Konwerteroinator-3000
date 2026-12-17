using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// Wybór trybu w USTAWIENIACH: trzy karty na tle z kropek i opcje, które
// pojawiają się dopiero po wyborze. Na starcie nie jest wybrany żaden tryb.
public partial class MainWindow
{
    /// <summary>Wybrany tryb; null = jeszcze żaden (widać same karty).</summary>
    private ConversionMode? _mode;

    /// <summary>Wysokość karty wyboru, gdy tryb jest już wybrany - pod kartami zostaje pas kropek.</summary>
    private const double ModeCardHeight = 262;

    /// <summary>Bez wybranego trybu karta zajmuje resztę panelu, ale nie mniej niż tyle.</summary>
    private const double ModeCardMinOpenHeight = 270;

    /// <summary>Odstęp między kartami (margines stylu Card).</summary>
    private const double CardGap = 12;

    private void BtnModeQuality_Click(object sender, RoutedEventArgs e) => SetMode(ConversionMode.Quality);

    private void BtnModeSize_Click(object sender, RoutedEventArgs e) => SetMode(ConversionMode.Size);

    private void BtnModeCopy_Click(object sender, RoutedEventArgs e) => SetMode(ConversionMode.Copy);

    private void SetMode(ConversionMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        UpdateModeUi();
        AnimateModeOptions();
    }

    private static readonly Brush ModeActiveBack = Anim.ToBrush("#1C0F10");
    private static readonly Brush ModeActiveBorder = Anim.ToBrush("#EF4444");
    private static readonly Brush ModeInactiveBack = Anim.ToBrush("#0E0E0E");
    private static readonly Brush ModeInactiveBorder = Anim.ToBrush("#2A2A2A");

    /// <summary>Zaznaczona karta, cel kropek i karty opcji widoczne w danym trybie.</summary>
    private void UpdateModeCards()
    {
        Button? selected = _mode switch
        {
            ConversionMode.Quality => BtnModeQuality,
            ConversionMode.Size => BtnModeSize,
            ConversionMode.Copy => BtnModeCopy,
            _ => null,
        };
        foreach (Button card in new[] { BtnModeQuality, BtnModeSize, BtnModeCopy })
        {
            card.Background = card == selected ? ModeActiveBack : ModeInactiveBack;
            card.BorderBrush = card == selected ? ModeActiveBorder : ModeInactiveBorder;
        }
        ModeDots.Target = selected;
        BoxModeHint.Visibility = Show(_mode is null);
        PnlModeOptions.Visibility = Show(_mode is not null);

        bool encoding = _mode is ConversionMode.Quality or ConversionMode.Size;
        CardCommon.Visibility = CardModeSettings.Visibility = CardSizeTest.Visibility = Show(encoding);
        CardCopy.Visibility = Show(_mode == ConversionMode.Copy);
        FitModeCard(animate: true);

        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Wysokość karty wyboru: bez trybu sięga dołu panelu, równo z listą plików po lewej
    /// (pod spodem nic nie ma, więc odstęp od dołu znika), a po wyborze robi miejsce opcjom.
    /// </summary>
    private void FitModeCard(bool animate)
    {
        CardMode.Margin = new Thickness(0, 0, 0, _mode is null ? 0 : CardGap);
        double open = PanelSettings.ActualHeight - CardFile.ActualHeight - CardGap;
        double height = _mode is null ? Math.Max(ModeCardMinOpenHeight, open) : ModeCardHeight;
        if (height == _modeCardTarget) return;

        // Pierwsze ustawienie i zmiana rozmiaru okna od razu - animowana jest tylko zmiana trybu
        if (animate && _modeCardTarget > 0 && IsLoaded)
        {
            CardMode.BeginAnimation(HeightProperty, new DoubleAnimation
            {
                To = height,
                Duration = TimeSpan.FromMilliseconds(420),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            });
        }
        else
        {
            CardMode.BeginAnimation(HeightProperty, null);
            CardMode.Height = height;
        }
        _modeCardTarget = height;
    }

    /// <summary>Wysokość karty wyboru, do której dochodzi (albo już doszła) animacja.</summary>
    private double _modeCardTarget;

    /// <summary>Widoczne karty opcji wjeżdżają od dołu, jedna po drugiej.</summary>
    private void AnimateModeOptions()
    {
        int delay = 120;
        foreach (FrameworkElement card in PnlModeOptions.Children)
        {
            if (card.Visibility != Visibility.Visible) continue;
            Anim.FadeSlideIn(card, delayMs: delay, fromY: 36, ms: 380);
            delay += 80;
        }
    }

    private void PanelSettings_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Także zmiana karty pliku nad kartą trybu (rozmiary pojawiają się po wyborze pliku)
        if (_uiReady && e.HeightChanged) FitModeCard(animate: false);
    }

    /// <summary>Przewinięte poza widok kropki nie muszą się ruszać.</summary>
    private void PanelSettings_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateModeDots();

    /// <summary>
    /// Kropki stoją tylko wtedy, gdy ich nie widać: okno zminimalizowane albo karta przewinięta poza widok.
    /// Na innych zakładkach kontrolka zatrzymuje się sama (IsVisible).
    /// </summary>
    private void UpdateModeDots() =>
        ModeDots.IsPaused = WindowState == WindowState.Minimized
                            || PanelSettings.VerticalOffset > CardFile.ActualHeight + CardMode.ActualHeight;

    // ---------------------------------------------------------------------
    //  Tryb BEZ KODOWANIA: co się zmieni w pliku
    // ---------------------------------------------------------------------

    private void BtnCopyGoToCrop_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelPreview);

    private void BtnCopyGoToContainer_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelContainer);

    /// <summary>Dlaczego kadru tego pliku nie da się zmienić bez kodowania; null = da się albo kadr jest pełny.</summary>
    private static string? CopyCropProblem(FileItem item, string cropText)
    {
        if (item.Analysis is not { Width: > 0 } media || !CropSize.TryParse(cropText, out CropSize crop)) return null;
        return StreamCrop.For(media, crop).IsEmpty || StreamCrop.IsSupported(media)
            ? null
            : string.Format(Strings.Copy_CropUnsupported, media.VideoFormat);
    }

    /// <summary>Kafelki trybu: kadr po przycięciu, stan kontenera i rozmiar wyniku.</summary>
    private void UpdateCopyInfo()
    {
        if (_mode != ConversionMode.Copy) return;

        FileItem? item = SelectedItem;
        MediaAnalysis? media = item?.Analysis;
        if (media is { Width: > 0 } && CropSize.TryParse(TxtCrop.Text, out CropSize wanted))
        {
            StreamCrop crop = StreamCrop.For(media, wanted);
            CropSize size = crop.ApplyTo(media);
            TxtCopyCrop.Text = $"{size.Width} x {size.Height}";
            TxtCopyCropInfo.Text = crop.IsEmpty
                ? Strings.Copy_CropNone
                : string.Format(Strings.Copy_CropInfo, media.Width, media.Height, crop.Top, crop.Bottom, crop.Left, crop.Right);
        }
        else
        {
            TxtCopyCrop.Text = DisplayFormat.Unknown;
            TxtCopyCropInfo.Text = item is null ? Strings.Copy_NoFile : "";
        }

        ContainerEditor? editor = item?.ContainerEditor;
        bool edited = editor is { IsEnabled: true };
        TxtCopyContainer.Text = item is null ? DisplayFormat.Unknown : edited ? Strings.Copy_ContainerEdited : Strings.Copy_ContainerUnchanged;
        ContainerSummary? sizes = editor?.Summarize();
        long? result = sizes?.SourceVideoBytes + sizes?.KeptBytes + sizes?.AddedBytes;
        TxtCopyContainerInfo.Text = result is long bytes
            ? string.Format(Strings.Copy_ResultSize, DisplayFormat.Size(bytes)) +
              (edited ? $" ({new SizeDelta(sizes!.SourceBytes, bytes).BytesText})" : "")
            : "";

        string? problem = item is null ? null : CopyCropProblem(item, TxtCrop.Text);
        TxtCopyProblem.Text = problem ?? "";
        BoxCopyProblem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------------------------------------------------------------
    //  Tryb ROZMIAR: panel budżetu
    // ---------------------------------------------------------------------

    private static readonly Brush BudgetOk = Anim.ToBrush("#EAEAEA");
    private static readonly Brush BudgetOver = Anim.ToBrush("#EF4444");

    /// <summary>Długość pasków budżetu i źródła w procentach wspólnej skali - odtwarzana po zmianie szerokości okna.</summary>
    private (double Target, double Source) _budgetBars;

    /// <summary>
    /// Żywy podgląd budżetu: ile to Mb/s i GB, jak wypada na tle bitrate źródła
    /// i ile bitrate przypada na megapiksel obrazu. Ostrzega, gdy target przekracza
    /// bitrate źródła - 2-pass ABR wydaje CAŁY budżet, więc plik mógłby urosnąć.
    /// </summary>
    private void UpdateBudgetInfo()
    {
        UpdateCopyInfo();
        UpdateContainerVideo();
        if (_mode != ConversionMode.Size) return;

        double limit = InvariantNumber.ParseOrDefault(TxtSizeLimit.Text, Defaults.SizeLimitGiBPerHour);
        MediaAnalysis? info = SelectedItem?.Analysis;
        CropSize? crop = CropSize.TryParse(TxtCrop.Text, out CropSize c) ? c : null;
        BudgetEstimate budget = BudgetEstimate.Calculate(limit, info?.Width ?? 0, info?.Height ?? 0, crop,
                                                         CmbResolution.SelectedIndex, info?.VideoBitrateKbps ?? 0,
                                                         info?.OverallBitrateKbps ?? 0);
        bool over = budget.ExceedsSource;

        // ----- Liczby -----
        TxtBudgetTarget.Text = $"{budget.TargetMbps:N2}";
        double duration = SelectedItem is FileItem item ? DurationOf(item) : 0;
        TxtBudgetSize.Text = duration > 0 ? DisplayFormat.Size((long)(budget.TargetKbps * 125.0 * duration)) : DisplayFormat.Unknown;
        TxtBudgetSizeInfo.Text = duration > 0
            ? string.Format(Strings.Budget_SizeInfo, DisplayFormat.Duration(TimeSpan.FromSeconds(duration)))
            : Strings.Budget_NoFile;
        TxtBudgetOutput.Text = budget.OutputWidth > 0 ? $"{budget.OutputWidth} x {budget.OutputHeight}" : DisplayFormat.Unknown;
        TxtBudgetDensity.Text = budget.MbpsPerMegapixel is double perMegapixel
            ? string.Format(Strings.Budget_Density, budget.OutputMegapixels, perMegapixel)
            : "";

        // ----- Porównanie ze źródłem: pierścień i dwa paski we wspólnej skali -----
        GaugeBudget.AnimateTo(budget.PercentOfSource);
        TxtBudgetPercent.Text = budget.PercentOfSource is double percent ? $"{percent:N0}%" : DisplayFormat.Unknown;
        TxtBudgetPercent.Foreground = TxtBudgetTarget.Foreground = over ? BudgetOver : BudgetOk;

        double sourceMbps = budget.SourceVideoKbps / 1000.0;
        TxtBudgetSourceLabel.Text = budget.SourceIsWholeFile ? Strings.Budget_SourceWholeFile : Strings.Budget_Source;
        TxtBudgetSource.Text = sourceMbps > 0 ? $"{sourceMbps:N2} Mb/s" : DisplayFormat.Unknown;
        TxtBudgetBar.Text = $"{budget.TargetMbps:N2} Mb/s";
        BarBudget.Background = over ? BudgetOver : BudgetOk;

        double scale = Math.Max(budget.TargetMbps, sourceMbps);
        _budgetBars = scale > 0 ? (budget.TargetMbps / scale * 100, sourceMbps / scale * 100) : (0, 0);
        Anim.SetBarWidth(BarBudgetBack, BarBudget, _budgetBars.Target, 450);
        Anim.SetBarWidth(BarSourceBack, BarSource, _budgetBars.Source, 450);

        BoxBudgetWarn.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BudgetBars_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Anim.SnapBarWidth(BarBudgetBack, BarBudget, _budgetBars.Target);
        Anim.SnapBarWidth(BarSourceBack, BarSource, _budgetBars.Source);
    }
}
