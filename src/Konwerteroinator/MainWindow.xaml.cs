using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>
/// Główne okno programu. Klasa jest podzielona na kilka plików (partial):
/// <list type="bullet">
///   <item>MainWindow.xaml.cs - start, nawigacja, splash, zamykanie,</item>
///   <item>MainWindow.Files.cs - folder roboczy i lista plików,</item>
///   <item>MainWindow.Settings.cs - panel ustawień i zapis settings.txt,</item>
///   <item>MainWindow.Crop.cs - panel kadru i podgląd,</item>
///   <item>MainWindow.Container.cs - panel kontenera (ścieżki, rozmiary, plan muxu),</item>
///   <item>MainWindow.Conversion.cs - kolejka konwersji i dashboard.</item>
/// </list>
/// Kontrolki z MainWindow.xaml (x:Name="...") są dostępne jako pola klasy.
/// Logika konwersji jest w projekcie Konwerteroinator.Core - okno tylko ją
/// wywołuje i pokazuje wyniki.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ToolSet _tools = ToolSet.Default;

    /// <summary>
    /// Zdarzenia kontrolek (TextChanged, SelectionChanged...) potrafią zadziałać
    /// już przy wypełnianiu okna wartościami startowymi - do tego czasu je ignorujemy.
    /// </summary>
    private bool _uiReady;

    private bool _splashShown;

    /// <summary>Okno się zamyka - kończąca się w tle kolejka nie pokazuje już podsumowania.</summary>
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);

        _sizeQueue = new ContainerSizeQueue(_tools.PathOf(Tool.Ffmpeg));
        _sizeQueue.Changed += SizeQueue_Changed;

        LstFiles.ItemsSource = _files;
        LstFinished.ItemsSource = _finished;
        _dashboardTimer.Tick += DashboardTimer_Tick;
        InitializeSettingsPanel();
        InitializeSizeTest();
        InitializeLanguageList();
        InitializeShutdownOption();
        ShowContainerNoSelection();
        ShowQueueCounters(0, 0, 0, 0);
        InitializeStageStrip();
        InitializeStageView();
        TxtPercent.Text = $"{0.0:N1} %";   // separator dziesiętny według języka
        StartTitleGradient();
        ShowPanel(PanelSettings);

        StateChanged += (_, _) => UpdateModeDots();   // zminimalizowane okno nie rysuje tła

        _uiReady = true;
        UpdateModeUi();
    }

    /// <summary>
    /// Okno nie może być większe niż obszar roboczy monitora (bez paska zadań),
    /// na którym się otworzyło - przy kilku monitorach nie musi to być monitor
    /// główny. Obszar jest w jednostkach niezależnych od DPI, więc działa także
    /// przy skalowaniu 125/150%. Wywoływane po ustawieniu pozycji okna (Loaded),
    /// a przed pierwszym narysowaniem.
    /// </summary>
    private void FitToWorkArea()
    {
        Rect workArea = MonitorWorkArea.Of(this);
        if (Width <= workArea.Width && Height <= workArea.Height) return;

        if (Width > workArea.Width) Width = Math.Floor(workArea.Width * 0.97);
        if (Height > workArea.Height) Height = Math.Floor(workArea.Height * 0.96);

        // Po zmniejszeniu - ponownie na środek tego samego monitora
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + (workArea.Height - Height) / 2;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        FitToWorkArea();
        WarmUpPanels();
        CleanUpPreviewFolder();
        SetCropMode(accurate: false);

        // Liczniki wydajności otwierają się nawet sekundę - w tle, pod splashem
        _counters = await Task.Run(ResourceCounters.Create);

        // Wydanie portable: zawsze folder, z którego uruchomiono program - filmy
        // wrzuca się obok "Konwerteroinator 3000.exe". Zwykle: ostatni folder
        // roboczy, a gdy go brak (pierwsze uruchomienie, folder usunięty) -
        // systemowy folder Wideo. Inny folder wybiera się przyciskiem Folder...
        string folder = PortableMode.RootFolder ?? UserPreferences.LoadLastFolder();
        if (folder == "" || !Directory.Exists(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }

        if (folder != "" && Directory.Exists(folder))
        {
            TxtFolder.Text = folder;
            await ScanFilesAsync();
        }
        else if (_tools.Missing(ToolSet.Required).Count > 0)
        {
            ShowMissingToolsInSummary();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_control is not null)
        {
            bool stop = AskYesNo(Strings.Close_Question, Strings.Close_Title, MessageBoxImage.Warning);
            if (!stop)
            {
                e.Cancel = true;
                return;
            }

            // Zabija bieżący proces narzędzia od razu (w tym samym wywołaniu),
            // więc ffmpeg nie zostanie w tle po zamknięciu okna
            _control.StopNow();
        }

        _closing = true;
        _previewCts?.Cancel();
        _scanCts?.Cancel();
        _surveyCts?.Cancel();
        _containerCts?.Cancel();
        _sizeQueue.CancelAll();   // zabija też wstrzymane pomiary
        _sizeTest?.Cts.Cancel();
        _zoomWindow?.Close();   // okno bez właściciela - samo by się nie zamknęło i trzymało program przy życiu
        _dashboardTimer.Stop();
        _gpuMonitor?.Dispose();
        _counters?.Dispose();
    }

    // ---------------------------------------------------------------------
    //  Nawigacja paneli
    // ---------------------------------------------------------------------

    private void BtnNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender == BtnNavSettings) ShowPanel(PanelSettings);
        else if (sender == BtnNavPreview) ShowPanel(PanelPreview);
        else if (sender == BtnNavContainer) ShowPanel(PanelContainer);
        else if (sender == BtnNavConvert) ShowPanel(PanelConvert);
        else if (sender == BtnNavFinished)
        {
            ShowPanel(PanelFinished);
            UpdateFinished();
            StartReadingFinished();   // rozmiary wideo czytane dopiero, gdy są potrzebne
        }
        else if (sender == BtnNavHelp) ShowPanel(PanelHelp);
    }

    /// <summary>
    /// Zakładki zbudowane z wyprzedzeniem, pod splashem. WPF tworzy elementy
    /// zwiniętego (Collapsed) panelu dopiero przy pierwszym pokazaniu - pierwsze
    /// kliknięcie zakładki zacinało okno na ułamek sekundy. Panel "Hidden" jest
    /// niewidoczny, ale układany, więc jego szablony powstają od razu; po jednym
    /// przebiegu układu panele wracają do stanu Collapsed.
    /// </summary>
    private void WarmUpPanels()
    {
        FrameworkElement[] panels = [PanelPreview, PanelContainer, PanelConvert, PanelFinished, PanelHelp];
        foreach (FrameworkElement panel in panels) panel.Visibility = Visibility.Hidden;

        Dispatcher.InvokeAsync(() =>
        {
            foreach (FrameworkElement panel in panels)
            {
                if (panel.Visibility == Visibility.Hidden) panel.Visibility = Visibility.Collapsed;
            }
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private static readonly Brush NavActiveText = Anim.ToBrush("#EAEAEA");
    private static readonly Brush NavInactiveText = Anim.ToBrush("#8A8A8A");
    private static readonly Brush NavActiveLine = Anim.ToBrush("#EF4444");

    private void ShowPanel(FrameworkElement panel)
    {
        (FrameworkElement Panel, Button Tab)[] tabs =
        [
            (PanelSettings, BtnNavSettings),
            (PanelPreview, BtnNavPreview),
            (PanelContainer, BtnNavContainer),
            (PanelConvert, BtnNavConvert),
            (PanelFinished, BtnNavFinished),
            (PanelHelp, BtnNavHelp),
        ];

        foreach (var (p, tab) in tabs)
        {
            bool active = p == panel;
            p.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            tab.BorderBrush = active ? NavActiveLine : Brushes.Transparent;
            tab.Foreground = active ? NavActiveText : NavInactiveText;
        }
        Anim.FadeSlideIn(panel, fromY: 12, ms: 260);
        if (panel == PanelPreview) StartRequestedPreview();   // kadr jest analizowany dopiero po wejściu w zakładkę
    }

    // ---------------------------------------------------------------------
    //  Tytuł i splash
    // ---------------------------------------------------------------------

    /// <summary>Gradient tytułu przelewający się czerwień - szarość, w nieskończoność.</summary>
    private void StartTitleGradient()
    {
        var red = new GradientStop(Anim.ToColor("#EF4444"), 0.0);
        var gray = new GradientStop(Anim.ToColor("#A1A1AA"), 1.0);
        TxtTitle.Foreground = new LinearGradientBrush(new GradientStopCollection { red, gray }, new Point(0, 0), new Point(1, 0));

        red.BeginAnimation(GradientStop.ColorProperty, ColorLoop(gray.Color));
        gray.BeginAnimation(GradientStop.ColorProperty, ColorLoop(red.Color));

        static ColorAnimation ColorLoop(Color to) => new()
        {
            To = to,
            Duration = TimeSpan.FromSeconds(2.8),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        };
    }

    /// <summary>
    /// Splash: napis litera po literze (wjazd z dołu z odbiciem), oddychająca
    /// poświata pod "3000", po chwili wyjście z przybliżeniem.
    /// </summary>
    private void Window_ContentRendered(object? sender, EventArgs e)
    {
        if (_splashShown) return;
        _splashShown = true;

        const int startMs = 120;
        int letters = AddSplashLetters(SplashLine1, "KONWERTEROINATOR", size: 58, "#EAEAEA", startMs, stepMs: 42);
        int line2Start = startMs + letters * 42 + 120;
        AddSplashLetters(SplashLine2, "3 0 0 0", size: 46, "#EF4444", line2Start, stepMs: 70);

        // Poświata = cień bez przesunięcia, z pulsującym rozmyciem
        var glow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Anim.ToColor("#EF4444"),
            ShadowDepth = 0,
            BlurRadius = 4,
            Opacity = 0.9,
        };
        SplashLine2.Effect = glow;
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, new DoubleAnimation
        {
            From = 4,
            To = 30,
            Duration = TimeSpan.FromMilliseconds(900),
            BeginTime = TimeSpan.FromMilliseconds(line2Start),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        });

        var exitTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2700) };
        exitTimer.Tick += (_, _) =>
        {
            exitTimer.Stop();

            var zoom = new ScaleTransform(1.0, 1.0);
            SplashStack.RenderTransform = zoom;
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, Anim.Double(1.08, 460));
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, Anim.Double(1.08, 460));

            DoubleAnimation fade = Anim.Double(0.0, 460);
            fade.Completed += (_, _) =>
            {
                SplashOverlay.Visibility = Visibility.Collapsed;
                glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, null);
            };
            SplashOverlay.BeginAnimation(OpacityProperty, fade);

            Anim.FadeSlideIn(MainGrid, fromY: 10, ms: 420);
        };
        exitTimer.Start();
    }

    /// <summary>Napis jako osobne litery, każda z własną, opóźnioną animacją wejścia.</summary>
    private static int AddSplashLetters(Panel panel, string text, double size, string colorHex, int startMs, int stepMs)
    {
        Brush brush = Anim.ToBrush(colorHex);
        for (int i = 0; i < text.Length; i++)
        {
            var shift = new TranslateTransform(0, size * 0.85);
            var letter = new TextBlock
            {
                Text = text[i].ToString(),
                FontFamily = new FontFamily("Consolas"),
                FontSize = size,
                FontWeight = FontWeights.Bold,
                Foreground = brush,
                Opacity = 0,
                RenderTransform = shift,
            };
            panel.Children.Add(letter);

            var begin = TimeSpan.FromMilliseconds(startMs + i * stepMs);
            letter.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260)) { BeginTime = begin });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(size * 0.85, 0.0, TimeSpan.FromMilliseconds(560))
            {
                BeginTime = begin,
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.65 },
            });
        }
        return text.Length;
    }

    // ---------------------------------------------------------------------
    //  Język
    // ---------------------------------------------------------------------

    /// <summary>Lista języków w panelu POMOC - zaznaczony ten, w którym program działa.</summary>
    private void InitializeLanguageList()
    {
        CmbLanguage.ItemsSource = Languages.All;
        CmbLanguage.SelectedItem = Languages.Current;
    }

    /// <summary>
    /// Wybór zapisywany od razu, a zmiana działa po ponownym uruchomieniu -
    /// wszystkie teksty (także już wypisane w dzienniku) są wtedy w jednym
    /// języku. Pytanie o restart jest już w nowo wybranym języku.
    /// </summary>
    private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || CmbLanguage.SelectedItem is not AppLanguage language) return;
        if (language == Languages.Current && UserPreferences.LoadLanguage() == language.Code) return;

        UserPreferences.SaveLanguage(language.Code);
        if (language == Languages.Current) return;   // powrót do bieżącego języka - nic do restartu

        if (_running)
        {
            ShowMessage(Languages.Get(nameof(Strings.Lang_AfterConversion), language), Languages.Get(nameof(Strings.Lang_Title), language));
            return;
        }

        MessageBoxResult answer = MessageDialog.Show(this,
            Languages.Get(nameof(Strings.Lang_RestartQuestion), language), Languages.Get(nameof(Strings.Lang_Title), language),
            MessageBoxButton.YesNo, MessageBoxImage.Question,
            [Languages.Get(nameof(Strings.Lang_RestartNow), language), Languages.Get(nameof(Strings.Lang_RestartLater), language)]);
        if (answer == MessageBoxResult.Yes) RestartProgram();
    }

    /// <summary>Nowy proces programu, potem zamknięcie bieżącego (konwersja na pewno nie trwa).</summary>
    private static void RestartProgram()
    {
        if (Environment.ProcessPath is not string exe) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        });
        Application.Current.Shutdown();
    }

    // ---------------------------------------------------------------------
    //  Pomocnicze
    // ---------------------------------------------------------------------

    // Komunikaty w motywie programu (MessageDialog) zamiast systemowego MessageBox

    private void ShowMessage(string text, string? title = null, MessageBoxImage icon = MessageBoxImage.Information) =>
        MessageDialog.Show(this, text, title, MessageBoxButton.OK, icon);

    /// <summary>
    /// Komunikat z listą problemów (po jednym na plik). Okno rośnie z treścią,
    /// więc długa lista (np. cały sezon) jest skracana - inaczej przycisk
    /// wypadłby poza ekran.
    /// </summary>
    /// <param name="format">Treść z miejscem {0} na listę.</param>
    private void ShowProblems(string format, List<string> problems, string title)
    {
        const int MaxListed = 8;
        List<string> lines = [.. problems.Take(MaxListed).Select(p => "•  " + p)];
        if (problems.Count > MaxListed) lines.Add(string.Format(Strings.ApplyAll_ProblemMore, problems.Count - MaxListed));

        ShowMessage(string.Format(format, string.Join("\n", lines)), title, MessageBoxImage.Error);
    }

    /// <param name="yes">Napis przycisku "Tak", np. "Przełącz na CPU"; null = napisy standardowe (Tak / Nie).</param>
    private bool AskYesNo(string text, string? title = null, MessageBoxImage icon = MessageBoxImage.Question,
                          string? yes = null, string? no = null) =>
        MessageDialog.Show(this, text, title, MessageBoxButton.YesNo, icon,
                           yes is null || no is null ? null : [yes, no]) == MessageBoxResult.Yes;
}
