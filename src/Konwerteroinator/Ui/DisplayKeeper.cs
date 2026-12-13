using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace Konwerteroinator.Ui;

/// <summary>
/// "Zachowaj ekran aktywny": na czas konwersji ekran się nie wygasza, nie włącza się
/// wygaszacz ekranu, a więc i blokada, która za nim idzie. Dwa mechanizmy, bo każdy
/// obejmuje co innego:
/// <list type="bullet">
/// <item>prośba do Windows "ekran wymagany" (PowerRequestDisplayRequired, z opisem
/// widocznym w <c>powercfg /requests</c>) - jak przy odtwarzaniu filmu;</item>
/// <item>odrzucenie komunikatów okna WM_SYSCOMMAND SC_SCREENSAVE / SC_MONITORPOWER,
/// którymi Windows uruchamia wygaszacz i wyłącza monitor (dostaje je okno na pierwszym
/// planie - pomaga, gdy program jest otwarty na wierzchu).</item>
/// </list>
/// Działanie typu "najlepsze staranie": błąd systemu nie przeszkadza w konwersji.
/// Uśpienie komputera blokuje osobno <see cref="KeepAwakeRequest"/>.
/// </summary>
internal sealed class DisplayKeeper : IDisposable
{
    private const int PowerRequestDisplayRequired = 0;
    private const uint PowerRequestContextSimpleString = 0x1;

    private const int WmSysCommand = 0x0112;
    private const int ScScreenSave = 0xF140;
    private const int ScMonitorPower = 0xF170;

    /// <summary>REASON_CONTEXT z winbase.h (opis jak w <see cref="KeepAwakeRequest"/>).</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        public string SimpleReasonString;
        public IntPtr UnionPadding1;
        public IntPtr UnionPadding2;
    }

    private sealed class SafePowerRequestHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafePowerRequestHandle PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(SafePowerRequestHandle request, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(SafePowerRequestHandle request, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private readonly Window _window;
    private readonly string _reason;
    private SafePowerRequestHandle? _request;
    private HwndSource? _hook;

    public DisplayKeeper(Window window, string reason)
    {
        _window = window;
        _reason = reason;
    }

    public bool IsActive { get; private set; }

    /// <summary>Włącza albo wyłącza podtrzymanie ekranu; ponowne wywołanie z tym samym stanem nic nie robi.</summary>
    public void Set(bool active)
    {
        if (active == IsActive) return;
        IsActive = active;
        if (active) Start();
        else Stop();
    }

    private void Start()
    {
        try
        {
            var context = new ReasonContext { Flags = PowerRequestContextSimpleString, SimpleReasonString = _reason };
            SafePowerRequestHandle request = PowerCreateRequest(ref context);
            if (!request.IsInvalid && PowerSetRequest(request, PowerRequestDisplayRequired)) _request = request;
            else request.Dispose();
        }
        catch (EntryPointNotFoundException) { }   // Windows bez tej funkcji

        // HwndSource = okno Win32 pod oknem WPF; AddHook podpina własną procedurę okna (jak WndProc w C++)
        _hook = PresentationSource.FromVisual(_window) as HwndSource;
        _hook?.AddHook(WndProc);
    }

    private void Stop()
    {
        if (_request is not null)
        {
            PowerClearRequest(_request, PowerRequestDisplayRequired);
            _request.Dispose();
            _request = null;
        }
        _hook?.RemoveHook(WndProc);
        _hook = null;
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmSysCommand)
        {
            int command = (int)wParam.ToInt64() & 0xFFF0;   // dolne 4 bity są zarezerwowane przez system
            // SC_MONITORPOWER z lParam = -1 włącza monitor - to przepuszczamy
            bool blocked = command == ScScreenSave || (command == ScMonitorPower && lParam.ToInt64() != -1);
            if (blocked) handled = true;   // bez DefWindowProc = bez wygaszacza i wyłączenia monitora
        }
        return IntPtr.Zero;
    }

    public void Dispose() => Set(false);
}
