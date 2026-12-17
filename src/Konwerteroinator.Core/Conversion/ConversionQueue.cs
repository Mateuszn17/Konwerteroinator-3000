using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Conversion;

/// <summary>Podsumowanie przebiegu kolejki.</summary>
public sealed record QueueSummary(int Total, int Processed, int Succeeded, int Failed, bool Stopped);

/// <summary>
/// Kolejka konwersji: wszystkie filmy gotowe do konwersji (z settings.txt,
/// bez FINAL_*.mkv) z folderu roboczego, po kolei.
/// </summary>
public static class ConversionQueue
{
    /// <summary>
    /// Przetwarza kolejkę do końca albo do zatrzymania.
    /// </summary>
    /// <param name="events">
    /// Kanał zdarzeń dla okna. Progress&lt;ConversionEvent&gt; utworzony
    /// w oknie sam przekaże je do wątku okna.
    /// </param>
    /// <param name="control">Pauza i zatrzymanie z okna.</param>
    public static async Task<QueueSummary> RunAsync(string rootDir, ToolSet tools,
                                                    IProgress<ConversionEvent> events,
                                                    ConversionControl control)
    {
        // Do kolejki trafiają tylko filmy z zapisanymi ustawieniami - nowe
        // (bez settings.txt) są pomijane, a w dzienniku pada ich liczba
        List<VideoFile> files = VideoLibrary.Scan(rootDir);
        List<VideoFile> queue = [.. files.Where(f => VideoLibrary.GetStatus(f) == VideoFileStatus.Ready)];
        int withoutSettings = files.Count(f => VideoLibrary.GetStatus(f) == VideoFileStatus.New);
        int total = queue.Count, processed = 0, succeeded = 0, failed = 0;

        events.Report(new QueueEvent(total, processed, succeeded, failed));
        events.Report(new LogEvent(LogKind.Head, string.Format(Strings.Log_QueueCount, total)));
        if (withoutSettings > 0)
        {
            events.Report(new LogEvent(LogKind.Info, string.Format(Strings.Log_SkippedNoSettings, withoutSettings)));
        }

        var converter = new FileConverter(tools, rootDir, events, control.HardStopToken);

        foreach (VideoFile file in queue)
        {
            if (control.IsStopRequested) break;

            // Przejście na kolejny plik następuje PRZED ewentualną pauzą.
            // Dzięki temu w pauzie widać stan faktyczny: poprzedni plik jest
            // ukończony, a bieżący czeka na starcie z zerowym postępem -
            // a nie poprzedni zamrożony na ostatnim kroku, co wyglądałoby
            // jak zawieszenie.
            events.Report(new FileEvent(file));
            events.Report(new StepEvent(0, Strings.Step_WaitingForStart));
            events.Report(new ProgressEvent(new ProcessProgress()));

            if (control.IsPauseRequested && !control.IsStopRequested)
            {
                events.Report(new PauseEvent(true));
                events.Report(new StepEvent(0, Strings.Step_Paused));
                await control.WaitWhilePausedAsync().ConfigureAwait(false);
                events.Report(new PauseEvent(false));
            }
            if (control.IsStopRequested) break;

            FileResult result = await converter.ConvertAsync(file).ConfigureAwait(false);

            processed++;
            if (result == FileResult.Succeeded) succeeded++;
            if (result == FileResult.Failed) failed++;
            events.Report(new QueueEvent(total, processed, succeeded, failed));

            if (result == FileResult.Cancelled) break;
        }

        events.Report(new StepEvent(0, Strings.Common_Finished));
        return new QueueSummary(total, processed, succeeded, failed, control.IsStopRequested);
    }

    /// <summary>
    /// Przełącza podane filmy z GPU na CPU (x265, preset 'slow') - gdy test
    /// NVENC przed startem wykaże, że karta nie obsłuży konwersji. Preset
    /// trzeba ustawić od nowa, bo indeks presetu NVENC (p7..p1) oznacza co
    /// innego niż ten sam indeks x265. Zwraca liczbę zmienionych plików.
    /// </summary>
    public static int SwitchToCpu(IEnumerable<VideoFile> files)
    {
        int switched = 0;
        foreach (VideoFile file in files)
        {
            ConversionSettings settings = SettingsFile.Load(file.SettingsPath);
            if (!settings.EncodesOnGpu) continue;

            SettingsFile.Save(file.SettingsPath,
                              settings with { UseGpu = false, PresetIndex = new ConversionSettings().PresetIndex });
            switched++;
        }
        return switched;
    }
}
