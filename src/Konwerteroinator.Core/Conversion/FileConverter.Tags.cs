using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Conversion;

// Opis pliku wynikowego (FileTags): komentarz, tagi i data wydania dla zakładki Szczegóły
// w Windows. Tytuł przenosi sam mkvmerge - ze źródła albo z planu kontenera.
// Opis jest zapisywany w gotowym pliku przez mkvpropedit - bez przepisywania go od nowa, więc trwa sekundy.
internal sealed partial class FileConverter
{
    /// <summary>
    /// Uzupełnia metadane wyniku. Film jest już wtedy złożony i sprawdzony, więc kłopot z samym
    /// opisem kończy się ostrzeżeniem, a nie błędem konwersji.
    /// </summary>
    /// <param name="output">Plik wynikowy (jeszcze pod nazwą tymczasową).</param>
    private async Task WriteTagsAsync(VideoFile file, string output, ConversionSettings s)
    {
        if (!_tools.IsAvailable(Tool.MkvPropEdit))
        {
            Log(LogKind.Warning, string.Format(Strings.Log_TagsFailed, ToolSet.FileName(Tool.MkvPropEdit)));
            return;
        }

        await StepWithoutProgressAsync(Strings.Step_Tags, ConversionStage.SyncCheck, at: 98).ConfigureAwait(false);
        string tagsPath = Path.Combine(file.Directory, WorkFiles.OutputTags);
        try
        {
            string report = await MediaAnalysis.ReportAsync(_tools.PathOf(Tool.MediaInfo), output, _ct).ConfigureAwait(false);
            ContainerInfo result = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), output, _ct).ConfigureAwait(false);
            ProcessResult existing = await ProcessRunner.CaptureAsync(_tools.PathOf(Tool.Ffmpeg),
                FileTags.MetadataArguments(output), _ct).ConfigureAwait(false);

            List<string> args = ["--ui-language", "en", "--output-charset", "UTF-8", output];

            if (existing.ExitCode == 0 && FileTags.ParseMetadata(existing.StdOut) is { } current)
            {
                string sourceDate = await FileTags.ReadReleaseDateAsync(_tools.PathOf(Tool.Ffmpeg), file.Path, _ct).ConfigureAwait(false);
                List<KeyValuePair<string, string>> tags =
                    FileTags.Complete(current, report, DescribeEncoding(s), sourceDate, s.Container?.Year);
                await File.WriteAllTextAsync(tagsPath, FileTags.ToXml(tags), _ct).ConfigureAwait(false);
                args.AddRange(["--tags", $"global:{tagsPath}"]);
            }
            else
            {
                Log(LogKind.Warning, Strings.Log_TagsStructured);
            }
            args.AddRange(FileTags.TrackUidOptions(result));
            if (args.Count == 5) return;   // nic do zmiany

            ProcessResult edit = await ProcessRunner.CaptureAsync(_tools.PathOf(Tool.MkvPropEdit), args, _ct).ConfigureAwait(false);
            if (edit.ExitCode is not (0 or 1))   // 1 = ostrzeżenia
            {
                throw new ToolFailedException(string.Join(" | ", ProcessRunner.LastLines(edit.StdOut + "\n" + edit.StdErr, 3)), edit.ExitCode);
            }
            Log(LogKind.Info, Strings.Log_TagsDone);
        }
        catch (Exception ex) when (ex is ToolFailedException or InvalidDataException or IOException)
        {
            Log(LogKind.Warning, string.Format(Strings.Log_TagsFailed, ex.Message));
        }
        finally
        {
            DeleteQuietly(tagsPath);
        }

        // mkvpropedit zmienia gotowy plik w miejscu - na koniec upewniamy się, że dalej da się go otworzyć
        await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), output, _ct).ConfigureAwait(false);
    }

    /// <summary>Jak powstał obraz: "x265 slow, CRF 18", "NVENC p5, 4 GB/h", "bez kodowania".</summary>
    private static string DescribeEncoding(ConversionSettings s)
    {
        if (s.Mode == ConversionMode.Copy) return Strings.Tags_NoEncoding;

        // Nazwa presetu bez opisu z listy wyboru
        string encoder = $"{(s.UseGpu ? "NVENC" : "x265")} {s.PresetName}";
        return s.Mode == ConversionMode.Quality ? $"{encoder}, CRF {s.Crf}" : $"{encoder}, {s.SizeLimitGiBPerHour:0.##} GB/h";
    }
}
