using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Konwerteroinator.Ui;

/// <summary>
/// Prośba do Windows, żeby komputer nie usnął z bezczynności - na czas
/// konwersji i odliczania do wyłączenia. Bez niej laptop zasypia po
/// kilkunastu minutach bez ruchu myszy, mimo że ffmpeg pracuje, a odliczanie
/// do wyłączenia stanęłoby w miejscu. Ekran może się wygasić i zablokować -
/// prośba dotyczy tylko uśpienia systemu.
/// <para>
/// Prośba z opisem (PowerCreateRequest) jest widoczna w <c>powercfg /requests</c>
/// jako "Konwersja wideo" - wiadomo, który program i dlaczego trzyma komputer.
/// Działa do <see cref="Dispose"/>, a przy nagłym końcu programu zamyka ją system
/// razem z uchwytem. Działanie typu "najlepsze staranie": błąd systemu nie
/// zatrzymuje konwersji, komputer może wtedy po prostu usnąć jak dawniej.
/// </para>
/// </summary>
internal sealed class KeepAwakeRequest : IDisposable
{
    private const uint PowerRequestContextVersion = 0;
    private const uint PowerRequestContextSimpleString = 0x1;

    /// <summary>POWER_REQUEST_TYPE: 0 = ekran, 1 = system (bez uśpienia), 2 = tryb away, 3 = wykonywanie.</summary>
    private const int PowerRequestSystemRequired = 1;

    /// <summary>
    /// REASON_CONTEXT z winbase.h. W C opis jest unią (prosty tekst albo opis
    /// z zasobów DLL); przy fladze SIMPLE_STRING Windows czyta tylko wskaźnik
    /// na tekst. Dwa pola zapasowe dopełniają strukturę do rozmiaru unii (24 bajty
    /// w 64 bitach) - funkcja dostaje pamięć o rozmiarze takim jak w nagłówku.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        public string SimpleReasonString;
        public IntPtr UnionPadding1;
        public IntPtr UnionPadding2;
    }

    /// <summary>Uchwyt prośby - zamykany przez CloseHandle, jak każdy uchwyt jądra.</summary>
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

    private SafePowerRequestHandle? _request;

    private KeepAwakeRequest(SafePowerRequestHandle? request) => _request = request;

    /// <param name="reason">Opis widoczny w <c>powercfg /requests</c>.</param>
    public static KeepAwakeRequest Start(string reason)
    {
        try
        {
            var context = new ReasonContext
            {
                Version = PowerRequestContextVersion,
                Flags = PowerRequestContextSimpleString,
                SimpleReasonString = reason,
            };
            SafePowerRequestHandle request = PowerCreateRequest(ref context);
            if (request.IsInvalid || !PowerSetRequest(request, PowerRequestSystemRequired))
            {
                request.Dispose();
                return new KeepAwakeRequest(null);
            }
            return new KeepAwakeRequest(request);
        }
        catch (EntryPointNotFoundException)
        {
            return new KeepAwakeRequest(null);   // Windows bez tej funkcji (starszy niż 7)
        }
    }

    public void Dispose()
    {
        if (_request is null) return;
        PowerClearRequest(_request, PowerRequestSystemRequired);
        _request.Dispose();
        _request = null;
    }
}
