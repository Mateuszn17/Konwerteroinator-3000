using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Tools;

/// <summary>Wynik programu uruchomionego "do końca": kod wyjścia i całe wyjście tekstowe.</summary>
public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

/// <summary>Program zewnętrzny nie dał się uruchomić albo zakończył się błędem.</summary>
public sealed class ToolFailedException : Exception
{
    /// <summary>Kod wyjścia; null, gdy programu nie udało się nawet uruchomić.</summary>
    public int? ExitCode { get; }

    /// <summary>Wyjście błędów programu (stderr) - przydatne do diagnozy.</summary>
    public string StdErr { get; }

    public ToolFailedException(string message, int? exitCode = null, string stdErr = "", Exception? inner = null)
        : base(message, inner)
    {
        ExitCode = exitCode;
        StdErr = stdErr;
    }
}

/// <summary>
/// Wspólne elementy uruchamiania programów zewnętrznych: start bez okna
/// konsoli, odczyt wyjścia, zatrzymanie na żądanie (CancellationToken).
/// <para>
/// ConfigureAwait(false) przy każdym await w tym projekcie: po zakończeniu
/// oczekiwania kod biblioteki nie musi wracać na wątek okna - działa dalej
/// w tle, a okno nie zamarza nawet przy intensywnym czytaniu wyjścia.
/// Wyniki do okna trafiają wyłącznie przez IProgress.
/// </para>
/// </summary>
public static class ProcessRunner
{
    // Bez BOM - programy go nie wysyłają, a z nim pierwszy znak byłby śmieciem
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Uruchamia program, czeka na jego zakończenie i zwraca całe wyjście.
    /// Dla krótkich wywołań: MediaInfo, ffmpeg -i (czas trwania), test NVENC.
    /// </summary>
    /// <param name="ct">
    /// Token anulowania. Anulowanie zabija proces i kończy metodę wyjątkiem
    /// OperationCanceledException.
    /// </param>
    /// <param name="background">Praca na życzenie okna (podgląd) - niższy priorytet, patrz <see cref="LowerPriority"/>.</param>
    public static async Task<ProcessResult> CaptureAsync(string exePath, IEnumerable<string> args,
                                                         CancellationToken ct = default,
                                                         string? workingDirectory = null,
                                                         bool background = false)
    {
        using Process process = await StartAsync(CreateStartInfo(exePath, args, workingDirectory), ct).ConfigureAwait(false);
        if (background) LowerPriority(process);
        using CancellationTokenRegistration onCancel = ct.Register(() => KillTree(process));

        // Oba strumienie czytane równolegle. Gdyby czytać je po kolei, program
        // piszący dużo na drugi strumień zapełniłby bufor (ok. 4 KB w Windows)
        // i zawiesił się w oczekiwaniu, aż ktoś go odczyta.
        Task<string> stdOut = process.StandardOutput.ReadToEndAsync();
        Task<string> stdErr = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var result = new ProcessResult(process.ExitCode,
                                       await stdOut.ConfigureAwait(false),
                                       await stdErr.ConfigureAwait(false));

        ct.ThrowIfCancellationRequested();
        return result;
    }

    internal static ProcessStartInfo CreateStartInfo(string exePath, IEnumerable<string> args, string? workingDirectory)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,            // bez migającego okna konsoli
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };

        // ArgumentList sam otacza argumenty cudzysłowami i zabezpiecza znaki
        // specjalne - ścieżki ze spacjami, nawiasami kwadratowymi czy polskimi
        // literami trafiają do programu dokładnie w takiej postaci.
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        if (!string.IsNullOrEmpty(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }
        return psi;
    }

    /// <summary>
    /// Start procesu w puli wątków. Metody async wykonują się synchronicznie
    /// aż do pierwszego await - bez tego tworzenie procesu (z antywirusem
    /// sprawdzającym 130 MB ffmpeg.exe potrafi trwać długo) odbywałoby się
    /// w wątku okna, gdy okno wywołuje np. analizę pliku, i okno by się zacinało.
    /// </summary>
    internal static Task<Process> StartAsync(ProcessStartInfo psi, CancellationToken ct) =>
        Task.Run(() => Start(psi), ct);

    internal static Process Start(ProcessStartInfo psi)
    {
        try
        {
            return Process.Start(psi)
                ?? throw new ToolFailedException(string.Format(Strings.Error_ProcessStartFailed, Path.GetFileName(psi.FileName)));
        }
        catch (Win32Exception ex)
        {
            // Najczęściej: brak pliku albo blokada przez antywirusa.
            // Sam opis błędu systemu (np. "Nie można odnaleźć określonego pliku"),
            // bez długiej angielskiej formułki, którą dokleja .NET.
            string reason = new Win32Exception(ex.NativeErrorCode).Message;
            throw new ToolFailedException(string.Format(Strings.Error_ProcessStartFailedReason, Path.GetFileName(psi.FileName), reason),
                                          inner: ex);
        }
    }

    /// <summary>
    /// Priorytet "poniżej normalnego" dla narzędzi uruchamianych w tle na potrzeby
    /// okna (klatka podglądu, wykrywanie pasów, pomiar rozmiarów). ffmpeg dekodujący
    /// 4K zajmuje wszystkie rdzenie - z normalnym priorytetem wątek okna nie
    /// dostawał czasu procesora i okno zacinało się na pół sekundy. Narzędzie
    /// i tak dostaje cały wolny procesor, tylko ustępuje oknu. Nie rzuca wyjątków.
    /// </summary>
    internal static void LowerPriority(Process process) => SetPriority(process, ProcessPriorityClass.BelowNormal);

    /// <summary>Priorytet procesora dla procesu narzędzia. Nie rzuca wyjątków.</summary>
    internal static void SetPriority(Process process, ProcessPriorityClass priority)
    {
        try
        {
            process.PriorityClass = priority;
        }
        catch (InvalidOperationException) { }   // proces już się zakończył
        catch (Win32Exception) { }              // brak uprawnień
    }

    /// <summary>Zabija proces razem z jego procesami potomnymi. Nie rzuca wyjątków.</summary>
    internal static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }   // proces już się zakończył
        catch (Win32Exception) { }              // brak uprawnień / proces w trakcie zamykania
    }

    /// <summary>Ostatnie niepuste linie tekstu - do krótkich komunikatów błędów.</summary>
    internal static List<string> LastLines(string text, int count) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .TakeLast(count)
            .ToList();
}
