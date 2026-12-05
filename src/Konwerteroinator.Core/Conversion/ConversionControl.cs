namespace Konwerteroinator.Core.Conversion;

/// <summary>
/// Sterowanie pracującą kolejką z okna: pauza, wznowienie, zatrzymanie.
/// Metody można wołać z dowolnego wątku.
/// <para>
/// Pauza i zatrzymanie "po bieżącym pliku" działają na granicy plików -
/// przerwanie ffmpeg w połowie zostawiłoby niekompletny wynik. Natychmiastowe
/// zatrzymanie zabija bieżący proces i sprząta półprodukty kroku; ukończone
/// kroki zostają, więc konwersję można później wznowić.
/// </para>
/// </summary>
public sealed class ConversionControl : IDisposable
{
    private readonly object _lock = new();
    private readonly CancellationTokenSource _hardStop = new();
    private TaskCompletionSource _resumed = NewSignal();
    private bool _pauseRequested;
    private bool _stopRequested;

    public bool IsPauseRequested
    {
        get { lock (_lock) return _pauseRequested; }
    }

    public bool IsStopRequested
    {
        get { lock (_lock) return _stopRequested; }
    }

    /// <summary>Anulowany przy natychmiastowym zatrzymaniu - przekazywany do narzędzi.</summary>
    public CancellationToken HardStopToken => _hardStop.Token;

    /// <summary>Pauza po zakończeniu bieżącego pliku.</summary>
    public void RequestPause()
    {
        lock (_lock)
        {
            if (_pauseRequested) return;
            _pauseRequested = true;
            _resumed = NewSignal();
        }
    }

    public void Resume()
    {
        TaskCompletionSource signal;
        lock (_lock)
        {
            _pauseRequested = false;
            signal = _resumed;
        }
        signal.TrySetResult();
    }

    /// <summary>Zatrzymanie po zakończeniu bieżącego pliku.</summary>
    public void StopAfterCurrentFile()
    {
        lock (_lock) _stopRequested = true;
        Resume();
    }

    /// <summary>Natychmiastowe zatrzymanie: zabija bieżący proces.</summary>
    public void StopNow()
    {
        StopAfterCurrentFile();
        _hardStop.Cancel();
    }

    /// <summary>Czeka, aż pauza zostanie zdjęta albo kolejka zatrzymana.</summary>
    internal async Task WaitWhilePausedAsync()
    {
        while (true)
        {
            Task resumed;
            lock (_lock)
            {
                if (!_pauseRequested || _stopRequested) return;
                resumed = _resumed.Task;
            }
            await resumed.ConfigureAwait(false);
        }
    }

    // RunContinuationsAsynchronously: kod czekający na wznowienie nie rusza
    // w wątku, który kliknął "Wznów" (czyli w wątku okna)
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose() => _hardStop.Dispose();
}
