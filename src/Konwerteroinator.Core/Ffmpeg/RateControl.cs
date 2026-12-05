using Konwerteroinator.Core.Settings;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Ffmpeg;

/// <summary>Profil ochrony scen akcji: mnożniki maxrate/bufsize względem średniego bitrate.</summary>
public sealed record VbvProfile(double MaxRateMultiplier, double BufSizeMultiplier, string Name);

/// <summary>Wyliczone wartości sterowania bitrate dla jednego pliku (wszystko w kb/s).</summary>
public sealed record RateControlPlan(int TargetKbps, int VbvMaxKbps, int VbvBufKbps, VbvProfile Vbv);

/// <summary>
/// Sterowanie bitrate: przeliczenie budżetu GB/h na kb/s i limity VBV.
/// </summary>
public static class RateControl
{
    // VBV w trybie Jakość - celowo tak wysoki, że nigdy nie ogranicza
    // enkodera (o jakości decyduje wyłącznie CRF)
    public const int QualityVbvMaxKbps = 100_000;
    public const int QualityVbvBufKbps = 200_000;

    /// <summary>
    /// Profile ochrony scen akcji; indeks jak klucz vbv_protection w settings.txt.
    /// Właściwość, a nie pole - nazwa profilu (do dziennika) w bieżącym języku.
    /// </summary>
    public static IReadOnlyList<VbvProfile> VbvProfiles =>
    [
        new(1.0, 2.0, Strings.Vbv_Low),
        new(2.0, 4.0, Strings.Vbv_Standard),
        new(3.0, 6.0, Strings.Vbv_Medium),
        new(4.0, 8.0, Strings.Vbv_High),
    ];

    /// <summary>Profil o danym indeksie; nieznany indeks oznacza "Standard".</summary>
    public static VbvProfile GetVbvProfile(int index) =>
        index >= 0 && index < VbvProfiles.Count ? VbvProfiles[index] : VbvProfiles[1];

    /// <summary>
    /// GB/h -> kb/s. GB liczone jak w Eksploratorze Windows: 1 GB = 1024^3 B.
    /// Budżet dotyczy wyłącznie wideo.
    /// </summary>
    public static int TargetKbps(double gibPerHour) =>
        // bajty * 8 = bity; / 3600 = na sekundę; / 1000 = kilobity
        (int)Math.Floor(gibPerHour * 1073741824 * 8 / 3600 / 1000);

    /// <summary>Komplet wartości bitrate dla trybu i ustawień pliku.</summary>
    public static RateControlPlan Plan(ConversionMode mode, double gibPerHour, int vbvIndex)
    {
        VbvProfile vbv = GetVbvProfile(vbvIndex);

        if (mode == ConversionMode.Quality)
        {
            return new RateControlPlan(0, QualityVbvMaxKbps, QualityVbvBufKbps, vbv);
        }

        int target = TargetKbps(gibPerHour);
        return new RateControlPlan(
            target,
            (int)Math.Floor(target * vbv.MaxRateMultiplier),
            (int)Math.Floor(target * vbv.BufSizeMultiplier),
            vbv);
    }
}
