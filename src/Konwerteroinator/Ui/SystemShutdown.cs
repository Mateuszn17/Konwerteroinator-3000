using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Konwerteroinator.Ui;

/// <summary>
/// Wyłączenie komputera po zakończeniu kolejki - tak jak <c>shutdown /s /f</c>,
/// także gdy sesja jest zablokowana (wygaszacz z wymaganym logowaniem):
/// <list type="bullet">
///   <item>pełne wyłączenie zasilania (bez hibernacji szybkiego uruchamiania);</item>
///   <item>wymuszone zamknięcie programów - zablokowanej sesji nikt nie zapyta
///   o niezapisaną pracę, więc bez wymuszenia jeden program z otwartym
///   dokumentem zatrzymałby wyłączanie na zawsze (okno odliczania o tym ostrzega);</item>
///   <item>oczekujące aktualizacje Windows instalują się przy wyłączaniu
///   ("Zaktualizuj i zamknij system").</item>
/// </list>
/// </summary>
internal static class SystemShutdown
{
    // Flagi InitiateShutdown (winreg.h)
    private const uint ShutdownForceOthers = 0x01;     // inne zalogowane sesje też są zamykane
    private const uint ShutdownForceSelf = 0x02;       // bieżąca sesja bez pytania programów
    private const uint ShutdownPowerOff = 0x08;
    private const uint ShutdownInstallUpdates = 0x40;

    // Powód w dzienniku zdarzeń Windows (reason.h): planowane, aplikacja, konserwacja
    private const uint ReasonFlagPlanned = 0x80000000;
    private const uint ReasonMajorApplication = 0x00040000;
    private const uint ReasonMinorMaintenance = 0x00000001;

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;

    /// <summary>
    /// TOKEN_PRIVILEGES z jednym uprawnieniem. LUID to 64-bitowy identyfikator
    /// uprawnienia; Pack = 4, bo w nagłówku Windows LUID ma wyrównanie 4, nie 8.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint InitiateShutdownW(string? machineName, string? message, uint gracePeriod,
                                                 uint shutdownFlags, uint reason);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? systemName, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll,
                                                     ref TokenPrivileges newState, int bufferLength,
                                                     IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>Zleca wyłączenie komputera. Zwraca kod błędu Windows (0 = wyłączanie ruszyło).</summary>
    public static int PowerOff()
    {
        // Uprawnienie do wyłączania ma każdy użytkownik komputera stacjonarnego,
        // ale jest domyślnie nieaktywne - program musi je włączyć dla siebie
        EnableShutdownPrivilege();

        return (int)InitiateShutdownW(null, null, gracePeriod: 0,
            ShutdownPowerOff | ShutdownForceOthers | ShutdownForceSelf | ShutdownInstallUpdates,
            ReasonFlagPlanned | ReasonMajorApplication | ReasonMinorMaintenance);
    }

    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out SafeAccessTokenHandle token))
        {
            return;   // InitiateShutdown sam zwróci wtedy błąd braku uprawnień
        }
        using (token)
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out long luid)) return;

            var privileges = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = SePrivilegeEnabled };
            AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
