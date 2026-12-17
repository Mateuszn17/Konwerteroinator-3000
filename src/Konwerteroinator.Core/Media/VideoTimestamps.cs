using System.Globalization;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Media;

/// <summary>Wynik porównania czasów klatek wyniku z czasami klatek źródła.</summary>
/// <param name="FrameCountMatches">Tyle samo klatek w wyniku co w źródle.</param>
/// <param name="MaxDeviationMs">Największa różnica czasu klatki (wynik − źródło) w ms, ze znakiem.</param>
/// <param name="WorstFrame">Numer klatki (od 0, w kolejności wyświetlania) z największą różnicą.</param>
/// <param name="AllowedDeviationMs">Dopuszczalna różnica: dokładność zapisu czasu w źródle i w wyniku.</param>
public sealed record FrameTimingComparison(bool FrameCountMatches, double MaxDeviationMs, int WorstFrame,
                                           double AllowedDeviationMs)
{
    public bool IsInSync => FrameCountMatches && Math.Abs(MaxDeviationMs) <= AllowedDeviationMs;
}

/// <summary>
/// Czasy wyświetlenia klatek wideo odczytane przez ffmpeg (lista pakietów framecrc).
/// <para>
/// Surowy strumień HEVC (FINAL.hevc) nie ma znaczników czasu - mkvmerge nadaje
/// klatkom stałe tempo z nagłówka strumienia (VUI). Gdy materiał ma zmienną liczbę
/// klatek na sekundę (VFR, np. nagrania z gier) albo nietypowe tempo, którego
/// nagłówek nie oddaje (58,555 kl/s zapisane jako 59), obraz rozjeżdża się
/// z dźwiękiem - po pół godzinie nawet o kilkanaście sekund. Dlatego czasy klatek
/// są brane ze źródła (w jego pełnej dokładności), przenoszone do wyniku opcją
/// mkvmerge <c>--timestamps</c>, a po muxie porównywane klatka po klatce.
/// </para>
/// </summary>
public sealed class VideoTimestamps
{
    /// <summary>Czasy klatek w ms względem pierwszej klatki, w kolejności wyświetlania; pierwsza = 0.</summary>
    public IReadOnlyList<double> Milliseconds { get; }

    /// <summary>Czas pierwszej klatki w ms, w osi czasu pliku (ffmpeg z -copyts).</summary>
    public double FirstMs { get; }

    /// <summary>
    /// Czas najwcześniejszego pakietu obrazu w ms, łącznie z pakietami do odrzucenia
    /// (klatki przed początkiem listy edycji MP4). mkvmerge list edycji nie stosuje,
    /// więc to od tego pakietu liczy położenie ścieżki.
    /// </summary>
    public double FirstPacketMs { get; }

    /// <summary>
    /// Jednostka zapisu czasu w pliku w ms (Matroska: 1 ms, MP4 np. 1/58859 s, TS: 1/90000 s).
    /// Czas każdej klatki jest dokładny co do tej jednostki - to granica dokładności pliku.
    /// </summary>
    public double UnitMs { get; }

    public int FrameCount => Milliseconds.Count;

    /// <summary>Klatki sprzed początku filmu, które muszą zostać w pliku (patrz <see cref="FromFrameCrc"/>).</summary>
    public int HiddenFrames { get; private init; }

    /// <summary>Czas pierwszej klatki filmu w osi czasu pliku - bez klatek sprzed początku.</summary>
    public double FilmStartMs => FirstMs + HiddenFrames * HiddenFrameMs;

    /// <summary>
    /// Plik przycięty bez kodowania (lista edycji MP4): przed początkiem filmu ma dane, które
    /// odtwarzacz pomija - obraz od ostatniej klatki kluczowej i dźwięk z tego samego czasu.
    /// </summary>
    public bool HasTrimmedStart => FirstPacketMs < FilmStartMs - Epsilon;

    /// <summary>Średnia liczba klatek na sekundę; 0, gdy klatek jest za mało.</summary>
    public double AverageFrameRate =>
        FrameCount > 1 && Milliseconds[^1] > 0 ? (FrameCount - 1) * 1000.0 / Milliseconds[^1] : 0;

    /// <summary>
    /// Dwie klatki z tym samym czasem wyświetlenia - znaczniki pliku są uszkodzone
    /// i nie da się z nich wyznaczyć czasów klatek wyniku.
    /// </summary>
    public bool HasDuplicates
    {
        get
        {
            for (int i = 1; i < Milliseconds.Count; i++)
            {
                if (Milliseconds[i] <= Milliseconds[i - 1]) return true;
            }
            return false;
        }
    }

    private VideoTimestamps(IReadOnlyList<double> milliseconds, double firstMs, double firstPacketMs, double unitMs)
    {
        Milliseconds = milliseconds;
        FirstMs = firstMs;
        FirstPacketMs = firstPacketMs;
        UnitMs = unitMs;
    }

    /// <summary>
    /// Argumenty ffmpeg zapisujące listę pakietów pierwszej ścieżki wideo
    /// (format framecrc: ścieżka, dts, pts, czas trwania, rozmiar, suma kontrolna)
    /// bez dekodowania obrazu. -copyts: czasy dokładnie takie, jak zapisane w pliku,
    /// bez przesuwania do zera.
    /// </summary>
    /// <param name="inputFlags">Opcje wejścia takie jak przy kodowaniu (np. +genpts dla TS).</param>
    public static IReadOnlyList<string> FrameListArguments(string videoPath, string listPath,
                                                           IEnumerable<string>? inputFlags = null) =>
        [.. inputFlags ?? [], "-copyts", "-i", videoPath, "-v", "error",
         "-map", "0:v:0", "-c", "copy", "-f", "framecrc", listPath];

    /// <summary>
    /// Odczyt listy pakietów zapisanej przez <see cref="FrameListArguments"/>. Pakiety są
    /// w kolejności dekodowania (z klatkami B czas wyświetlenia skacze), więc czasy są sortowane.
    /// Pakiety do odrzucenia (przed początkiem listy edycji MP4) nie są klatkami filmu -
    /// dekoder ich nie oddaje, więc nie ma ich też w wyniku kodowania.
    /// </summary>
    /// <param name="everyPacket">
    /// Licz też pakiety do odrzucenia - przy przepisywaniu bez kodowania trafiają do wyniku jak każde inne.
    /// Film przycięty wcześniej bez kodowania zaczyna się między klatkami kluczowymi: klatek od ostatniej
    /// kluczowej do początku filmu nie da się usunąć (następne są zapisane jako różnice względem nich),
    /// a MKV nie ma listy edycji, która kazałaby je pominąć. Dostają więc czasy co 1 ms tuż przed
    /// pierwszą klatką filmu - odtwarzacz je dekoduje, ale mijają, zanim zdążą się pokazać.
    /// </param>
    /// <exception cref="InvalidDataException">Lista bez klatek albo klatka bez czasu wyświetlenia.</exception>
    public static VideoTimestamps FromFrameCrc(IEnumerable<string> lines, bool everyPacket = false)
    {
        List<string> all = [.. lines];
        double unitMs = FrameCrc.TimeUnits(all).TryGetValue(0, out double u) ? u : 1.0;   // bez nagłówka: ms (Matroska)
        List<FrameCrcPacket> packets = [.. FrameCrc.Parse(all).Where(p => p.Stream == 0)];

        // Liczby całkowite w jednostce pliku - różnice są dokładne, dopiero potem ms
        List<long> pts = [.. packets.Where(p => everyPacket || !p.IsDiscarded).Select(p => p.Pts)];
        if (pts.Count == 0)
        {
            throw new InvalidDataException(string.Format(Strings.Error_TimestampsUnreadable, "-"));
        }
        pts.Sort();

        double firstPacketMs = packets.Min(p => p.TimeMs);
        long filmStart = packets.Where(p => !p.IsDiscarded).Select(p => p.Pts).DefaultIfEmpty(pts[0]).Min();
        int hidden = pts.TakeWhile(p => p < filmStart).Count();

        // Czasy względem pierwszej klatki; pierwsza klatka filmu wypada po 'hidden' milisekundach
        IEnumerable<double> times = Enumerable.Range(0, hidden).Select(i => i * HiddenFrameMs)
            .Concat(pts.Skip(hidden).Select(p => hidden * HiddenFrameMs + (p - filmStart) * unitMs));
        return new VideoTimestamps([.. times], filmStart * unitMs - hidden * HiddenFrameMs, firstPacketMs, unitMs) { HiddenFrames = hidden };
    }

    /// <summary>
    /// Największa różnica (w ms) między prawdziwym czasem klatki a czasem, jaki nadałby
    /// jej mkvmerge przy stałym tempie z nagłówka strumienia (klatka i → i × czas klatki).
    /// </summary>
    public double MaxDeviationFromConstantRate(double frameDurationMs)
    {
        double max = 0;
        for (int i = 0; i < Milliseconds.Count; i++)
        {
            max = Math.Max(max, Math.Abs(Milliseconds[i] - i * frameDurationMs));
        }
        return max;
    }

    /// <summary>
    /// Czy stałe tempo z nagłówka strumienia odtworzy czasy klatek z dokładnością,
    /// z jaką zapisał je plik: jedna jednostka czasu (zaokrąglenie czasu klatki
    /// i czasu pierwszej klatki, od której liczone są pozostałe). Jeśli tak,
    /// plik znaczników nie jest potrzebny.
    /// </summary>
    public bool MatchesConstantRate(double frameDurationMs) =>
        MaxDeviationFromConstantRate(frameDurationMs) <= UnitMs + Epsilon;

    /// <summary>
    /// Porównanie czasów klatek wyniku z oczekiwanymi: klatka i wyniku powinna stać
    /// w <paramref name="expectedStartMs"/> + czas klatki i źródła. Dopuszczalna różnica
    /// to suma jednostek czasu obu plików - mniej nie da się zapisać ani odczytać.
    /// </summary>
    /// <param name="source">Czasy klatek źródła.</param>
    /// <param name="expectedStartMs">Oczekiwany czas pierwszej klatki w osi czasu wyniku.</param>
    /// <param name="result">Czasy klatek wyniku.</param>
    public static FrameTimingComparison Compare(VideoTimestamps source, double expectedStartMs, VideoTimestamps result)
    {
        double allowed = source.UnitMs + result.UnitMs + Epsilon;
        int count = Math.Min(source.FrameCount, result.FrameCount);

        double worst = 0;
        int worstFrame = 0;
        for (int i = 0; i < count; i++)
        {
            double deviation = (result.FirstMs + result.Milliseconds[i]) - (expectedStartMs + source.Milliseconds[i]);
            if (Math.Abs(deviation) > Math.Abs(worst))
            {
                worst = deviation;
                worstFrame = i;
            }
        }
        return new FrameTimingComparison(source.FrameCount == result.FrameCount, worst, worstFrame, allowed);
    }

    /// <summary>
    /// Zapis w formacie "timestamp format v2" mkvmerge: nagłówek, potem czas
    /// każdej klatki w milisekundach, po jednym w linii, w kolejności wyświetlania.
    /// </summary>
    /// <param name="startMs">Czas pierwszej klatki w osi czasu wyniku.</param>
    public void SaveV2(string path, double startMs)
    {
        IEnumerable<string> lines = Milliseconds.Select(ms => (startMs + ms).ToString("0.######", CultureInfo.InvariantCulture));

        // Najpierw plik tymczasowy - przerwany zapis nie zostawi pliku w połowie
        string temporary = path + ".tmp";
        File.WriteAllLines(temporary, ["# timestamp format v2", .. lines]);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Odstęp klatek sprzed początku filmu - najmniejszy, jaki zapisuje MKV.</summary>
    private const double HiddenFrameMs = 1.0;

    /// <summary>Margines na błędy zaokrągleń liczb zmiennoprzecinkowych.</summary>
    private const double Epsilon = 1e-6;
}
