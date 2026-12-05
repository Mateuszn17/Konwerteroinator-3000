using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Container;

/// <summary>
/// Odczyt i zapis planu kontenera (container.json w folderze roboczym filmu,
/// obok settings.txt). JSON, a nie klucze w settings.txt, bo nazwy ścieżek
/// mogą zawierać dowolne znaki, a ścieżek jest zmienna liczba.
/// </summary>
public static class ContainerPlanFile
{
    public const string FileName = "container.json";

    /// <summary>
    /// Nazwy pól w stylu snake_case (jak klucze settings.txt), polskie znaki
    /// zapisane wprost (a nie jako ę), wcięcia i końce linii Windows -
    /// plik da się czytać i poprawiać w Notatniku.
    /// </summary>
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NewLine = "\r\n",
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <exception cref="InvalidDataException">Brak pliku albo niepoprawna zawartość.</exception>
    public static ContainerPlan Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidDataException(string.Format(Strings.Error_ContainerPlanMissing, FileName));
        }

        try
        {
            ContainerPlan plan = JsonSerializer.Deserialize<ContainerPlan>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException(string.Format(Strings.Error_ContainerPlanInvalid, FileName, "null"));
            if (plan.Version > ContainerPlan.CurrentVersion)
            {
                throw new InvalidDataException(string.Format(Strings.Error_ContainerPlanInvalid, FileName, $"version {plan.Version}"));
            }
            return plan;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(string.Format(Strings.Error_ContainerPlanInvalid, FileName, ex.Message), ex);
        }
    }

    /// <summary>Zapis w UTF-8 bez BOM (zwyczajowy dla JSON).</summary>
    public static void Save(string path, ContainerPlan plan) =>
        File.WriteAllText(path, JsonSerializer.Serialize(plan, Options) + "\r\n",
                          new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    /// <summary>Tekst JSON planu - do porównań i testów.</summary>
    public static string Serialize(ContainerPlan plan) => JsonSerializer.Serialize(plan, Options);
}
