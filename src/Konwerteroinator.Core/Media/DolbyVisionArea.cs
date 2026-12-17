using System.Text.Json;
using System.Text.Json.Nodes;
using Konwerteroinator.Core.Settings;

namespace Konwerteroinator.Core.Media;

/// <summary>
/// Aktywny obszar obrazu w metadanych Dolby Vision (poziom 5): ile pikseli od każdego
/// brzegu nie jest obrazem filmu. Liczby odnoszą się do rozmiaru klatki źródła, więc po
/// przycięciu albo zmniejszeniu obrazu trzeba je przeliczyć - inaczej telewizor odcina
/// nieistniejące już brzegi i pokazuje sam środek filmu (804 linie z opisem 276 + 276
/// to tylko 252 linie "obrazu").
/// <para>
/// Przeliczanie działa na pliku JSON, który dovi_tool zapisuje poleceniem
/// <c>export -d level5</c> i w tej samej postaci przyjmuje do edycji. Obszar może się
/// zmieniać w trakcie filmu (np. sceny IMAX) - każdy wariant to osobny wpis "presets".
/// </para>
/// </summary>
/// <param name="FrameWidth">Szerokość klatki źródła.</param>
/// <param name="FrameHeight">Wysokość klatki źródła.</param>
/// <param name="Crop">Piksele odcięte od każdego brzegu.</param>
/// <param name="Scale">Skala po przycięciu, np. 0,5 dla 4K → Full HD; 1 = bez skalowania.</param>
public sealed record DolbyVisionArea(int FrameWidth, int FrameHeight, StreamCrop Crop, double Scale)
{
    /// <summary>Kadr i rozmiar bez zmian - metadane źródła dalej pasują do obrazu.</summary>
    public bool IsUnchanged => Crop.IsEmpty && Scale == 1;

    /// <summary>Przeliczenie dla kodowania: filtr crop ffmpeg, potem zmniejszenie do podanej szerokości.</summary>
    /// <param name="scaleWidth">Szerokość po skalowaniu; 0 = bez skalowania.</param>
    public static DolbyVisionArea ForEncoding(MediaAnalysis media, string crop, int scaleWidth)
    {
        int width = media.Width, height = media.Height;
        if (!CropSize.TryParse(crop, out CropSize size)) size = new CropSize(width, height);

        // ffmpeg środkuje kadr i zaokrągla lewy górny róg w dół do parzystego (kolor 4:2:0)
        (int x, int y) = size.CenteredIn(width, height);
        x -= x % 2;
        y -= y % 2;
        var edges = new StreamCrop(x, y, Math.Max(0, width - size.Width - x), Math.Max(0, height - size.Height - y));
        return new DolbyVisionArea(width, height, edges, scaleWidth > 0 ? (double)scaleWidth / size.Width : 1);
    }

    /// <summary>Przeliczenie dla przycięcia bez kodowania.</summary>
    public static DolbyVisionArea ForStreamCrop(MediaAnalysis media, StreamCrop crop) => new(media.Width, media.Height, crop, 1);

    /// <summary>Wynik przeliczenia: plik edycji dla dovi_tool i opis zmian do dziennika.</summary>
    /// <param name="EditorJson">Zawartość pliku dla <c>dovi_tool editor --json</c>.</param>
    /// <param name="Changes">Każdy wariant obszaru: było → jest (bez powtórzeń).</param>
    public sealed record Result(string EditorJson, IReadOnlyList<(StreamCrop Before, StreamCrop After)> Changes);

    /// <summary>
    /// Przelicza plik z <c>dovi_tool export -d level5</c>; null = żadna liczba się nie zmienia.
    /// </summary>
    /// <exception cref="InvalidDataException">Plik ma inną budowę, niż zapisuje dovi_tool.</exception>
    public Result? Convert(string exportedJson)
    {
        try
        {
            JsonNode area = JsonNode.Parse(exportedJson)!;
            var changes = new List<(StreamCrop, StreamCrop)>();

            foreach (JsonNode? preset in area["presets"]!.AsArray())
            {
                var before = new StreamCrop((int)preset!["left"]!, (int)preset["top"]!, (int)preset["right"]!, (int)preset["bottom"]!);
                StreamCrop after = Convert(before);
                if (after == before) continue;

                changes.Add((before, after));
                (preset["left"], preset["top"], preset["right"], preset["bottom"]) = (after.Left, after.Top, after.Right, after.Bottom);
            }
            if (changes.Count == 0) return null;

            // "crop": true w eksporcie kazałoby edytorowi najpierw wyzerować wszystko - potrzebne są same wpisy
            area["crop"] = false;
            var editor = new JsonObject { ["active_area"] = area.DeepClone() };
            return new Result(editor.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), [.. changes.Distinct()]);
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    /// <summary>Brzegi jednego wariantu w nowym obrazie.</summary>
    private StreamCrop Convert(StreamCrop area)
    {
        // Opis, który już w źródle nie zostawia miejsca na obraz, jest błędny - lepiej pokazać całość
        if (area.Left + area.Right >= FrameWidth || area.Top + area.Bottom >= FrameHeight) return new StreamCrop(0, 0, 0, 0);

        return new StreamCrop(Edge(area.Left, Crop.Left), Edge(area.Top, Crop.Top),
                              Edge(area.Right, Crop.Right), Edge(area.Bottom, Crop.Bottom));

        // Zaokrąglanie w dół: obszar może być o piksel za duży, ale nigdy nie odcina obrazu
        int Edge(int before, int cut) => (int)Math.Floor(Math.Max(0, before - cut) * Scale);
    }
}
