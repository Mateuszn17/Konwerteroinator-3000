using System.IO;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Tools;

namespace Konwerteroinator;

/// <summary>Stan pomiaru rozmiarów pliku w kolejce analiz.</summary>
public enum SizeMeasureState
{
    /// <summary>Czeka na swoją kolej.</summary>
    Waiting,

    /// <summary>ffmpeg właśnie czyta plik.</summary>
    Running,

    /// <summary>Inny plik dostał priorytet - proces stoi i wznowi się od tego samego miejsca.</summary>
    Suspended,
}

/// <summary>
/// Kolejka pomiarów rozmiarów ścieżek (<see cref="StreamSizeMeter"/>) w tle.
/// Pomiar czyta cały plik, więc trwa od sekund do minut - nie blokuje okna:
/// można w tym czasie przejść na inny plik, zapisać ustawienia i uruchomić
/// konwersję. Zasady:
/// <list type="bullet">
///   <item>pliki są mierzone po kolei, jeden naraz (w kolejności dodania);</item>
///   <item>priorytet dla pliku wstrzymuje bieżący pomiar i stawia wstrzymany plik
///   zaraz za wybranym - po jego końcu pomiar wraca do przerwanego pliku
///   i kontynuuje od miejsca, w którym stanął;</item>
///   <item>w czasie konwersji pomiar ustępuje jej w dostępie do dysku;</item>
///   <item>przeniesienie pliku (zapis ustawień) wymaga zamknięcia go przez ffmpeg -
///   pomiar tego pliku zaczyna się wtedy od nowa, już w nowym miejscu.</item>
/// </list>
/// Wszystkie metody działają w wątku okna (także dalsze części metod async po
/// await), więc lista zadań nie potrzebuje blokad.
/// </summary>
public sealed class ContainerSizeQueue(string ffmpegPath)
{
    /// <summary>Pomiar jednego pliku.</summary>
    private sealed class Job(FileItem item)
    {
        public FileItem Item { get; } = item;
        public SizeMeasureState State { get; set; } = SizeMeasureState.Waiting;
        public double Percent { get; set; }

        /// <summary>Przerwanie pomiaru (zabija ffmpeg); null, gdy pomiar nie trwa.</summary>
        public CancellationTokenSource? Cts { get; set; }

        /// <summary>Wstrzymanie i priorytet procesu; null, gdy pomiar nie trwa.</summary>
        public ProcessControl? Control { get; set; }

        /// <summary>Trwający pomiar - czeka na niego przeniesienie pliku.</summary>
        public Task? Run { get; set; }
    }

    /// <summary>Kolejność pomiarów: pierwsze zadanie, które nie trwa, rusza jako następne.</summary>
    private readonly List<Job> _jobs = [];

    /// <summary>Liczba trwających przeniesień plików - w ich trakcie nic nowego nie rusza.</summary>
    private int _holds;

    private bool _yieldToConversion;

    /// <summary>Zmiana w kolejce: start, postęp, wstrzymanie, koniec pomiaru któregoś pliku.</summary>
    public event Action? Changed;

    // ---------------------------------------------------------------------
    //  Stan do pokazania w oknie
    // ---------------------------------------------------------------------

    /// <summary>Plik jest w kolejce (czeka, jest mierzony albo wstrzymany).</summary>
    public bool Contains(FileItem item) => Find(item) is not null;

    /// <summary>Stan pomiaru pliku; null = plik nie jest w kolejce.</summary>
    public SizeMeasureState? StateOf(FileItem item) => Find(item)?.State;

    /// <summary>Postęp pomiaru pliku (także wstrzymanego), 0-100.</summary>
    public double PercentOf(FileItem item) => Find(item)?.Percent ?? 0;

    /// <summary>Plik mierzony w tej chwili; null = żaden.</summary>
    public FileItem? Current => RunningJob()?.Item;

    /// <summary>Liczba plików w kolejce przed wskazanym, nie licząc mierzonego teraz.</summary>
    public int WaitingAhead(FileItem item)
    {
        int index = _jobs.FindIndex(j => j.Item == item);
        return index < 0 ? 0 : _jobs.Take(index).Count(j => j.State != SizeMeasureState.Running);
    }

    /// <summary>
    /// W czasie konwersji pomiary ustępują jej: bardzo niski priorytet
    /// dysku, żeby odczyt całego pliku nie spowalniał kodowania.
    /// </summary>
    public bool YieldToConversion
    {
        get => _yieldToConversion;
        set
        {
            _yieldToConversion = value;
            foreach (Job job in _jobs)
            {
                if (job.Control is not null) job.Control.Yielding = value;
            }
            Changed?.Invoke();
        }
    }

    // ---------------------------------------------------------------------
    //  Zmiany kolejki
    // ---------------------------------------------------------------------

    /// <summary>Dodaje plik na koniec kolejki (plik już obecny zostaje na swoim miejscu).</summary>
    public void Enqueue(FileItem item)
    {
        if (Contains(item)) return;
        _jobs.Add(new Job(item));
        item.ContainerEditor?.SetMeasuring(true);
        Pump();
        Changed?.Invoke();
    }

    /// <summary>
    /// Pomiar pliku rusza od razu. Bieżący pomiar zostaje wstrzymany i staje
    /// zaraz za wybranym plikiem - wróci do niego, gdy wybrany się skończy.
    /// </summary>
    public void Prioritize(FileItem item)
    {
        if (Find(item) is not Job job || job.State == SizeMeasureState.Running) return;

        _jobs.Remove(job);
        _jobs.Insert(0, job);

        if (RunningJob() is Job running)
        {
            running.Control?.Suspend();
            running.State = SizeMeasureState.Suspended;
            _jobs.Remove(running);
            _jobs.Insert(1, running);
        }
        Pump();
        Changed?.Invoke();
    }

    /// <summary>Usuwa plik z kolejki; trwający albo wstrzymany pomiar jest przerywany.</summary>
    public void Cancel(FileItem item)
    {
        if (Find(item) is not Job job) return;

        _jobs.Remove(job);
        job.Cts?.Cancel();   // zabija ffmpeg - także wstrzymany
        item.ContainerEditor?.SetMeasuring(false);
        Pump();
        Changed?.Invoke();
    }

    /// <summary>Usuwa z kolejki pliki, których nie ma już na liście (nowy skan, inny folder).</summary>
    public void RemoveMissing(IEnumerable<FileItem> current)
    {
        var keep = new HashSet<FileItem>(current);
        foreach (Job job in _jobs.Where(j => !keep.Contains(j.Item)).ToList()) Cancel(job.Item);
    }

    /// <summary>Zamknięcie programu: wszystkie pomiary przerwane, procesy zabite.</summary>
    public void CancelAll()
    {
        List<Job> jobs = [.. _jobs];
        _jobs.Clear();
        foreach (Job job in jobs) job.Cts?.Cancel();
    }

    // ---------------------------------------------------------------------
    //  Przeniesienie pliku
    // ---------------------------------------------------------------------

    /// <summary>
    /// Przygotowanie do przeniesienia pliku: ffmpeg trzyma mierzony (także
    /// wstrzymany) plik otwarty, a Windows nie przeniesie otwartego pliku.
    /// Pomiar tego pliku jest przerywany i wraca do kolejki na to samo miejsce,
    /// a do <see cref="Release"/> żaden pomiar nie rusza. Każde wywołanie
    /// musi mieć swoje Release (najlepiej w bloku finally).
    /// </summary>
    public async Task HoldAsync(FileItem item)
    {
        _holds++;
        if (Find(item) is Job { Run: Task run, State: not SizeMeasureState.Waiting } job)
        {
            job.Cts?.Cancel();
            await run;   // RunAsync nie rzuca wyjątków - po nim plik jest już zamknięty
        }
    }

    /// <summary>Koniec przeniesienia - kolejka rusza dalej (plik zaczyna pomiar od nowa, w nowym miejscu).</summary>
    public void Release()
    {
        _holds--;
        Pump();
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------------
    //  Praca kolejki
    // ---------------------------------------------------------------------

    private Job? Find(FileItem item) => _jobs.FirstOrDefault(j => j.Item == item);

    private Job? RunningJob() => _jobs.FirstOrDefault(j => j.State == SizeMeasureState.Running);

    /// <summary>Gdy nic nie jest mierzone - wznawia albo uruchamia pierwszy plik w kolejce.</summary>
    private void Pump()
    {
        if (_holds > 0 || RunningJob() is not null || _jobs.Count == 0) return;

        Job next = _jobs[0];
        next.State = SizeMeasureState.Running;
        if (next.Control is ProcessControl control)
        {
            control.Yielding = _yieldToConversion;   // konwersja mogła ruszyć albo skończyć się w czasie wstrzymania
            control.Resume();
        }
        else
        {
            next.Run = RunAsync(next);
        }
    }

    /// <summary>
    /// Pomiar jednego pliku. Wyjątki są obsługiwane tutaj - kolejka musi ruszyć
    /// dalej bez względu na wynik, a <see cref="HoldAsync"/> czeka na tę metodę.
    /// </summary>
    private async Task RunAsync(Job job)
    {
        FileItem item = job.Item;
        using var cts = new CancellationTokenSource();
        var control = new ProcessControl { Yielding = _yieldToConversion };
        job.Cts = cts;
        job.Control = control;
        job.Percent = 0;

        // Progress<T> utworzony w wątku okna przekazuje postęp z powrotem do okna
        var progress = new Progress<ProcessProgress>(p =>
        {
            if (job.Cts != cts) return;   // spóźniony raport po końcu pomiaru
            job.Percent = p.Percent;
            Changed?.Invoke();
        });

        try
        {
            if (item.Container is not ContainerInfo info) throw new InvalidDataException();   // plik bez odczytanego kontenera nie trafia do kolejki

            double duration = item.Analysis?.DurationSeconds ?? info.DurationSeconds ?? 0;
            ContainerInfo measured = await StreamSizeMeter.MeasureAsync(ffmpegPath, item.File.Path, info, duration,
                                                                        progress, cts.Token, control);
            item.Container = measured;
            item.ContainerSizesMeasured = true;
            item.ContainerEditor?.ApplyMeasuredSizes(measured);   // edytor z chwili końca - mógł powstać w trakcie
            _jobs.Remove(job);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Przerwanie przez użytkownika - zadanie jest już usunięte z kolejki.
            // Przeniesienie pliku - zadanie zostaje i zacznie pomiar od nowa.
            job.State = SizeMeasureState.Waiting;
            job.Percent = 0;
        }
        catch (Exception ex) when (ex is ToolFailedException or IOException or InvalidDataException)
        {
            item.ContainerMeasureError = ex.Message;
            item.ContainerEditor?.SetMeasuring(false);
            _jobs.Remove(job);
        }
        finally
        {
            job.Cts = null;
            job.Control = null;
            job.Run = null;
        }

        Pump();
        Changed?.Invoke();
    }
}
