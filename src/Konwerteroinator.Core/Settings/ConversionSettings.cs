using Konwerteroinator.Core.Container;

namespace Konwerteroinator.Core.Settings;

/// <summary>Tryb konwersji. Wartość liczbowa trafia do settings.txt (klucz "mode").</summary>
public enum ConversionMode
{
    /// <summary>Stała jakość (CRF), rozmiar wynika z trudności materiału.</summary>
    Quality = 0,

    /// <summary>Budżet GB/h, 2-pass ABR.</summary>
    Size = 1,

    /// <summary>Bez kodowania: obraz przepisywany bit w bit, zmienia się tylko kadr i zawartość kontenera.</summary>
    Copy = 2,
}

/// <summary>Usuwanie przeplotu. Wartość liczbowa trafia do settings.txt (klucz "deinterlace").</summary>
public enum DeinterlaceMode
{
    /// <summary>Wykryj z pliku (MediaInfo ScanType).</summary>
    Auto = 0,
    Always = 1,
    Never = 2,
}

/// <summary>
/// Ustawienia konwersji jednego pliku, czyli zawartość jego settings.txt.
/// <para>
/// <c>record</c> to klasa przeznaczona na dane: kompilator sam generuje
/// porównywanie dwóch obiektów i kopiowanie ze zmianą wybranych pól
/// (<c>settings with { UseGpu = false }</c>). <c>init</c> oznacza, że
/// wartość ustawia się tylko przy tworzeniu obiektu.
/// </para>
/// Wartości domyślne są jednocześnie domyślnymi ustawieniami w oknie
/// i wartościami przyjmowanymi, gdy w pliku brakuje klucza.
/// </summary>
public sealed record ConversionSettings
{
    /// <summary>Wersja schematu pliku (klucz settings_version). Pliki bez niej nie są obsługiwane.</summary>
    public const int SchemaVersion = 15;

    public ConversionMode Mode { get; init; } = ConversionMode.Quality;

    /// <summary>CRF dla x265; przy GPU mapowany na CQ (EncoderParameters.MapCrfToCq).</summary>
    public int Crf { get; init; } = 18;

    /// <summary>Indeks w Presets.X265Values albo Presets.NvencValues. 3 = x265 'slow' / NVENC 'p4'.</summary>
    public int PresetIndex { get; init; } = 3;

    public bool UseGpu { get; init; }

    /// <summary>Indeks w Presets.DenoiseLabels (0 = brak).</summary>
    public int DenoiseIndex { get; init; }

    public DeinterlaceMode Deinterlace { get; init; } = DeinterlaceMode.Auto;

    /// <summary>Indeks w Presets.ResolutionTargetWidths. 1 = Full HD.</summary>
    public int ResolutionIndex { get; init; } = 1;

    /// <summary>Indeks profilu ochrony scen akcji (RateControl.VbvProfiles). 1 = Standard.</summary>
    public int VbvProtectionIndex { get; init; } = 1;

    /// <summary>Budżet wideo w trybie Rozmiar, w GB na godzinę (GB jak w Windowsie, 1024^3 B).</summary>
    public double SizeLimitGiBPerHour { get; init; } = 4;

    /// <summary>Wymiary po przycięciu w formacie "W:H", np. "3840:1608".</summary>
    public string Crop { get; init; } = "1920:1080";

    /// <summary>
    /// Plan zawartości pliku wynikowego (zakładka KONTENER, plik container.json);
    /// null = audio, napisy, rozdziały i załączniki przepisywane ze źródła bez zmian.
    /// </summary>
    public ContainerPlan? Container { get; init; }

    /// <summary>Plik jest kodowany na karcie graficznej (w trybie bez kodowania wybór GPU nie ma znaczenia).</summary>
    public bool EncodesOnGpu => UseGpu && Mode != ConversionMode.Copy;

    /// <summary>Nazwa presetu dla ffmpeg, zależna od wybranego enkodera.</summary>
    public string PresetName => Presets.PresetName(UseGpu, PresetIndex);
}
