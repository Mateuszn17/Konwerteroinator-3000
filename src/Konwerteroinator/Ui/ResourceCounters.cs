using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Konwerteroinator.Ui;

/// <summary>
/// Obciążenie procesora i dysku z liczników wydajności Windows - tych
/// samych, z których korzysta Monitor wydajności.
/// <para>
/// Licznik może być niedostępny (wyłączone liczniki, brak uprawnień) -
/// wtedy wskaźnik pokazuje po prostu 0, a konwersja działa dalej.
/// </para>
/// </summary>
internal sealed class ResourceCounters : IDisposable
{
    private readonly PerformanceCounter? _cpu;
    private PerformanceCounter? _disk;

    private ResourceCounters(PerformanceCounter? cpu) => _cpu = cpu;

    /// <summary>
    /// Tworzy licznik procesora. Pierwsze otwarcie liczników potrafi trwać
    /// sekundę, dlatego okno woła to w tle.
    /// </summary>
    public static ResourceCounters Create() => new(TryCreate("Processor", "% Processor Time", "_Total"));

    /// <summary>Przełącza licznik dysku na dysk, na którym leży podany folder.</summary>
    public void UseDiskOf(string folder)
    {
        _disk?.Dispose();
        _disk = null;

        string root = Path.GetPathRoot(Path.GetFullPath(folder)) ?? "";
        if (root.Length >= 2 && root[1] == ':')
        {
            _disk = TryCreate("LogicalDisk", "% Disk Time", root[..2].ToUpperInvariant());
        }
    }

    /// <summary>Obciążenie procesora 0-100 od poprzedniego odczytu.</summary>
    public int CpuPercent() => Sample(_cpu);

    /// <summary>Obciążenie dysku 0-100 od poprzedniego odczytu.</summary>
    public int DiskPercent() => Sample(_disk);

    private static PerformanceCounter? TryCreate(string category, string counter, string instance)
    {
        try
        {
            var pc = new PerformanceCounter(category, counter, instance, readOnly: true);
            pc.NextValue();   // pierwszy odczyt zawsze daje 0 - rozgrzewka
            return pc;
        }
        catch (Exception ex) when (IsCounterFailure(ex))
        {
            return null;
        }
    }

    private static int Sample(PerformanceCounter? pc)
    {
        if (pc is null) return 0;
        try
        {
            return Math.Clamp((int)Math.Round(pc.NextValue()), 0, 100);
        }
        catch (Exception ex) when (IsCounterFailure(ex))
        {
            return 0;
        }
    }

    private static bool IsCounterFailure(Exception ex) =>
        ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException or PlatformNotSupportedException;

    public void Dispose()
    {
        _cpu?.Dispose();
        _disk?.Dispose();
    }
}
