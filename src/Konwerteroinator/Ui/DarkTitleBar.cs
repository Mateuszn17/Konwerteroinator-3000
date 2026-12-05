using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Konwerteroinator.Ui;

/// <summary>
/// Ciemny systemowy pasek tytułu. Pasek rysuje Windows (DWM), nie WPF, więc
/// motyw programu go nie obejmuje - domyślnie jest jasny. Atrybuty okna DWM:
/// <list type="bullet">
///   <item>tryb ciemny (Windows 10 20H1+ i 11; starsze wersje 10 - wcześniejszy numer atrybutu);</item>
///   <item>czarne tło, jasny tekst i ciemna ramka - tylko Windows 11, starszy
///   Windows ignoruje te atrybuty i zostaje przy zwykłym ciemnym pasku.</item>
/// </list>
/// Ustawiane w SourceInitialized - okno ma już uchwyt (HWND), ale nie jest
/// jeszcze widoczne, więc jasny pasek nie mignie przy otwarciu.
/// </summary>
internal static class DarkTitleBar
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    // Kolory w formacie COLORREF Windows: 0x00BBGGRR (odwrotnie niż #RRGGBB)
    private const int CaptionColor = 0x00000000;   // #000000 - czerń jak tło okna
    private const int TextColor = 0x00EAEAEA;      // #EAEAEA - jasny tekst motywu
    private const int BorderColor = 0x002A2A2A;    // #2A2A2A - ramki kart

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Włącza ciemny pasek tytułu dla okna (wywołać w konstruktorze, przed pokazaniem).</summary>
    public static void Apply(Window window) => window.SourceInitialized += (_, _) =>
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;

        // DwmSetWindowAttribute zwraca 0 przy powodzeniu (HRESULT S_OK)
        if (Set(hwnd, DwmwaUseImmersiveDarkMode, 1) != 0) Set(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, 1);
        Set(hwnd, DwmwaCaptionColor, CaptionColor);
        Set(hwnd, DwmwaTextColor, TextColor);
        Set(hwnd, DwmwaBorderColor, BorderColor);
    };

    private static int Set(IntPtr hwnd, int attribute, int value)
    {
        try
        {
            return DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        }
        catch (DllNotFoundException)
        {
            return -1;   // brak DWM - zostaje pasek systemowy
        }
    }
}
