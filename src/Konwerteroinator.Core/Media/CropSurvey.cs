using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;

namespace Konwerteroinator.Core.Media;

/// <summary>
/// Jedno miejsce dokładnej analizy kadru: początek fragmentu w filmie, czas klatki do podglądu, pasy wykryte
/// w obrazie fragmentu (null = obrazu nie wykryto, np. całkiem ciemna scena) i ta klatka (JPEG; null = nie powstała).
/// </summary>
public sealed record CropSample(double Seconds, double FrameSeconds, int? Top, int? Bottom, string? FramePath)
{
    /// <summary>Czy kadr odcina w tym miejscu obraz - obraz sięga w pas, który kadr usuwa.</summary>
    public bool IsCutBy(CropSize crop, int frameHeight)
    {
        if (Top is not int top || Bottom is not int bottom || crop.Height <= 0 || crop.Height > frameHeight) return false;
        int cutTop = (frameHeight - crop.Height) / 2;   // kadr jest wyśrodkowany jak filtr crop ffmpeg
        int cutBottom = frameHeight - crop.Height - cutTop;
        return top < cutTop || bottom < cutBottom;
    }
}

/// <summary>Wynik dokładnej analizy: miejsca, proponowany kadr i czy kadr filmu zmienia się między scenami.</summary>
/// <param name="Bars">Najmniejszy pas (u góry albo u dołu) ze wszystkich miejsc; null = obrazu nie wykryto nigdzie.</param>
public sealed record CropSurveyResult(IReadOnlyList<CropSample> Samples, CropSize Crop, int? Bars, bool Varies)
{
    public int Detected => Samples.Count(s => s.Top is not null);
}

/// <summary>
/// Dokładna analiza kadru: <see cref="Points"/> miejsc z całego filmu, w każdym <see cref="SecondsPerPoint"/> s obrazu.
/// Szybka analiza (<see cref="CropDetector"/>) patrzy na jeden fragment - w filmie, w którym kadr zmienia się
/// między scenami (np. sceny IMAX na pełnym ekranie, reszta z pasami), zaproponowałaby kadr przycinający część scen.
/// Tu proponowany kadr odcina tylko najmniejsze pasy ze wszystkich miejsc: ciemna scena pokazuje pasy większe
/// niż prawdziwe, więc decyduje najjaśniejsza, a kadr nie przytnie obrazu w żadnym z miejsc.
/// </summary>
public static class CropSurvey
{
    public const int Points = 40;
    public const double SecondsPerPoint = 3;

    private static readonly Regex CropPattern = new(@"crop=(-?\d+):(-?\d+):(-?\d+):(-?\d+)");

    /// <summary>Analiza całego filmu; klatki trafiają do <paramref name="framesFolder"/> (JPEG).</summary>
    /// <param name="progress">Liczba przeanalizowanych miejsc.</param>
    public static async Task<CropSurveyResult> RunAsync(string ffmpegPath, string videoPath, double durationSeconds,
                                                        int width, int height, string framesFolder,
                                                        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(framesFolder);
        var samples = new List<CropSample>(Points);
        for (int i = 0; i < Points; i++)
        {
            double start = durationSeconds * (i + 0.5) / Points;
            samples.Add(await AnalysePointAsync(ffmpegPath, videoPath, durationSeconds, start, height,
                                                Path.Combine(framesFolder, $"{i:D2}.jpg"), ct).ConfigureAwait(false));
            progress?.Report(i + 1);
        }
        return Evaluate(samples, width, height);
    }

    /// <summary>
    /// Jedno miejsce. Dekodowanie od dokładnie podanego czasu (ffmpeg odrzuca klatki od poprzedniej klatki kluczowej),
    /// cropdetect bez resetu zbiera obszar obrazu z całego fragmentu, a z tego samego przejścia powstaje klatka -
    /// z połowy fragmentu, przy samym końcu filmu z połowy tego, co zostało.
    /// </summary>
    private static async Task<CropSample> AnalysePointAsync(string ffmpegPath, string videoPath, double duration, double start,
                                                            int height, string framePath, CancellationToken ct)
    {
        double frameAt = Math.Max(0, Math.Min(SecondsPerPoint / 2, (duration - start) / 2));
        string[] args =
        [
            "-hide_banner", "-nostats", "-y",
            "-ss", Seconds(start), "-i", videoPath,
            "-filter_complex", $"[0:v:0]split=2[a][b];[a]cropdetect={CropDetector.CropDetectParameters}[c];[b]select=gte(t\\,{Seconds(frameAt)})[d]",
            "-map", "[c]", "-t", Seconds(SecondsPerPoint), "-f", "null", "-",
            "-map", "[d]", "-frames:v", "1", "-q:v", "3", framePath,
        ];
        File.Delete(framePath);
        ProcessResult result = await ProcessRunner.CaptureAsync(ffmpegPath, args, ct, background: true).ConfigureAwait(false);

        // OSTATNIA linia: bez resetu cropdetect łączy obszar ze wszystkich klatek fragmentu
        Match? last = null;
        foreach (Match m in CropPattern.Matches(result.StdErr)) last = m;
        int? top = null, bottom = null;
        if (last is not null)
        {
            int h = int.Parse(last.Groups[2].Value, CultureInfo.InvariantCulture);
            int y = int.Parse(last.Groups[4].Value, CultureInfo.InvariantCulture);
            if (h > 0 && y >= 0)
            {
                top = y;
                bottom = Math.Max(0, height - y - h);
            }
        }
        return new CropSample(start, start + frameAt, top, bottom, File.Exists(framePath) ? framePath : null);
    }

    /// <summary>Proponowany kadr i zmienny kadr z wyników wszystkich miejsc.</summary>
    internal static CropSurveyResult Evaluate(IReadOnlyList<CropSample> samples, int width, int height)
    {
        var detected = samples.Where(s => s.Top is not null).ToList();
        if (detected.Count == 0) return new CropSurveyResult(samples, new CropSize(width, height), null, false);

        // Przycięcie jest wyśrodkowane, więc decyduje mniejszy z pasów; wysokość w górę do wielokrotności 4
        // (jak w szybkiej analizie) - zaokrąglenie zostawia odrobinę pasa, nigdy nie zabiera obrazu
        int bars = detected.Min(s => Math.Min(s.Top!.Value, s.Bottom!.Value));
        int cropHeight = Math.Min(height, (height - 2 * bars + 3) / 4 * 4);
        bool varies = Varies(detected.Select(s => s.Top!.Value + s.Bottom!.Value).ToList());
        return new CropSurveyResult(samples, new CropSize(width, bars > 0 ? cropHeight : height), bars, varies);
    }

    /// <summary>
    /// Czy pasy wyraźnie zmieniają się między miejscami: co najmniej dwa miejsca przy najmniejszych pasach
    /// i co najmniej dwa przy tych samych, wyraźnie większych. Ciemne sceny dają pasy przypadkowo większe -
    /// rzadko dwa razy te same.
    /// </summary>
    internal static bool Varies(IReadOnlyList<int> totalBars)
    {
        if (totalBars.Count < 4) return false;
        int smallest = totalBars.Min();
        if (totalBars.Count(b => b <= smallest + 8) < 2) return false;
        return totalBars.Any(b => b >= smallest + 16 && totalBars.Count(other => Math.Abs(other - b) <= 4) >= 2);
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
