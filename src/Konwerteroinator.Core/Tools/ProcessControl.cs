using System.Diagnostics;

namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Sterowanie działającym narzędziem w tle (np. pomiarem rozmiarów ścieżek)
/// z zewnątrz, w trakcie jego pracy:
/// <list type="bullet">
///   <item>wstrzymanie i wznowienie - proces stoi z otwartym plikiem, a po
///   wznowieniu pracuje dalej od tego samego miejsca;</item>
///   <item>ustąpienie konwersji - bardzo niski priorytet dysku.</item>
/// </list>
/// Ustawienia można zmieniać przed startem procesu - zostaną zastosowane, gdy
/// proces ruszy. Proces podpięty pod sterowanie zamyka się razem z programem.
/// <para>
/// Okno woła metody ze swojego wątku, a proces jest podpinany w wątku w tle,
/// stąd blokada: <c>lock</c> działa jak std::lock_guard na std::mutex w C++
/// (wejście do bloku = zablokowanie, wyjście - także przez wyjątek - zwolnienie).
/// </para>
/// </summary>
public sealed class ProcessControl
{
    private readonly Lock _gate = new();
    private Process? _process;
    private bool _suspended;
    private bool _yielding;

    /// <summary>
    /// Ustąpienie pierwszeństwa w dostępie do dysku (np. w czasie konwersji):
    /// bardzo niski priorytet dysku - odczyty narzędzia czekają, aż dysk obsłuży
    /// konwersję. Priorytet procesora jest wtedy zwykły: pomiar rozmiarów prawie
    /// nie liczy (kopiuje dane), a z niższym priorytetem nie dostawałby procesora
    /// wcale, bo kodowanie zajmuje wszystkie rdzenie. false = zwykła praca w tle
    /// (procesor "poniżej normalnego", ustępuje oknu; dysk zwykły).
    /// </summary>
    public bool Yielding
    {
        get
        {
            lock (_gate) return _yielding;
        }
        set
        {
            lock (_gate)
            {
                if (_yielding == value) return;
                _yielding = value;
                if (_process is not null) ApplyPriority(_process);
            }
        }
    }

    /// <summary>Wstrzymuje proces (albo sprawi, że wystartuje wstrzymany).</summary>
    public void Suspend()
    {
        lock (_gate)
        {
            if (_suspended) return;
            _suspended = true;
            if (_process is not null) NativeProcess.Suspend(_process);
        }
    }

    /// <summary>Wznawia wstrzymany proces - pracuje dalej od miejsca, w którym stanął.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (!_suspended) return;
            _suspended = false;
            if (_process is not null) NativeProcess.Resume(_process);
        }
    }

    /// <summary>
    /// Podpina proces pod sterowanie i stosuje bieżące ustawienia. Zwrócony
    /// obiekt odpina proces przy Dispose - po nim metody sterowania nic nie robią.
    /// </summary>
    internal IDisposable Attach(Process process)
    {
        lock (_gate)
        {
            _process = process;
            NativeProcess.KillWithProgram(process);
            if (_yielding) ApplyPriority(process);
            if (_suspended) NativeProcess.Suspend(process);
        }
        return new Detacher(this);
    }

    private void Detach()
    {
        lock (_gate) _process = null;
    }

    private void ApplyPriority(Process process)
    {
        ProcessRunner.SetPriority(process, _yielding ? ProcessPriorityClass.Normal : ProcessPriorityClass.BelowNormal);
        NativeProcess.SetLowIoPriority(process, _yielding);
    }

    /// <summary>Odpięcie w bloku using - jak obiekt RAII w C++, którego destruktor sprząta.</summary>
    private sealed class Detacher(ProcessControl owner) : IDisposable
    {
        public void Dispose() => owner.Detach();
    }
}
