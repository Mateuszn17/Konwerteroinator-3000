using System.Text.RegularExpressions;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Media;

/// <summary>Wynik wykrywania letterboxa: przycięcie i opis dla użytkownika.</summary>
public sealed record CropDetection(CropSize Crop, string Message);

/// <summary>
/// Wykrywanie czarnych pasów (letterbox) filtrem cropdetect ffmpeg oraz
/// wyodrębnianie klatki do podglądu kadru.
/// </summary>
public static class CropDetector
{
    /// <summary>
    /// Długość analizowanego fragmentu, liczona od czasu klatki podglądu. Szybka analiza - jeden fragment;
    /// filmy, w których kadr zmienia się między scenami, wykrywa dokładna (<see cref="CropSurvey"/>).
    /// </summary>
    public const int AnalyseDurationSeconds = 10;

    /// <summary>
    /// Parametry cropdetect - limit:round:reset. Próg czerni jako ułamek
    /// (0-1) ffmpeg skaluje do głębi bitowej: 0.094 to ok. 24 z 255 dla 8 bit
    /// i 96 z 1023 dla 10 bit (pasy w kompresji bywają lekko szare). Próg
    /// bezwzględny 96 w 8 bit uznawałby za czerń nawet ciemne sceny.
    /// 4 = zaokrąglenie wymiarów do wielokrotności 4, 0 = bez resetu (wynik się akumuluje).
    /// </summary>
    public const string CropDetectParameters = "0.094:4:0";

    /// <summary>
    /// Domyślny czas klatki podglądu i analizy kadru (hh:mm:ss): środek filmu.
    /// Jest z dala od czołówki i napisów końcowych, a przy krótkim pliku
    /// zawsze mieści się w jego długości. Nieznana długość = początek pliku.
    /// </summary>
    public static string DefaultFrameTime(double? durationSeconds) =>
        DisplayFormat.Duration(TimeSpan.FromSeconds(durationSeconds is double d and > 0 ? d / 2 : 0));

    /// <summary>
    /// Analizuje kilka sekund materiału od podanego czasu (hh:mm:ss, ten sam
    /// co klatka podglądu) i proponuje przycięcie. Przy niepowodzeniu zwraca
    /// pełną klatkę - nigdy nie rzuca z powodu samego braku wyniku.
    /// </summary>
    public static async Task<CropDetection> DetectAsync(string ffmpegPath, string videoPath, string startTime,
                                                        int width, int height, CancellationToken ct = default)
    {
        string[] args =
        [
            "-hide_banner", "-nostats",
            "-ss", startTime,
            "-t", AnalyseDurationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-i", videoPath,
            "-vf", $"cropdetect={CropDetectParameters}",
            "-f", "null", "-",
        ];

        // cropdetect pisze wyniki na stderr; praca dla okna - z niższym priorytetem
        ProcessResult result = await ProcessRunner.CaptureAsync(ffmpegPath, args, ct, background: true).ConfigureAwait(false);
        return Interpret(result.StdErr, width, height);
    }

    private static readonly Regex CropPattern = new(@"crop=\d+:(\d+):\d+:(\d+)");

    /// <summary>
    /// Wybór przycięcia z komunikatów cropdetect. Przycinamy tylko pasy
    /// poziome, więc liczy się wysokość i przesunięcie w pionie. Szerokość
    /// i x są pomijane - ciemny brzeg obrazu po bokach nie może unieważnić
    /// wykrytych pasów u góry i u dołu.
    /// </summary>
    internal static CropDetection Interpret(string ffmpegOutput, int width, int height)
    {
        var fullFrame = new CropSize(width, height);

        // OSTATNIE dopasowanie, nie pierwsze: bez resetu cropdetect
        // akumuluje wykryty obszar w czasie, więc kolejne linie są coraz
        // dokładniejsze. Pierwsza linia po przewinięciu potrafi zaniżyć
        // wysokość (ściemnienie, ciemna klatka) i przyciąć obraz.
        Match? last = null;
        foreach (Match m in CropPattern.Matches(ffmpegOutput)) last = m;

        // Bez żadnej linii crop= ffmpeg nie przeanalizował ani jednej klatki
        // (zwykle czas klatki poza długością pliku) - to jedyny prawdziwy błąd
        if (last is null)
        {
            return new CropDetection(fullFrame, Strings.Crop_DetectNoResult);
        }

        int cropHeight = int.Parse(last.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        int cropY = int.Parse(last.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);

        // y = 0 to brak pasa u góry - ewentualny pas tylko u dołu nie jest
        // letterboxem, a wyśrodkowany crop obciąłby wtedy górę obrazu
        if (cropY == 0 || cropHeight >= height)
        {
            return new CropDetection(fullFrame, Strings.Crop_NoLetterbox);
        }

        var crop = new CropSize(width, cropHeight);
        return new CropDetection(crop, string.Format(Strings.Crop_LetterboxFound, crop));
    }

    /// <summary>
    /// Zapisuje jedną klatkę z podanego czasu (hh:mm:ss) jako obraz BMP.
    /// </summary>
    /// <exception cref="InvalidDataException">Klatka nie powstała - zwykle czas poza długością pliku.</exception>
    public static async Task ExtractFrameAsync(string ffmpegPath, string videoPath, string time,
                                               string outputPath, CancellationToken ct = default)
    {
        File.Delete(outputPath);

        string[] args = ["-y", "-nostats", "-ss", time, "-i", videoPath, "-vframes", "1", "-an", "-loglevel", "error", outputPath];
        await ProcessRunner.CaptureAsync(ffmpegPath, args, ct, background: true).ConfigureAwait(false);

        if (!File.Exists(outputPath))
        {
            throw new InvalidDataException(string.Format(Strings.Error_FrameExtract, time));
        }
    }
}
