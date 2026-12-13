using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Funkcje Windows dla procesów narzędzi, których .NET nie udostępnia:
/// wstrzymanie i wznowienie całego procesu, priorytet operacji dyskowych
/// i zamknięcie procesu razem z programem. Wszystkie metody są "najlepszym
/// staraniem" - błąd systemu (proces już się zakończył, brak uprawnień)
/// jest pomijany, bo żadna z nich nie jest konieczna do poprawnego wyniku.
/// <para>
/// [DllImport] to odpowiednik deklaracji funkcji z biblioteki DLL w C/C++
/// (extern "C" + LoadLibrary): .NET sam ładuje bibliotekę i przekłada
/// argumenty na typy Windows. SafeProcessHandle to uchwyt procesu (HANDLE)
/// opakowany tak, żeby nie dało się go użyć po zamknięciu.
/// </para>
/// </summary>
internal static class NativeProcess
{
    // ----- Wstrzymanie i wznowienie -----
    //
    // NtSuspendProcess / NtResumeProcess wstrzymują wszystkie wątki procesu
    // naraz - to samo robi "Wstrzymaj proces" w Monitorze zasobów. Proces
    // zostaje w pamięci z otwartymi plikami, a po wznowieniu pracuje dalej
    // od tego samego miejsca.

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(SafeProcessHandle process);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(SafeProcessHandle process);

    public static void Suspend(Process process) => Call(process, h => NtSuspendProcess(h));

    public static void Resume(Process process) => Call(process, h => NtResumeProcess(h));

    // ----- Priorytet dysku -----
    //
    // Windows obsługuje operacje dyskowe według priorytetu wątku, który je
    // zlecił. Priorytet "bardzo niski" (ten sam, którego używają indeksowanie
    // i defragmentacja) oznacza, że odczyty procesu czekają, dopóki dysk
    // obsługuje odczyty o zwykłym priorytecie - np. konwersję.

    private const int ProcessIoPriority = 33;   // klasa informacji PROCESSINFOCLASS
    private const int IoPriorityVeryLow = 0;
    private const int IoPriorityNormal = 2;

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(SafeProcessHandle process, int informationClass,
                                                      ref int information, int informationLength);

    public static void SetLowIoPriority(Process process, bool low) => Call(process, h =>
    {
        int priority = low ? IoPriorityVeryLow : IoPriorityNormal;
        return NtSetInformationProcess(h, ProcessIoPriority, ref priority, sizeof(int));
    });

    // ----- Zamknięcie razem z programem -----
    //
    // Obiekt zadania (job object) z flagą KILL_ON_JOB_CLOSE: gdy program się
    // zakończy - także nagle (zatrzymanie debugowania, Menedżer zadań) - system
    // zamyka uchwyt zadania i zabija wszystkie przypisane do niego procesy.
    // Bez tego wstrzymany ffmpeg zostałby w pamięci na zawsze, trzymając
    // otwarty film (nie dałoby się go przenieść ani usunąć).

    private const int ExtendedLimitInformationClass = 9;   // JobObjectExtendedLimitInformation
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    /// <summary>Uchwyt zadania - zamykany przez CloseHandle, jak każdy uchwyt jądra.</summary>
    private sealed class SafeJobHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    // Układ pól jak w nagłówkach Windows (winnt.h) - kolejność i rozmiary muszą się zgadzać
    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeJobHandle CreateJobObjectW(IntPtr jobAttributes, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeJobHandle job, int informationClass,
                                                       ref JobObjectExtendedLimitInformation information, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeJobHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Jedno zadanie na cały program, tworzone przy pierwszym użyciu. Uchwyt
    /// nie jest nigdy zamykany w kodzie - zamyka go system przy końcu programu.
    /// Lazy&lt;T&gt; = leniwa inicjalizacja, bezpieczna przy wielu wątkach.
    /// </summary>
    private static readonly Lazy<SafeJobHandle?> KillOnCloseJob = new(CreateKillOnCloseJob);

    private static SafeJobHandle? CreateKillOnCloseJob()
    {
        SafeJobHandle job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        if (job.IsInvalid) return null;

        var limits = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose },
        };
        if (!SetInformationJobObject(job, ExtendedLimitInformationClass, ref limits,
                                     Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
        {
            job.Dispose();
            return null;
        }
        return job;
    }

    /// <summary>Proces zostanie zabity razem z programem, nawet przy nagłym zamknięciu.</summary>
    public static void KillWithProgram(Process process)
    {
        if (KillOnCloseJob.Value is not SafeJobHandle job) return;
        Call(process, h => AssignProcessToJobObject(job, h) ? 0 : -1);
    }

    // ----- Liczniki operacji dyskowych -----
    //
    // Windows liczy dla każdego procesu bajty przeczytane i zapisane przez
    // ReadFile/WriteFile (te same liczby co kolumny "Odczyt/Zapis we/wy"
    // w Menedżerze zadań). Z nich da się policzyć postęp narzędzia, które
    // samo go nie wypisuje.

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);

    /// <summary>Bajty przeczytane dotąd przez proces; null, gdy liczników nie da się odczytać.</summary>
    public static long? ReadBytes(Process process)
    {
        long? bytes = null;
        Call(process, h =>
        {
            if (!GetProcessIoCounters(h, out IoCounters counters)) return -1;
            bytes = (long)counters.ReadTransferCount;
            return 0;
        });
        return bytes;
    }

    // ----- Pomocnicze -----

    /// <summary>Wywołanie z uchwytem procesu; błędy (proces zakończony, brak uprawnień) są pomijane.</summary>
    private static void Call(Process process, Func<SafeProcessHandle, int> call)
    {
        try
        {
            call(process.SafeHandle);
        }
        catch (InvalidOperationException) { }   // proces nie wystartował albo uchwyt już zamknięty
        catch (Win32Exception) { }              // brak dostępu do procesu
        catch (EntryPointNotFoundException) { } // funkcja niedostępna w tej wersji Windows
    }
}
