using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;

namespace Konwerteroinator.Core.Ffmpeg;

/// <summary>Przebieg kodowania x265.</summary>
public enum X265Pass
{
    /// <summary>Jeden przebieg (tryb Jakość, CRF).</summary>
    Single = 0,

    /// <summary>Pierwszy przebieg 2-pass: tylko analiza, zapis statystyk.</summary>
    First = 1,

    /// <summary>Drugi przebieg 2-pass: właściwe kodowanie.</summary>
    Second = 2,
}

/// <summary>
/// Parametry enkoderów: x265 (CPU) i NVENC (GPU).
/// </summary>
public static class EncoderParameters
{
    /// <summary>
    /// Mapowanie CRF (x265) na CQ (NVENC). NVENC ma inny algorytm sterowania,
    /// więc ta sama liczba nie znaczy tego samego - dla podobnej jakości
    /// CQ jest ok. 4-7 punktów wyższe niż CRF.
    /// </summary>
    public static int MapCrfToCq(int crf)
    {
        if (crf <= 16) return 21;
        if (crf >= 28) return 36;
        // liniowo: cq = 21 + (crf - 16) * 1.4, zaokrąglone
        return (int)Math.Round(21 + (crf - 16) * 1.4);
    }

    /// <summary>
    /// Wartość dla ffmpeg -x265-params: lista "klucz=wartość" rozdzielona dwukropkami.
    /// </summary>
    /// <param name="statsFile">
    /// Plik statystyk 2-pass. Musi być nazwą WZGLĘDNĄ - ścieżka absolutna
    /// zawiera ':' po literze dysku, a dwukropek rozdziela parametry x265.
    /// </param>
    public static string BuildX265Params(ConversionMode mode, bool isHdr, HdrMetadata hdr,
                                         int crf, int vbvMaxKbps, int vbvBufKbps,
                                         X265Pass pass, string statsFile = "")
    {
        bool isQuality = mode == ConversionMode.Quality;
        var p = new List<string>();

        // x265 ma własny logger niezależny od ffmpeg -v error. Domyślnie "info"
        // drukuje całą konfigurację enkodera przy każdym uruchomieniu;
        // "warning" to wycisza, ale zostawia ostrzeżenia i błędy.
        p.Add("log-level=warning");

        // ----- Sterowanie bitrate -----
        if (isQuality)
        {
            p.Add($"crf={crf}");
        }
        else if (pass == X265Pass.First)
        {
            // 2-pass ABR; docelowy bitrate podaje ffmpeg przez -b:v
            p.Add("pass=1");
            p.Add("no-slow-firstpass=1");
            if (statsFile != "") p.Add($"stats={statsFile}");
        }
        else if (pass == X265Pass.Second)
        {
            p.Add("pass=2");
            if (statsFile != "") p.Add($"stats={statsFile}");
        }

        // VBV w obu trybach - różnią się tylko wartości (tryb Jakość:
        // 100/200 Mb/s, czyli brak realnego limitu)
        p.Add($"vbv-maxrate={vbvMaxKbps}");
        p.Add($"vbv-bufsize={vbvBufKbps}");

        // ----- AQ (adaptacyjna kwantyzacja) i psy -----
        // aq-mode=3   : rozdziela bity wewnątrz klatki wg złożoności bloku,
        //               z dodatkowym wzmocnieniem ciemnych partii. Bez tego
        //               gładkie ciemne tła dostają za mało bitów (banding,
        //               "gotujące się" cienie).
        // aq-strength : siła tego przesunięcia; 1.0 = domyślna równowaga.
        // psy-rd      : premiuje zachowanie tekstury/ziarna zamiast gładkiego,
        //               "czystszego" matematycznie obrazu.
        // psy-rdoq    : to samo na etapie kwantyzacji; przy HDR podbite do
        //               2.0, bo krzywa PQ łatwo gubi detale w podbiciach.
        p.Add("aq-mode=3");
        p.Add($"aq-strength={InvariantNumber.Format(1.0)}");
        p.Add($"psy-rd={InvariantNumber.Format(2.0)}");
        p.Add($"psy-rdoq={InvariantNumber.Format(isHdr ? 2.0 : 1.0)}");

        // rect=1 - prostokątne partycje, lepsza kompresja w scenach akcji
        p.Add("rect=1");

        // ----- SAO (Sample Adaptive Offset) -----
        if (isHdr)
        {
            if (isQuality)
            {
                // Jakość + HDR: SAO wyłączone (zachowuje gradienty PQ)
                p.Add("no-sao=1");
                p.Add("selective-sao=0");
            }
            else
            {
                // Rozmiar + HDR: kompromis - SAO tylko na klatkach I/P
                p.Add("selective-sao=2");
            }
            p.Add("strong-intra-smoothing=0");
        }
        else
        {
            p.Add("sao=1");   // SDR - SAO zawsze włączone
        }

        // ----- Metadane HDR -----
        if (isHdr)
        {
            p.Add("hdr-opt=1");
            p.Add("repeat-headers=1");
            p.Add("colorprim=bt2020");
            p.Add("transfer=smpte2084");
            p.Add("colormatrix=bt2020nc");
            p.Add("range=limited");
            if (hdr.MasterDisplay != "") p.Add($"master-display={hdr.MasterDisplay}");
            if (hdr.MaxCll != "") p.Add($"max-cll={hdr.MaxCll}");
        }

        return string.Join(":", p);
    }

    /// <summary>
    /// Argumenty ffmpeg dla enkodera hevc_nvenc (karty Turing i nowsze).
    /// </summary>
    public static IReadOnlyList<string> BuildNvencArgs(ConversionMode mode, bool isHdr, int cq,
                                                       int targetKbps, int maxrateKbps, int bufsizeKbps,
                                                       string preset)
    {
        // -level:v auto (a nie -level 5.1): nowsze sterowniki / ffmpeg
        // odrzucają jawne "5.1" jako "Invalid Level" w połączeniu z
        // -bf 4 -refs 4 -multipass fullres -b_ref_mode middle. Auto pozwala
        // enkoderowi wybrać minimalny zgodny poziom. Tag :v jest istotny -
        // bez niego ffmpeg może nałożyć level globalnie i też zgłosić błąd.
        var args = new List<string>
        {
            "-c:v", "hevc_nvenc",
            "-preset", preset,
            "-tune", "hq",
            "-profile:v", "main10",
            "-pix_fmt", "p010le",
            "-rc-lookahead", "32",
            "-spatial-aq", "1",
            "-temporal-aq", "1",
            "-aq-strength", "15",
            "-b_ref_mode", "middle",
            "-bf", "4",
            "-refs", "4",
            "-multipass", "fullres",
            "-max_muxing_queue_size", "4096",
            "-vsync", "0", "-enc_time_base:v", "filter",   // opis przy x265 w FileConverter
            "-level:v", "auto",
        };

        // Jeden tryb rate control (vbr) dla obu strategii - różni je to,
        // czy prowadzi CQ (jakość), czy docelowy bitrate (rozmiar)
        args.AddRange(["-rc", "vbr"]);
        if (mode == ConversionMode.Quality)
        {
            args.AddRange(["-cq", $"{cq}"]);
            args.AddRange(["-b:v", "0"]);               // zerowy target = czysty CQ
        }
        else
        {
            args.AddRange(["-cq", "0"]);                // zerowe CQ = sterowanie samym bitrate
            args.AddRange(["-b:v", $"{targetKbps}k"]);
        }
        args.AddRange(["-maxrate", $"{maxrateKbps}k"]);
        args.AddRange(["-bufsize", $"{bufsizeKbps}k"]);

        if (isHdr)
        {
            args.AddRange(["-color_primaries", "bt2020"]);
            args.AddRange(["-color_trc", "smpte2084"]);
            args.AddRange(["-colorspace", "bt2020nc"]);
            args.AddRange(["-color_range", "tv"]);
        }

        return args;
    }
}
