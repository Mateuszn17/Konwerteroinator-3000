using System.Text.Json;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Media;

/// <summary>
/// Jedna ścieżka z raportu MediaInfo (General, Video, Audio, Text...)
/// jako pary nazwa pola -> wartość tekstowa.
/// </summary>
internal sealed class MediaInfoTrack
{
    private readonly Dictionary<string, string> _fields;

    /// <summary>Rodzaj ścieżki z pola "@type", np. "Video".</summary>
    public string Type { get; }

    private MediaInfoTrack(string type, Dictionary<string, string> fields)
    {
        Type = type;
        _fields = fields;
    }

    /// <summary>Wartość pola; null, gdy MediaInfo go nie podał.</summary>
    public string? Get(string name) => _fields.TryGetValue(name, out string? value) ? value : null;

    /// <summary>
    /// Wszystkie ścieżki z JSON-a zwróconego przez "MediaInfo --Output=JSON".
    /// Struktura: { "media": { "track": [ { "@type": "General", ... }, ... ] } }
    /// </summary>
    public static List<MediaInfoTrack> ParseAll(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("media", out JsonElement media) || media.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(Strings.Error_MediaInfoUnrecognized);
        }

        var tracks = new List<MediaInfoTrack>();
        if (!media.TryGetProperty("track", out JsonElement trackElement)) return tracks;

        // Zwykle tablica; na wszelki wypadek obsługujemy też pojedynczy obiekt
        IEnumerable<JsonElement> items = trackElement.ValueKind == JsonValueKind.Array
            ? trackElement.EnumerateArray()
            : [trackElement];

        foreach (JsonElement item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            // Nazwy pól bez rozróżniania wielkości liter
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty prop in item.EnumerateObject())
            {
                string? value = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.Number => prop.Value.GetRawText(),
                    JsonValueKind.True => "True",
                    JsonValueKind.False => "False",
                    _ => null,   // obiekty zagnieżdżone (np. "extra") nie są nam potrzebne
                };
                if (value is not null) fields[prop.Name] = value;
            }

            tracks.Add(new MediaInfoTrack(fields.GetValueOrDefault("@type", ""), fields));
        }
        return tracks;
    }
}
