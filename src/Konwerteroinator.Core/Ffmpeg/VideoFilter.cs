namespace Konwerteroinator.Core.Ffmpeg;

/// <summary>Budowa filtra wideo ffmpeg (-vf): przeplot, kadr, skalowanie, odszumianie.</summary>
public static class VideoFilter
{
    /// <summary>
    /// Łańcuch filtrów, np. "yadif=0:-1:0,crop=1920:800,scale=1280:-2,hqdn3d=2:2:8:8".
    /// </summary>
    /// <param name="crop">Wymiary po przycięciu, "W:H".</param>
    /// <param name="scaleWidth">Docelowa szerokość; 0 = bez skalowania.</param>
    /// <param name="denoiseIndex">Indeks w Presets.DenoiseLabels.</param>
    /// <param name="deinterlace">Czy usuwać przeplot.</param>
    public static string Build(string crop, int scaleWidth, int denoiseIndex, bool deinterlace)
    {
        var filters = new List<string>();

        // Usuwanie przeplotu MUSI iść pierwsze - przed cropem i skalowaniem.
        // Skalowanie materiału z przeplotem miesza oba półobrazy i daje
        // nieodwracalne "grzebienie". yadif=0 zachowuje liczbę klatek
        // (1080i50 -> 25p); parity=-1 wykrywa kolejność pól automatycznie.
        if (deinterlace) filters.Add("yadif=0:-1:0");

        filters.Add($"crop={crop}");

        // -2 zamiast -1: wysokość z zachowaniem proporcji, ale zaokrąglona
        // do wielokrotności 2 (wymóg formatu yuv420)
        if (scaleWidth > 0) filters.Add($"scale={scaleWidth}:-2");

        string? denoise = denoiseIndex switch
        {
            1 => "hqdn3d=1.2:1.2:6:6",   // lekki
            2 => "hqdn3d=2:2:8:8",       // średni
            3 => "hqdn3d=3:3:10:10",     // mocny
            _ => null,                   // brak
        };
        if (denoise is not null) filters.Add(denoise);

        return string.Join(",", filters);
    }

    /// <summary>
    /// Docelowa szerokość skalowania; 0 gdy skalowanie nie ma sensu.
    /// Program NIGDY nie powiększa obrazu: materiał węższy lub równy celowi
    /// zostaje nietknięty. Decyduje szerokość PO CROPIE, bo to ona trafia
    /// do skalera - szerokość źródła przy przyciętych pionowych pasach
    /// prowadziłaby do powiększenia obrazu.
    /// </summary>
    public static int GetScaleWidth(int resolutionIndex, int widthAfterCrop)
    {
        IReadOnlyList<int> targets = Presets.ResolutionTargetWidths;
        if (resolutionIndex < 0 || resolutionIndex >= targets.Count) return 0;

        int target = targets[resolutionIndex];
        if (target <= 0) return 0;
        if (widthAfterCrop <= target) return 0;
        return target;
    }
}
