using System.Text.RegularExpressions;
using Konwerteroinator.Core.Ffmpeg;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Tools;

/// <summary>Wynik testu NVENC. Reason to komunikat dla użytkownika, co zrobić.</summary>
public sealed record NvencCheckResult(bool IsSupported, string Reason, string RawError);

/// <summary>
/// Test obsługi NVENC przed startem kolejki.
/// <para>
/// Sam fakt posiadania karty NVIDIA nie wystarcza: pipeline używa klatek B
/// jako referencji (-bf 4 -b_ref_mode middle) i -multipass fullres, czyli
/// funkcji NVENC generacji Turing. Starsze karty odrzucają je błędem, a bez
/// tego testu wyszłoby to dopiero w kroku [4], po godzinach pracy kolejki.
/// Test koduje kilka klatek z DOKŁADNIE tymi parametrami i trwa ułamek sekundy.
/// </para>
/// </summary>
public static class NvencProbe
{
    /// <summary>Test z parametrami NVENC, jakich używa konwersja (tryb Jakość, preset p4).</summary>
    public static Task<NvencCheckResult> TestAsync(string ffmpegPath, CancellationToken ct = default) =>
        TestAsync(ffmpegPath,
                  EncoderParameters.BuildNvencArgs(ConversionMode.Quality, isHdr: false, cq: 28,
                                                   targetKbps: 0, maxrateKbps: 100_000, bufsizeKbps: 200_000,
                                                   preset: "p4"),
                  ct);

    /// <summary>Test z podanymi argumentami enkodera NVENC.</summary>
    public static async Task<NvencCheckResult> TestAsync(string ffmpegPath, IEnumerable<string> nvencArgs,
                                                         CancellationToken ct = default)
    {
        // 5 klatek z generatora obrazu testowego ffmpeg - bez żadnego pliku wejściowego
        string[] args =
        [
            "-hide_banner", "-nostats", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=s=320x240:r=25:d=1",
            .. nvencArgs,
            "-frames:v", "5", "-f", "null", "-",
        ];

        ProcessResult result;
        try
        {
            result = await ProcessRunner.CaptureAsync(ffmpegPath, args, ct).ConfigureAwait(false);
        }
        catch (ToolFailedException ex)
        {
            return new NvencCheckResult(false, ex.Message, "");
        }

        return result.ExitCode == 0
            ? new NvencCheckResult(true, "", result.StdErr)
            : new NvencCheckResult(false, ExplainFailure(result.StdErr), result.StdErr);
    }

    /// <summary>
    /// Najczęstsze przyczyny niepowodzenia - komunikat ma powiedzieć,
    /// CO zrobić, a nie tylko, że się nie udało.
    /// </summary>
    internal static string ExplainFailure(string stderr)
    {
        if (Matches(stderr, "B frames as references are not supported", "No capable devices found",
                    "doesn't support required NVENC features", "Provided device doesn.t support"))
        {
            return Strings.Nvenc_NoBFrames;
        }
        if (Matches(stderr, "10 ?bit encode not supported", "Main10"))
        {
            return Strings.Nvenc_No10Bit;
        }
        if (Matches(stderr, "Cannot load nvcuda", "no NVIDIA capable devices", "CUDA_ERROR_NO_DEVICE", "Cannot init CUDA"))
        {
            return Strings.Nvenc_NoDevice;
        }
        if (Matches(stderr, "minimum required Nvidia driver", "nvenc API version"))
        {
            return Strings.Nvenc_OldDriver;
        }
        if (Matches(stderr, "Unknown encoder", "Unrecognized option"))
        {
            return Strings.Nvenc_NoEncoder;
        }

        string tail = string.Join(" | ", ProcessRunner.LastLines(stderr, 3));
        return string.Format(Strings.Nvenc_Unknown, tail);
    }

    /// <summary>
    /// Wskazówki dla błędu transkodowania na GPU (krok [4]) - surowy
    /// komunikat ffmpeg niewiele mówi, a przyczyna jest zwykle jedna z kilku
    /// i ma prosty środek zaradczy. Pusta lista, gdy przyczyna nieznana.
    /// </summary>
    internal static IReadOnlyList<string> TranscodeFailureHints(string error)
    {
        if (Matches(error, "B frames as references are not supported", "No capable devices found",
                    "doesn't support required NVENC features"))
        {
            return [Strings.Hint_NoBFrames, Strings.Hint_NoBFramesFix];
        }
        if (Matches(error, "Cannot load nvcuda", "no NVIDIA capable devices", "Cannot init CUDA"))
        {
            return [Strings.Hint_NoDevice];
        }
        if (Matches(error, "minimum required Nvidia driver", "nvenc API version"))
        {
            return [Strings.Hint_OldDriver];
        }
        if (Matches(error, "Unknown encoder"))
        {
            return [Strings.Hint_NoEncoder];
        }
        if (Matches(error, "OutOfMemory", "out of memory"))
        {
            return [Strings.Hint_OutOfMemory];
        }
        return [];
    }

    private static bool Matches(string text, params string[] patterns) =>
        patterns.Any(p => Regex.IsMatch(text, p, RegexOptions.IgnoreCase));
}
