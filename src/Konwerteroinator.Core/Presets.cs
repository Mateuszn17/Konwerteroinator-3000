using Konwerteroinator.Localization;

namespace Konwerteroinator.Core;

/// <summary>
/// Listy opcji do wyboru w ustawieniach: wartości dla ffmpeg i opisy dla UI.
/// W settings.txt zapisywany jest INDEKS z listy, dlatego kolejności
/// elementów nie wolno zmieniać - stare pliki ustawień wskazałyby wtedy
/// inne opcje. Opisy są właściwościami (=>), a nie polami: powstają przy
/// odczycie, więc zawsze są w bieżącym języku programu.
/// </summary>
public static class Presets
{
    // ----- Preset enkodera x265 (CPU): od najwolniejszego do najszybszego -----

    public static readonly IReadOnlyList<string> X265Values =
    [
        "placebo", "veryslow", "slower", "slow", "medium",
        "fast", "faster", "veryfast", "superfast", "ultrafast",
    ];

    public static IReadOnlyList<string> X265Labels =>
    [
        Strings.Preset_X265_Placebo,
        Strings.Preset_X265_Veryslow,
        "slower",
        Strings.Preset_X265_Slow,
        "medium",
        "fast",
        "faster",
        "veryfast",
        "superfast",
        Strings.Preset_X265_Ultrafast,
    ];

    // ----- Preset enkodera NVENC (GPU): tylko nowoczesne p7-p1 -----
    // Stare aliasy (slow/medium/fast/hq/hp) są przestarzałe w ffmpeg.

    public static readonly IReadOnlyList<string> NvencValues = ["p7", "p6", "p5", "p4", "p3", "p2", "p1"];

    public static IReadOnlyList<string> NvencLabels =>
    [
        Strings.Preset_Nvenc_P7,
        Strings.Preset_Nvenc_P6,
        Strings.Preset_Nvenc_P5,
        Strings.Preset_Nvenc_P4,
        Strings.Preset_Nvenc_P3,
        Strings.Preset_Nvenc_P2,
        Strings.Preset_Nvenc_P1,
    ];

    // ----- Pozostałe listy wyboru -----

    public static IReadOnlyList<string> DenoiseLabels =>
        [Strings.Denoise_None, Strings.Denoise_Light, Strings.Denoise_Medium, Strings.Denoise_Strong];

    public static IReadOnlyList<string> DeinterlaceLabels =>
        [Strings.Deint_Auto, Strings.Deint_Always, Strings.Deint_Never];

    public static IReadOnlyList<string> ResolutionLabels =>
        [Strings.Resolution_Original, Strings.Resolution_FullHd, Strings.Resolution_Hd];

    /// <summary>
    /// Docelowa szerokość dla każdej opcji rozdzielczości (0 = bez skalowania).
    /// Skalowanie działa WYŁĄCZNIE w dół - patrz VideoFilter.GetScaleWidth.
    /// </summary>
    public static readonly IReadOnlyList<int> ResolutionTargetWidths = [0, 1920, 1280];

    public static IReadOnlyList<string> VbvLabels =>
        [Strings.Vbv_Low_Label, Strings.Vbv_Standard_Label, Strings.Vbv_Medium_Label, Strings.Vbv_High_Label];

    /// <summary>
    /// Nazwa presetu przekazywana do ffmpeg. Ten sam indeks oznacza co innego
    /// dla CPU i GPU, bo x265 ma 10 presetów, a NVENC tylko 7.
    /// </summary>
    public static string PresetName(bool useGpu, int index)
    {
        IReadOnlyList<string> values = useGpu ? NvencValues : X265Values;
        if (index < 0 || index >= values.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index),
                string.Format(Strings.Error_PresetMissing, index, useGpu ? "NVENC" : "x265", values.Count - 1));
        }
        return values[index];
    }
}
