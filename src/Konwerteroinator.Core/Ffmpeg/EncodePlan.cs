using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;

namespace Konwerteroinator.Core.Ffmpeg;

/// <summary>
/// Ustawienia pliku przeliczone na to, co dostaje ffmpeg: filtr obrazu
/// i argumenty enkodera. Wspólne dla konwersji i testu rozmiaru - test
/// koduje dzięki temu dokładnie tak samo, jak zrobi to konwersja.
/// </summary>
public sealed record EncodePlan
{
    public required ConversionSettings Settings { get; init; }

    /// <summary>Metadane HDR źródła (mastering display, MaxCLL).</summary>
    public required HdrMetadata Hdr { get; init; }

    /// <summary>Kodowanie w HDR - także dla filmu SDR z zewnętrznym plikiem Dolby Vision.</summary>
    public required bool IsHdr { get; init; }

    /// <summary>Usuwanie przeplotu: wymuszone, wyłączone albo według analizy źródła.</summary>
    public required bool Deinterlace { get; init; }

    /// <summary>Szerokość obrazu po przycięciu.</summary>
    public required int CropWidth { get; init; }

    /// <summary>Docelowa szerokość skalowania; 0 = bez skalowania.</summary>
    public required int ScaleWidth { get; init; }

    public required RateControlPlan Rate { get; init; }

    /// <summary>Łańcuch filtrów dla -vf.</summary>
    public required string VideoFilter { get; init; }

    /// <summary>CQ dla NVENC, odpowiednik wybranego CRF.</summary>
    public int Cq => EncoderParameters.MapCrfToCq(Settings.Crf);

    /// <param name="isHdr">null = według źródła; true, gdy film dostanie zewnętrzny plik Dolby Vision.</param>
    public static EncodePlan Create(ConversionSettings settings, MediaAnalysis media, bool? isHdr = null)
    {
        bool deinterlace = settings.Deinterlace switch
        {
            DeinterlaceMode.Always => true,
            DeinterlaceMode.Never => false,
            _ => media.IsInterlaced,
        };

        // Skalowanie: decyduje szerokość PO CROPIE, tylko w dół
        int cropWidth = CropSize.TryParse(settings.Crop, out CropSize crop) ? crop.Width : media.Width;
        int scaleWidth = Ffmpeg.VideoFilter.GetScaleWidth(settings.ResolutionIndex, cropWidth);

        return new EncodePlan
        {
            Settings = settings,
            Hdr = media.Hdr,
            IsHdr = isHdr ?? media.Hdr.IsHdr,
            Deinterlace = deinterlace,
            CropWidth = cropWidth,
            ScaleWidth = scaleWidth,
            Rate = RateControl.Plan(settings.Mode, settings.SizeLimitGiBPerHour, settings.VbvProtectionIndex),
            VideoFilter = Ffmpeg.VideoFilter.Build(settings.Crop, scaleWidth, settings.DenoiseIndex, deinterlace),
        };
    }

    /// <summary>
    /// Argumenty enkodera dla ffmpeg (od -c:v, bez wejścia i wyjścia).
    /// </summary>
    /// <param name="pass">Przebieg x265; NVENC koduje zawsze jednym poleceniem.</param>
    /// <param name="statsFile">Plik statystyk 2-pass - nazwa WZGLĘDNA (patrz EncoderParameters).</param>
    public IReadOnlyList<string> EncoderArgs(X265Pass pass = X265Pass.Single, string statsFile = "")
    {
        if (Settings.UseGpu)
        {
            return EncoderParameters.BuildNvencArgs(Settings.Mode, IsHdr, Cq, Rate.TargetKbps,
                                                    Rate.VbvMaxKbps, Rate.VbvBufKbps, Settings.PresetName);
        }

        // Wspólna część x265 dla wszystkich przebiegów.
        // -vsync 0 przenosi czasy klatek ze źródła bez dokładania i gubienia klatek;
        // -enc_time_base:v filter zostawia je w dokładnej jednostce źródła (np. 1 ms).
        // Domyślna jednostka enkodera to 1/kl/s - czasy MKV (41, 42, 41... ms) wpadały
        // wtedy po dwa do jednej klatki siatki i wynik miał zdublowane znaczniki czasu.
        // Tempo w nagłówku strumienia (i budżet bitów enkodera) się nie zmienia.
        List<string> args =
        [
            "-c:v", "libx265", "-pix_fmt", "yuv420p10le", "-profile:v", "main10",
            "-preset", Settings.PresetName, "-level", "5.1",
            "-max_muxing_queue_size", "4096", "-vsync", "0", "-enc_time_base:v", "filter",
        ];
        if (Settings.Mode == ConversionMode.Size) args.AddRange(["-b:v", $"{Rate.TargetKbps}k"]);
        args.AddRange(["-x265-params", EncoderParameters.BuildX265Params(Settings.Mode, IsHdr, Hdr, Settings.Crf,
                                                                         Rate.VbvMaxKbps, Rate.VbvBufKbps, pass, statsFile)]);
        return args;
    }
}
