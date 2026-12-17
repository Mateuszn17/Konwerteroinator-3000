using System.Globalization;
using System.Text;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Settings;

/// <summary>
/// Odczyt i zapis settings.txt (format klucz=wartość, jedna para w linii).
/// Plik leży w folderze roboczym każdego filmu i oznacza, że film jest
/// gotowy do konwersji. Plan kontenera (container=1) leży obok, w container.json.
/// </summary>
public static class SettingsFile
{
    public const string FileName = "settings.txt";

    // Nazwy kluczy w jednym miejscu - bez literówek rozsianych po kodzie
    private const string KeyVersion = "settings_version";
    private const string KeyMode = "mode";
    private const string KeyCrf = "crf";
    private const string KeyPreset = "preset";
    private const string KeyGpu = "gpu";
    private const string KeyDenoise = "denoise";
    private const string KeyDeinterlace = "deinterlace";
    private const string KeyResolution = "resolution";
    private const string KeyVbv = "vbv_protection";
    private const string KeySizeLimit = "size_limit";
    private const string KeyCrop = "crop";
    private const string KeyContainer = "container";

    /// <summary>
    /// Wczytuje plik i zwraca gotowe ustawienia. Brakujące klucze dostają
    /// wartości domyślne.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// Plik bez klucza settings_version - starszy, nieobsługiwany format - albo
    /// brakujący lub uszkodzony container.json przy container=1.
    /// </exception>
    public static ConversionSettings Load(string path)
    {
        Dictionary<string, string> raw = ReadRaw(path);

        // Starszy format miał inne znaczenie liczb (np. tryb 2 = limit
        // rozmiaru, rozdzielczość 0 = Full HD). Odczytany po nowemu dałby
        // po cichu inne ustawienia, niż wybrał użytkownik - lepiej odmówić.
        if (!raw.ContainsKey(KeyVersion))
        {
            throw new InvalidDataException(string.Format(Strings.Error_SettingsOld, FileName));
        }

        ConversionSettings settings = FromDictionary(raw);
        return UsesContainerPlan(raw)
            ? settings with { Container = ContainerPlanFile.Load(ContainerPlanPath(path)) }
            : settings;
    }

    /// <summary>Plik planu kontenera należący do danego settings.txt (ten sam folder).</summary>
    public static string ContainerPlanPath(string settingsPath) =>
        Path.Combine(Path.GetDirectoryName(settingsPath) ?? "", ContainerPlanFile.FileName);

    /// <summary>container=1: zawartość wyniku według container.json. Brak klucza = bez zmian.</summary>
    private static bool UsesContainerPlan(IReadOnlyDictionary<string, string> raw) => Int(raw, KeyContainer, 0) != 0;

    /// <summary>
    /// Surowe pary klucz=wartość. Brak pliku = pusty słownik.
    /// Wielkość liter w kluczach nie ma znaczenia.
    /// </summary>
    public static Dictionary<string, string> ReadRaw(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;

        foreach (string rawLine in File.ReadAllLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            int idx = line.IndexOf('=');
            if (idx < 1) continue;   // brak '=' albo pusty klucz

            // line[..idx] to fragment od początku do idx (bez znaku '=')
            result[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        return result;
    }

    /// <summary>
    /// Zamiana surowych wartości na ustawienia. Każdy brakujący klucz dostaje
    /// wartość domyślną z <see cref="ConversionSettings"/>.
    /// </summary>
    public static ConversionSettings FromDictionary(IReadOnlyDictionary<string, string> s)
    {
        var defaults = new ConversionSettings();

        return new ConversionSettings
        {
            Mode = Int(s, KeyMode, 0) switch
            {
                0 => ConversionMode.Quality,
                2 => ConversionMode.Copy,
                _ => ConversionMode.Size,
            },
            Crop = s.GetValueOrDefault(KeyCrop, defaults.Crop),
            Crf = Int(s, KeyCrf, defaults.Crf),
            PresetIndex = Int(s, KeyPreset, defaults.PresetIndex),
            UseGpu = s.TryGetValue(KeyGpu, out string? gpu) && gpu.Equals("true", StringComparison.OrdinalIgnoreCase),
            DenoiseIndex = Int(s, KeyDenoise, defaults.DenoiseIndex),
            Deinterlace = Int(s, KeyDeinterlace, 0) switch
            {
                1 => DeinterlaceMode.Always,
                2 => DeinterlaceMode.Never,
                _ => DeinterlaceMode.Auto,
            },
            ResolutionIndex = Int(s, KeyResolution, defaults.ResolutionIndex),
            VbvProtectionIndex = Int(s, KeyVbv, defaults.VbvProtectionIndex),
            SizeLimitGiBPerHour = s.TryGetValue(KeySizeLimit, out string? limit)
                ? InvariantNumber.ParseOrDefault(limit, defaults.SizeLimitGiBPerHour)
                : defaults.SizeLimitGiBPerHour,
        };
    }

    /// <summary>
    /// Zapis: klucze alfabetycznie, UTF-8 z BOM, końce linii Windows (CRLF).
    /// Plan kontenera trafia do container.json obok; bez planu stary
    /// container.json jest usuwany, żeby nie został po zmianie decyzji.
    /// </summary>
    public static void Save(string path, ConversionSettings settings)
    {
        string planPath = ContainerPlanPath(path);
        if (settings.Container is ContainerPlan plan) ContainerPlanFile.Save(planPath, plan);
        else File.Delete(planPath);   // brak pliku to nie błąd

        // SortedDictionary sam trzyma klucze w kolejności alfabetycznej
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [KeyVersion] = ConversionSettings.SchemaVersion.ToString(CultureInfo.InvariantCulture),
            [KeyMode] = ((int)settings.Mode).ToString(CultureInfo.InvariantCulture),
            [KeyCrf] = settings.Crf.ToString(CultureInfo.InvariantCulture),
            [KeyPreset] = settings.PresetIndex.ToString(CultureInfo.InvariantCulture),
            [KeyGpu] = settings.UseGpu ? "true" : "false",
            [KeyDenoise] = settings.DenoiseIndex.ToString(CultureInfo.InvariantCulture),
            [KeyDeinterlace] = ((int)settings.Deinterlace).ToString(CultureInfo.InvariantCulture),
            [KeyResolution] = settings.ResolutionIndex.ToString(CultureInfo.InvariantCulture),
            [KeyVbv] = settings.VbvProtectionIndex.ToString(CultureInfo.InvariantCulture),
            [KeySizeLimit] = InvariantNumber.Format(settings.SizeLimitGiBPerHour),
            [KeyCrop] = settings.Crop,
            [KeyContainer] = settings.Container is null ? "0" : "1",
        };

        var sb = new StringBuilder();
        foreach ((string key, string value) in values)
        {
            sb.Append(key).Append('=').Append(value).Append("\r\n");
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    // ---------------------------------------------------------------------
    //  Pomocnicze
    // ---------------------------------------------------------------------

    private static int Int(IReadOnlyDictionary<string, string> s, string key, int fallback) =>
        s.TryGetValue(key, out string? value) ? ParseIntLenient(value, key) : fallback;

    /// <summary>
    /// Liczba całkowita z tekstu, wyrozumiała dla ręcznych edycji pliku:
    /// pusty tekst daje 0, ułamek jest zaokrąglany do najbliższej parzystej
    /// ("2.5" -> 2, "3.5" -> 4), a przecinek tysięcy jest pomijany ("1,000" -> 1000).
    /// Zwykły int.Parse odrzuciłby wszystkie trzy przypadki.
    /// </summary>
    internal static int ParseIntLenient(string value, string key)
    {
        string t = value.Trim();
        if (t.Length == 0) return 0;

        if (int.TryParse(t, NumberStyles.Integer | NumberStyles.AllowThousands,
                         CultureInfo.InvariantCulture, out int i))
            return i;

        if (double.TryParse(t, NumberStyles.Float | NumberStyles.AllowThousands,
                            CultureInfo.InvariantCulture, out double d)
            && d >= int.MinValue && d <= int.MaxValue)
            return (int)Math.Round(d, MidpointRounding.ToEven);

        throw new FormatException(string.Format(Strings.Error_SettingsNotNumber, FileName, key, value));
    }
}
