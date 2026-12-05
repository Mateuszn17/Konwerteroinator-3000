using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

// Opieka nad komputerem w czasie konwersji: bez uśpienia i ponownego
// uruchomienia, a po całej kolejce - opcjonalne wyłączenie z odliczaniem.
public partial class MainWindow
{
    /// <summary>Czas odliczania do wyłączenia (minuty), w kolejności listy; pierwszy jest domyślny.</summary>
    private static readonly int[] ShutdownDelays = [5, 15, 30, 60];

    private ShutdownBlocker? _shutdownBlocker;
    private KeepAwakeRequest? _keepAwake;

    /// <summary>Wywoływane w konstruktorze okna, przed jego pokazaniem.</summary>
    private void InitializeShutdownOption()
    {
        _shutdownBlocker = new ShutdownBlocker(this);
        CmbShutdownDelay.ItemsSource = ShutdownDelays.Select(m => string.Format(Strings.Convert_ShutdownDelayItem, m)).ToList();
        CmbShutdownDelay.SelectedIndex = 0;
    }

    private int ShutdownDelayMinutes => ShutdownDelays[Math.Max(0, CmbShutdownDelay.SelectedIndex)];

    private bool ShutdownRequested => ChkShutdown.IsChecked == true;

    /// <summary>
    /// Opcję można zmienić także w trakcie konwersji - liczy się stan z chwili
    /// zakończenia kolejki. Zmiana w trakcie trafia do dziennika.
    /// </summary>
    private void ChkShutdown_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        CmbShutdownDelay.IsEnabled = ShutdownRequested;
        LogShutdownOption();
    }

    private void CmbShutdownDelay_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || !ShutdownRequested) return;
        LogShutdownOption();
    }

    private void LogShutdownOption()
    {
        if (!_running) return;
        AppendLog("[~] " + (ShutdownRequested
            ? string.Format(Strings.Shutdown_EnabledLog, ShutdownDelayMinutes)
            : Strings.Shutdown_DisabledLog));
    }

    // ---------------------------------------------------------------------
    //  Ochrona konwersji
    // ---------------------------------------------------------------------

    /// <summary>
    /// Start kolejki: komputer nie uśnie, a Windows nie uruchomi się ponownie
    /// (np. po aktualizacji) bez zgody użytkownika.
    /// </summary>
    private void BeginConversionProtection()
    {
        _keepAwake ??= KeepAwakeRequest.Start(Strings.Power_KeepAwakeReason);
        _shutdownBlocker?.Block(Strings.Power_BlockReason);
        AppendLog("[~] " + Strings.Power_ProtectionLog);
    }

    /// <summary>
    /// Koniec kolejki: zamykanie systemu znów dozwolone (także dla odliczania
    /// i dla użytkownika). Brak uśpienia trwa do <see cref="EndKeepAwake"/> -
    /// odliczanie do wyłączenia nie może stanąć przez uśpienie komputera.
    /// </summary>
    private void ReleaseShutdownBlock() => _shutdownBlocker?.Release();

    private void EndKeepAwake()
    {
        _keepAwake?.Dispose();
        _keepAwake = null;
    }

    // ---------------------------------------------------------------------
    //  Wyłączenie po kolejce
    // ---------------------------------------------------------------------

    /// <summary>
    /// Okno odliczania, a po nim wyłączenie komputera. Anulowanie odznacza
    /// opcję - użytkownik jest przy komputerze, a następna kolejka nie powinna
    /// wyłączyć go bez ponownego wyboru.
    /// </summary>
    private void RunShutdownCountdown(int succeeded, int failed, TimeSpan elapsed, string note)
    {
        int minutes = ShutdownDelayMinutes;
        AppendLog("[~] " + string.Format(Strings.Shutdown_CountdownLog, minutes));

        if (!ShutdownCountdownWindow.Run(TimeSpan.FromMinutes(minutes), succeeded, failed, elapsed, note))
        {
            AppendLog("[~] " + Strings.Shutdown_CancelledLog);
            ChkShutdown.IsChecked = false;
            return;
        }

        AppendLog("[~] " + Strings.Shutdown_NowLog);
        EndKeepAwake();
        int error = SystemShutdown.PowerOff();
        if (error != 0)
        {
            string reason = new Win32Exception(error).Message;
            AppendLog("[!] " + string.Format(Strings.Shutdown_Failed, reason));
            ShowMessage(string.Format(Strings.Shutdown_Failed, reason), icon: MessageBoxImage.Error);
        }
    }
}
