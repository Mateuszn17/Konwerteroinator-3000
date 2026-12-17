using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// Sekcja pod licznikami w KONWERSJI: animacja bieżącego etapu albo dziennik.
public partial class MainWindow
{
    /// <summary>Scena widoczna w sekcji; zastępowana przy zmianie etapu.</summary>
    private AnimScene? _stageScene;

    /// <summary>Etap pokazywany przez scenę; null = plansza spoczynku.</summary>
    private ConversionStage? _sceneStage;

    /// <summary>Szczegóły bieżącego pliku (koder, odszumianie, profil DV) - wybierają wariant animacji.</summary>
    private StageDetails? _stageDetails;

    /// <summary>Widoczna animacja (true) albo dziennik (false); zapamiętane w preferencjach.</summary>
    private bool _showAnimation = true;

    /// <summary>Widać scenę pauzy kolejki.</summary>
    private bool _pauseSceneShown;

    /// <summary>Scena sprzed pauzy (etap albo plansza spoczynku z opisem) - wraca po wznowieniu.</summary>
    private (ConversionStage? Stage, string Caption) _beforePause;

    /// <summary>Opis bieżącej sceny.</summary>
    private string _sceneCaption = "";

    /// <summary>Opis stoi po lewej stronie animacji (niska, szeroka sekcja); false = pod animacją.</summary>
    private bool _captionSide;

    /// <summary>Czas pojawiania się nowej sceny i wygaszania starej (decyzja Matiego: sekunda).</summary>
    private static readonly TimeSpan SceneFade = TimeSpan.FromSeconds(1);

    private const double CaptionSideWidth = 280;

    /// <summary>
    /// Pole sceny w Viewboxie: przy zmianie stara scena wygasa, a nowa pojawia się na niej
    /// (obie przez sekundę) - tak samo przy etapach, pauzie, wznowieniu i końcu kolejki.
    /// </summary>
    private readonly Grid _sceneHost = new() { Width = AnimScene.SceneWidth, Height = AnimScene.SceneHeight };

    private static readonly Brush SegActiveBack = Anim.ToBrush("#1C0F10");
    private static readonly Brush SegActiveBorder = Anim.ToBrush("#EF4444");
    private static readonly Brush SegActiveText = Anim.ToBrush("#EAEAEA");
    private static readonly Brush SegIdleText = Anim.ToBrush("#8A8A8A");

    private void InitializeStageView()
    {
        _showAnimation = UserPreferences.LoadConversionView() != UserPreferences.ConversionViewLog;
        StageViewbox.Child = _sceneHost;
        ShowIdleScene(Strings.Anim_Idle);
        ApplyConversionView();
    }

    // ---------------------------------------------------------------------
    //  Przełącznik ANIMACJA / DZIENNIK
    // ---------------------------------------------------------------------

    private void BtnViewAnimation_Click(object sender, RoutedEventArgs e) => SetConversionView(animation: true);

    private void BtnViewLog_Click(object sender, RoutedEventArgs e) => SetConversionView(animation: false);

    private void SetConversionView(bool animation)
    {
        if (animation == _showAnimation) return;
        _showAnimation = animation;
        UserPreferences.SaveConversionView(animation ? UserPreferences.ConversionViewAnimation : UserPreferences.ConversionViewLog);
        ApplyConversionView();

        // Dziennik zbierał wpisy w tle - pokazujemy najnowsze. Przewinięcie dopiero po ułożeniu
        // odkrytego pola (priorytet Loaded); ukryte pole nie ma jeszcze wymiarów i ScrollToEnd nic nie robi.
        if (!animation) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, TxtLog.ScrollToEnd);
    }

    /// <summary>
    /// Widoczność animacji i dziennika oraz wygląd przełącznika. Ukryta scena stoi
    /// w miejscu (zegary animacji nie tykają na darmo); dziennik zbiera wpisy zawsze.
    /// </summary>
    private void ApplyConversionView()
    {
        StageView.Visibility = _showAnimation ? Visibility.Visible : Visibility.Collapsed;
        TxtLog.Visibility = _showAnimation ? Visibility.Collapsed : Visibility.Visible;
        TxtLogHeader.Text = _showAnimation ? Strings.Convert_AnimHeader : Strings.Convert_LogHeader;
        StyleSegment(BtnViewAnimation, _showAnimation);
        StyleSegment(BtnViewLog, !_showAnimation);
        UpdateSceneRunning();
    }

    private static void StyleSegment(Button button, bool active)
    {
        button.Background = active ? SegActiveBack : Brushes.Transparent;
        button.BorderBrush = active ? SegActiveBorder : Brushes.Transparent;
        button.Foreground = active ? SegActiveText : SegIdleText;
    }

    // ---------------------------------------------------------------------
    //  Sceny
    // ---------------------------------------------------------------------

    /// <summary>Animacja etapu (zdarzenie kroku z etapem); ten sam etap nie zaczyna sceny od nowa.</summary>
    private void ShowStageScene(ConversionStage stage)
    {
        if (stage == _sceneStage && _stageScene is not null) return;
        _sceneStage = stage;
        (string text, string tools) = StageAnimations.Caption(stage, _stageDetails);
        ReplaceScene(StageAnimations.Build(stage, _stageDetails), text, string.Format(Strings.Anim_Tools, tools));
    }

    /// <summary>Plansza spoczynku: przed startem, między plikami i po STOP.</summary>
    private void ShowIdleScene(string caption) => ShowMomentScene(StageAnimations.Moment.Idle, caption);

    private void ShowMomentScene(StageAnimations.Moment moment, string caption)
    {
        _sceneStage = null;
        ReplaceScene(StageAnimations.BuildMoment(moment), caption, "");
    }

    /// <summary>
    /// Przerwa po zakończonym etapie: scena gra dalej, a w ostatniej sekundzie przerwy
    /// się wygasza - następny etap pojawia się już na pustym polu.
    /// </summary>
    private void FadeOutSceneAfter(TimeSpan wait)
    {
        if (_stageScene is null) return;

        // Jedna animacja od bieżącej jasności: dokończenie pojawiania się (krótki etap mógł
        // się skończyć w trakcie), pełna jasność do ostatniej sekundy przerwy, potem wygaszenie.
        // Animacja z opóźnionym startem nie nadaje się - do swojego startu zamroziłaby
        // jasność z chwili podmiany (np. 10% z połowy pojawiania się).
        TimeSpan fadeStart = wait > SceneFade ? wait - SceneFade : TimeSpan.Zero;
        TimeSpan appeared = fadeStart < SceneFade ? fadeStart : SceneFade;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(appeared)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(fadeStart)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(wait)));
        _stageScene.Root.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void ReplaceScene(AnimScene scene, string caption, string tools)
    {
        if (_stageScene is AnimScene old) FadeOutAndRemove(old);
        _stageScene = scene;
        _sceneHost.Children.Add(scene.Root);
        _sceneCaption = caption;
        TxtStageCaption.Text = caption;
        TxtStageTools.Text = tools;
        TxtStageTools.Visibility = tools.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        scene.Root.Opacity = 0;
        scene.Root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, SceneFade));   // nowa scena pojawia się przez sekundę
        UpdateSceneRunning();
    }

    /// <summary>
    /// Stara scena gaśnie przez sekundę od bieżącej jasności (po przerwie między etapami
    /// jest już wygaszona) i dopiero wtedy znika z pola, a jej zegary stają.
    /// </summary>
    private void FadeOutAndRemove(AnimScene old)
    {
        var fade = new DoubleAnimation(0, SceneFade);
        fade.Completed += (_, _) =>
        {
            _sceneHost.Children.Remove(old.Root);
            old.Stop();
        };
        old.Root.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    // ---------------------------------------------------------------------
    //  Pauza i koniec kolejki
    // ---------------------------------------------------------------------

    /// <summary>
    /// W pauzie kolejki zamiast sceny etapu - pulsujący znak pauzy; po wznowieniu wraca
    /// scena sprzed pauzy. Scena stoi w miejscu, gdy zamiast niej widać dziennik.
    /// </summary>
    private void UpdateSceneRunning()
    {
        bool paused = _pauseActive && _running;
        if (paused && !_pauseSceneShown)
        {
            _beforePause = (_sceneStage, _sceneCaption);
            _pauseSceneShown = true;   // przed podmianą - ReplaceScene wraca tutaj
            ShowMomentScene(StageAnimations.Moment.Pause, Strings.Step_Paused);
        }
        else if (!paused && _pauseSceneShown)
        {
            _pauseSceneShown = false;
            if (_beforePause.Stage is ConversionStage stage)
            {
                _sceneStage = null;   // ta sama scena ma zostać zbudowana od nowa
                ShowStageScene(stage);
            }
            else
            {
                ShowIdleScene(_beforePause.Caption);
            }
        }

        if (_stageScene is null) return;
        if (_showAnimation) _stageScene.Resume();
        else _stageScene.Pause();
    }

    /// <summary>Koniec kolejki: falująca flaga mety (po STOP - zwykła plansza spoczynku).</summary>
    private void ShowFinishedScene(bool completed)
    {
        _pauseSceneShown = false;   // kolejka zatrzymana w pauzie nie wraca do sceny sprzed niej
        if (completed) ShowMomentScene(StageAnimations.Moment.Finish, Strings.Common_Finished);
        else ShowIdleScene(Strings.Common_Finished);
    }

    // ---------------------------------------------------------------------
    //  Opis pod animacją albo obok niej
    // ---------------------------------------------------------------------

    /// <summary>
    /// Najmniejsza sensowna wysokość sekcji PRZEBIEG KONWERSJI (z nagłówkiem): scena ma wtedy mniej więcej
    /// połowę swojego rozmiaru i dalej da się z niej coś odczytać, a w dzienniku mieści się kilka wpisów.
    /// </summary>
    private const double MinStageSectionHeight = 205;

    private void ConvertPanel_SizeChanged(object sender, SizeChangedEventArgs e) => FitConvertPanel();

    /// <summary>
    /// Zawartość KONWERSJI wypełnia zakładkę co do piksela - przebieg konwersji dostaje to, co zostaje pod
    /// postępem i wskaźnikami. Gdyby miał być niższy niż minimum, zawartość jest wyższa od zakładki i się przewija.
    /// </summary>
    private void FitConvertPanel()
    {
        double above = HeightWithMargin(CardProgress) + HeightWithMargin(CardStats);
        double available = PanelConvert.ActualHeight;
        if (available <= 0 || CardStats.ActualHeight <= 0) return;

        double needed = above + MinStageSectionHeight;
        bool scrolls = needed > available;
        GridConvert.Height = scrolls ? needed : available;
        GridConvert.Margin = new Thickness(0, 0, scrolls ? 6 : 0, 0);   // odstęp od paska przewijania, jak w innych zakładkach

        static double HeightWithMargin(FrameworkElement card) => card.ActualHeight + card.Margin.Top + card.Margin.Bottom;
    }

    private void StageView_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyCaptionLayout();

    /// <summary>
    /// Opis pod animacją zabiera jej wysokość, opis obok - szerokość. Wybrany jest układ,
    /// w którym animacja wychodzi większa (scena ma stałe proporcje 640 x 230); próg 5%
    /// chroni przed przeskakiwaniem tam i z powrotem przy zmianie rozmiaru okna.
    /// </summary>
    private void ApplyCaptionLayout()
    {
        double width = StageView.ActualWidth - 16, height = StageView.ActualHeight - 12;
        if (width <= 0 || height <= 0) return;

        double captionHeight = _captionSide || StageCaption.ActualHeight <= 0 ? 48 : StageCaption.ActualHeight + 14;
        double scaleBelow = Math.Min(width / AnimScene.SceneWidth, (height - captionHeight) / AnimScene.SceneHeight);
        double scaleSide = Math.Min((width - CaptionSideWidth) / AnimScene.SceneWidth, height / AnimScene.SceneHeight);
        bool side = _captionSide ? scaleSide >= scaleBelow * 0.95 : scaleSide > scaleBelow * 1.05;
        if (side == _captionSide) return;
        _captionSide = side;

        Grid.SetRow(StageViewbox, 0);
        Grid.SetRowSpan(StageViewbox, side ? 2 : 1);
        Grid.SetColumn(StageViewbox, side ? 1 : 0);
        Grid.SetColumnSpan(StageViewbox, side ? 1 : 2);
        StageViewbox.Margin = side ? new Thickness(4, 8, 8, 8) : new Thickness(8, 6, 8, 0);

        Grid.SetRow(StageCaption, side ? 0 : 1);
        Grid.SetRowSpan(StageCaption, side ? 2 : 1);
        Grid.SetColumn(StageCaption, 0);
        Grid.SetColumnSpan(StageCaption, side ? 1 : 2);
        StageCaption.Width = side ? CaptionSideWidth : double.NaN;
        StageCaption.HorizontalAlignment = side ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        StageCaption.VerticalAlignment = side ? VerticalAlignment.Center : VerticalAlignment.Top;
        StageCaption.Margin = side ? new Thickness(18, 0, 0, 0) : new Thickness(12, 4, 12, 10);
        StageCaptionDashLeft.Visibility = StageCaptionDashRight.Visibility = side ? Visibility.Collapsed : Visibility.Visible;
        TxtStageCaption.TextAlignment = TxtStageTools.TextAlignment = side ? TextAlignment.Left : TextAlignment.Center;
        TxtStageTools.Margin = new Thickness(0, side ? 10 : 2, 0, 0);   // obok animacji narzędzia odsunięte od opisu
        StageCaptionText.Margin = side ? new Thickness(0) : new Thickness(10, 0, 10, 0);
        StageCaptionText.MaxWidth = side ? CaptionSideWidth - 18 : 620;
    }
}
