using System.Globalization;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Konwerteroinator.Core;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>
/// Punkt startowy aplikacji. Ustawia język, otwiera MainWindow (wskazane
/// w App.xaml przez StartupUri) i przechwytuje błędy, których nie obsłużył
/// żaden fragment kodu.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// Limit klatek wszystkich animacji programu. Bez niego WPF rysuje je w rytmie monitora
    /// (np. 144 razy na sekundę) - obraz wygląda tak samo, a procesor jest potrzebny konwersji.
    /// </summary>
    private const int MaxAnimationFrameRate = 60;

    // Konstruktor statyczny działa raz, przed pierwszym użyciem klasy - domyślną wartość właściwości
    // trzeba zmienić, zanim powstanie jakakolwiek animacja
    static App() =>
        Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata(MaxAnimationFrameRate));

    protected override void OnStartup(StartupEventArgs e)
    {
        // Język przed utworzeniem okna - teksty z XAML ({x:Static}) są czytane
        // przy jego budowie. Wybór z ustawień, a bez niego język Windows
        // (ustawienia Windows odczytane, zanim program je nadpisze).
        AppLanguage language = Languages.Resolve(UserPreferences.LoadLanguage(), CultureInfo.CurrentUICulture);
        Languages.Apply(language, CultureInfo.CurrentCulture);

        base.OnStartup(e);

        // Nieobsłużony wyjątek w wątku okna domyślnie zamyka program bez
        // słowa. Zamiast tego pokazujemy komunikat i pracujemy dalej -
        // trwająca konwersja działa w tle i nie musi przez to przepaść.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        string text = string.Format(Strings.Error_Unexpected_Text, e.Exception.Message, e.Exception.GetType().FullName);
        try
        {
            MessageDialog.Show(MainWindow, text, Strings.Error_Unexpected_Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception)
        {
            // Okno w motywie programu samo nie powstało (np. uszkodzone zasoby) - zostaje systemowe
            MessageBox.Show(text, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
