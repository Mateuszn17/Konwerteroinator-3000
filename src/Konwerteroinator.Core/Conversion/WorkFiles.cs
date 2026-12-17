namespace Konwerteroinator.Core.Conversion;

/// <summary>
/// Nazwy plików pośrednich w folderze roboczym filmu. Obecność pliku
/// oznacza ukończony krok - na tym opiera się wznawianie przerwanej konwersji.
/// </summary>
public static class WorkFiles
{
    /// <summary>[1] Oryginalny strumień HEVC (tylko DV / HDR10+).</summary>
    public const string OriginalHevc = "original_output.hevc";

    /// <summary>[2] Metadane Dolby Vision (RPU).</summary>
    public const string DoviRpu = "DoVi.bin";

    /// <summary>[3] Metadane HDR10+.</summary>
    public const string Hdr10PlusJson = "HDR10+.json";

    /// <summary>[4] Wynik transkodowania (samo wideo).</summary>
    public const string TranscodedMkv = "transcoded_output.mkv";

    /// <summary>[5] Strumień HEVC wyjęty z wyniku transkodowania.</summary>
    public const string TranscodedHevc = "transcoded_output.hevc";

    /// <summary>[6] Aktywny obszar obrazu z metadanych Dolby Vision: odczytany i przeliczony na nowy kadr.</summary>
    public const string DoviArea = "DoVi_area.json";
    public const string DoviAreaEdit = "DoVi_area_edit.json";

    /// <summary>[6] Metadane Dolby Vision z przeliczonym obszarem obrazu.</summary>
    public const string DoviRpuAdjusted = "DoVi_adjusted.bin";

    /// <summary>[6] Strumień z wstrzykniętym Dolby Vision.</summary>
    public const string DoviHevc = "transcoded_output_DoVi.hevc";

    /// <summary>[7] Strumień z wstrzykniętym DV i HDR10+.</summary>
    public const string DoviHdr10PlusHevc = "transcoded_output_DoVi_HDR10+.hevc";

    /// <summary>[7] Strumień z wstrzykniętym samym HDR10+.</summary>
    public const string Hdr10PlusHevc = "transcoded_output_HDR10+.hevc";

    /// <summary>[8] Gotowy strumień wideo do muxowania.</summary>
    public const string FinalHevc = "FINAL.hevc";

    /// <summary>[1] Tryb bez kodowania: obraz źródła z nowym przycięciem w nagłówku.</summary>
    public const string CroppedHevc = "cropped_video.hevc";
    public const string CroppedH264 = "cropped_video.h264";

    /// <summary>[6] Tryb bez kodowania: to samo z metadanymi Dolby Vision dopasowanymi do kadru.</summary>
    public const string CroppedDoviHevc = "cropped_video_DoVi.hevc";

    /// <summary>
    /// [9] Lista klatek obrazu źródła (ffmpeg framecrc) - czasy klatek, które ma mieć wynik.
    /// Zachowana do sprzątania, żeby wznowienie od [9] nie czytało źródła drugi raz.
    /// </summary>
    public const string SourceFrames = "source_frames.txt";

    /// <summary>[0] Lista nagłówków obrazu źródła - z niej wynika, czy rozmiar obrazu zmienia się w trakcie.</summary>
    public const string SourceHeaders = "source_headers.txt";

    /// <summary>[9] Lista klatek pliku wynikowego - do kontroli synchronizacji po muxie.</summary>
    public const string OutputFrames = "output_frames.txt";

    /// <summary>[9] Opis pliku wynikowego (tagi globalne) dla mkvpropedit.</summary>
    public const string OutputTags = "output_tags.xml";

    /// <summary>[9] Próbny mux pierwszych klatek źródła - miejsce startu obrazu w mkvmerge.</summary>
    public const string VideoStartProbe = "video_start_probe.mkv";

    /// <summary>
    /// [9] Znaczniki czasu klatek dla mkvmerge (--timestamps). Powstaje tylko wtedy,
    /// gdy stałe tempo z nagłówka FINAL.hevc nie odtwarza czasów klatek źródła.
    /// </summary>
    public const string VideoTimestamps = "video_timestamps.txt";

    /// <summary>[4] Statystyki 2-pass x265.</summary>
    public const string X265Stats = "x265_2pass.log";
    public const string X265StatsCutree = "x265_2pass.log.cutree";

    /// <summary>
    /// Znacznik w folderze filmu: ukończony plik został przeniesiony do wspólnego
    /// folderu (<see cref="FinishedFolder"/>), więc film dalej jest ukończony, choć
    /// FINAL_*.mkv już przy nim nie ma. Usunięcie znacznika pozwala skonwertować film od nowa.
    /// </summary>
    public const string MovedOutMarker = "converted.txt";

    /// <summary>
    /// Najmniejszy sensowny wynik transkodowania. Gdy enkoder padnie,
    /// kontener potrafi powstać z samym nagłówkiem (kilka kB) - bez tej
    /// kontroli przy wznowieniu krok [4] uznano by za udany, a kroki 5 i 9
    /// posypałyby się kaskadowo.
    /// </summary>
    public const long MinTranscodedBytes = 100 * 1024;

    /// <summary>
    /// Plik kroku w trakcie powstawania: narzędzie pisze pod tą nazwą, a właściwą plik
    /// dostaje dopiero po udanym zakończeniu. Nagle przerwany program (zanik zasilania,
    /// zabicie procesu) zostawia więc najwyżej "*.part" - nigdy urwanego pliku pod nazwą,
    /// którą wznawianie uznałoby za gotowy krok. Rozszerzenie spoza listy filmów:
    /// skan folderu go nie pokazuje, a "FINAL_*.mkv.part" nie oznacza ukończonego pliku.
    /// </summary>
    public static string Partial(string path) => path + ".part";

    /// <summary>Pliki usuwane po udanej konwersji (krok [10]).</summary>
    public static readonly IReadOnlyList<string> Temporary =
    [
        OriginalHevc, TranscodedMkv, TranscodedHevc, DoviHevc, DoviHdr10PlusHevc, Hdr10PlusHevc,
        DoviRpu, Hdr10PlusJson, Settings.SettingsFile.FileName, Container.ContainerPlanFile.FileName,
        CroppedHevc, CroppedH264, CroppedDoviHevc, DoviArea, DoviAreaEdit, DoviRpuAdjusted,
        FinalHevc, SourceFrames, OutputFrames, VideoStartProbe, VideoTimestamps, OutputTags, SourceHeaders, X265Stats, X265StatsCutree,
    ];
}
