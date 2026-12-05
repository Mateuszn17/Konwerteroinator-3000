using Konwerteroinator.Core.Ffmpeg;

namespace Konwerteroinator.Core.Settings;

/// <summary>
/// Podgląd budżetu trybu Rozmiar: ile to Mb/s, jaka będzie rozdzielczość
/// wyjściowa i jak target wypada na tle bitrate źródła.
/// </summary>
public sealed record BudgetEstimate
{
    public double GiBPerHour { get; init; }
    public int TargetKbps { get; init; }

    /// <summary>Rozdzielczość wyjściowa (po przycięciu i skalowaniu); 0 = nieznana.</summary>
    public int OutputWidth { get; init; }
    public int OutputHeight { get; init; }

    /// <summary>
    /// Bitrate wideo źródła w kb/s; 0 = nieznany. Przy <see cref="SourceIsWholeFile"/>
    /// jest to bitrate całego pliku.
    /// </summary>
    public int SourceVideoKbps { get; init; }

    /// <summary>
    /// Bitrate źródła to szacunek z całego pliku (z audio), bo MediaInfo nie podał
    /// bitrate samej ścieżki wideo. Wideo ma go mniej, więc procent oryginału
    /// jest zaniżony, ale ostrzeżenie o przekroczeniu źródła pozostaje pewne.
    /// </summary>
    public bool SourceIsWholeFile { get; init; }

    public double TargetMbps => TargetKbps / 1000.0;

    public double OutputMegapixels => OutputWidth * (double)OutputHeight / 1_000_000.0;

    /// <summary>Target na megapiksel - pozwala porównać budżety przy różnych rozdzielczościach.</summary>
    public double? MbpsPerMegapixel => OutputMegapixels > 0 ? TargetMbps / OutputMegapixels : null;

    public double? PercentOfSource => SourceVideoKbps > 0 ? 100.0 * TargetKbps / SourceVideoKbps : null;

    /// <summary>
    /// Target nie mniejszy niż bitrate źródła. 2-pass ABR wydaje cały
    /// przydział, więc plik mógłby urosnąć zamiast się zmniejszyć.
    /// </summary>
    public bool ExceedsSource => SourceVideoKbps > 0 && TargetKbps >= SourceVideoKbps;

    /// <param name="sourceWidth">Szerokość źródła; 0, gdy plik nie jest jeszcze przeanalizowany.</param>
    /// <param name="crop">Przycięcie; null = pełna klatka.</param>
    /// <param name="sourceOverallKbps">Bitrate całego pliku - zastępczo, gdy bitrate wideo jest nieznany.</param>
    public static BudgetEstimate Calculate(double gibPerHour, int sourceWidth, int sourceHeight,
                                           CropSize? crop, int resolutionIndex, int sourceVideoKbps,
                                           int sourceOverallKbps = 0)
    {
        var estimate = new BudgetEstimate
        {
            GiBPerHour = gibPerHour,
            TargetKbps = RateControl.TargetKbps(gibPerHour),
        };
        if (sourceWidth <= 0 || sourceHeight <= 0) return estimate;

        // Najpierw przycięcie, potem ewentualne skalowanie w dół - tak samo
        // jak w filtrze wideo konwersji
        int width = crop?.Width ?? sourceWidth;
        int height = crop?.Height ?? sourceHeight;
        int scaleWidth = width > 0 ? VideoFilter.GetScaleWidth(resolutionIndex, width) : 0;
        if (scaleWidth > 0)
        {
            // scale=W:-2 - wysokość z zachowaniem proporcji, parzysta
            height = (int)(Math.Round(height * scaleWidth / (double)width / 2.0) * 2);
            width = scaleWidth;
        }

        bool wholeFile = sourceVideoKbps <= 0 && sourceOverallKbps > 0;
        return estimate with
        {
            OutputWidth = width,
            OutputHeight = height,
            SourceVideoKbps = wholeFile ? sourceOverallKbps : sourceVideoKbps,
            SourceIsWholeFile = wholeFile,
        };
    }
}
