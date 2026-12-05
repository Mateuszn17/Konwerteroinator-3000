using System.Diagnostics;

namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Obciążenie sprzętowego enkodera wideo karty NVIDIA (silnik "Video Encode").
/// <para>
/// Odczyt z "nvidia-smi dmon -s u", kolumna "enc" - to ta sama wartość,
/// którą pokazuje Menedżer zadań. Zwykłe "nvidia-smi --query-gpu" podaje
/// obciążenie rdzeni obliczeniowych (przy NVENC ok. 5-25%), a nie enkodera.
/// </para>
/// Wiersz z danymi przychodzi co sekundę. Uśpiona karta zamiast liczb
/// podaje "-" - wtedy odczyt wynosi 0.
/// </summary>
public sealed class GpuEncoderMonitor : IDisposable
{
    private readonly Process _process;
    private readonly Task _readLoop;
    private int _encoderPercent;

    /// <summary>Ostatni odczyt obciążenia enkodera, 0-100.</summary>
    public int EncoderPercent => Volatile.Read(ref _encoderPercent);

    private GpuEncoderMonitor(Process process)
    {
        _process = process;
        _ = process.StandardError.ReadToEndAsync();   // stderr opróżniany w tle
        _readLoop = Task.Run(ReadLoopAsync);
    }

    /// <summary>
    /// Uruchamia monitor; null, gdy nvidia-smi nie jest dostępne
    /// (brak karty lub sterownika NVIDIA). nvidia-smi instaluje się razem
    /// ze sterownikiem i jest wyszukiwane w ścieżce systemowej (PATH).
    /// </summary>
    public static GpuEncoderMonitor? TryStart(string nvidiaSmiPath = "nvidia-smi")
    {
        try
        {
            Process process = ProcessRunner.Start(ProcessRunner.CreateStartInfo(nvidiaSmiPath, ["dmon", "-s", "u"], null));
            return new GpuEncoderMonitor(process);
        }
        catch (ToolFailedException)
        {
            return null;
        }
    }

    private async Task ReadLoopAsync()
    {
        // Indeks kolumny "enc" czytany z nagłówka - układ kolumn różni się
        // między wersjami sterownika
        int encColumn = -1;

        string? line;
        while ((line = await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            string trimmed = line.Trim();

            if (trimmed.StartsWith('#'))
            {
                // Nagłówek: "# gpu   sm   mem   enc   dec ..."
                string[] header = trimmed.TrimStart('#').Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int idx = Array.IndexOf(header, "enc");
                if (idx >= 0) encColumn = idx;
            }
            else if (encColumn >= 0)
            {
                // Dane: "    0     5     1    45     0 ..." albo "    0     -     -     - ..."
                // "-" = brak odczytu, bo karta jest uśpiona (laptop z przełączaną
                // grafiką usypia ją zaraz po kodowaniu) - enkoder nic nie robi.
                // Bez zerowania wskaźnik zostawałby na ostatniej wartości, np. 97%.
                string[] values = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int enc = values.Length > encColumn && int.TryParse(values[encColumn], out int value) ? value : 0;
                Volatile.Write(ref _encoderPercent, enc);
            }
        }
    }

    public void Dispose()
    {
        ProcessRunner.KillTree(_process);
        try
        {
            _readLoop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException) { }   // pętla przerwana zamknięciem strumienia
        _process.Dispose();
    }
}
