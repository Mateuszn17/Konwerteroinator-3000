using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Konwerteroinator.Ui;

/// <summary>
/// Blokada wylogowania, ponownego uruchomienia i wyłączenia Windows na czas
/// konwersji - np. restartu po aktualizacji albo instalatora, który chce
/// zamknąć programy. Dwie części, obie według zaleceń Microsoftu:
/// <list type="bullet">
///   <item>Windows przed zamknięciem sesji pyta każde okno komunikatem
///   WM_QUERYENDSESSION - odpowiedź FALSE (0) oznacza "nie teraz";</item>
///   <item>ShutdownBlockReasonCreate podaje powód, który Windows pokazuje na
///   ekranie "Te aplikacje uniemożliwiają ponowne uruchomienie" - użytkownik
///   widzi, że trwa konwersja, i sam decyduje, czy mimo to zamknąć system.</item>
/// </list>
/// Wymuszonego zamknięcia (np. <c>shutdown /f</c>, restart z terminem wymuszonym
/// zasadami grupy) żaden program nie zatrzyma - Windows wtedy nie pyta okien.
/// </summary>
internal sealed class ShutdownBlocker
{
    private const int WmQueryEndSession = 0x0011;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr hwnd);

    private readonly Window _window;
    private bool _active;

    /// <summary>
    /// Podpina obsługę komunikatów okna. Okno musi być widoczne i mieć pasek
    /// zadań - powód blokady Windows pokazuje przy oknie najwyższego poziomu.
    /// Wywołać w konstruktorze okna (podpięcie następuje w SourceInitialized).
    /// </summary>
    public ShutdownBlocker(Window window)
    {
        _window = window;
        window.SourceInitialized += (_, _) =>
        {
            // HwndSource = okno Win32 pod oknem WPF; AddHook to odpowiednik
            // podklasowania procedury okna (WndProc) w C/C++
            HwndSource.FromHwnd(Handle)?.AddHook(WndProc);
        };
    }

    private IntPtr Handle => new WindowInteropHelper(_window).Handle;

    /// <summary>Od teraz Windows nie zamknie sesji bez zgody użytkownika.</summary>
    public void Block(string reason)
    {
        _active = true;
        if (Handle != IntPtr.Zero) ShutdownBlockReasonCreate(Handle, reason);
    }

    public void Release()
    {
        if (!_active) return;
        _active = false;
        if (Handle != IntPtr.Zero) ShutdownBlockReasonDestroy(Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmQueryEndSession && _active)
        {
            // handled = true: WPF nie przekazuje już komunikatu dalej (np. do
            // Application.SessionEnding), a zwrócone 0 to odpowiedź "nie zamykaj"
            handled = true;
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }
}
