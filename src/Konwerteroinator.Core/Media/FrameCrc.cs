using System.Globalization;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Media;

/// <summary>Pakiet z listy ffmpeg framecrc.</summary>
/// <param name="Stream">Numer strumienia na liście (kolejność -map).</param>
/// <param name="TimeMs">Czas wyświetlenia w ms (pts × jednostka czasu strumienia).</param>
/// <param name="Pts">Czas wyświetlenia w jednostkach strumienia (liczba całkowita, bez zaokrągleń).</param>
/// <param name="Size">Rozmiar pakietu w bajtach.</param>
/// <param name="Crc">Suma kontrolna danych pakietu, np. "0x18c4e3e7".</param>
/// <param name="IsDiscarded">
/// Pakiet do odrzucenia po dekodowaniu (flaga 0x4) - np. klatki przed początkiem
/// listy edycji MP4. Jest w pliku, ale odtwarzacz go nie pokazuje.
/// </param>
public sealed record FrameCrcPacket(int Stream, double TimeMs, long Pts, long Size, string Crc, bool IsDiscarded)
{
    /// <summary>Ten sam pakiet danych (rozmiar i suma kontrolna) - niezależnie od czasu.</summary>
    public bool HasSameData(FrameCrcPacket other) => Size == other.Size && Crc == other.Crc;
}

/// <summary>
/// Lista pakietów zapisana przez ffmpeg w formacie framecrc (<c>-c copy -f framecrc</c>):
/// nagłówki "#tb N: 1/1000" (jednostka czasu strumienia N), potem po linii na pakiet:
/// "strumień, dts, pts, czas trwania, rozmiar, suma kontrolna[, F=0xflagi]". Pakiety
/// są kopiowane bez dekodowania, więc lista powstaje tak szybko, jak da się czytać plik.
/// </summary>
public static class FrameCrc
{
    /// <summary>AV_PKT_FLAG_DISCARD - pakiet do odrzucenia po dekodowaniu.</summary>
    private const int DiscardFlag = 0x4;

    /// <summary>Jednostki czasu strumieni w ms (z nagłówków "#tb").</summary>
    public static IReadOnlyDictionary<int, double> TimeUnits(IEnumerable<string> lines)
    {
        var units = new Dictionary<int, double>();
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (!line.StartsWith("#tb ", StringComparison.Ordinal)) continue;

            // "#tb 0: 1/58859"
            string[] parts = line[4..].Split(':', 2);
            string[] fraction = parts.Length == 2 ? parts[1].Split('/') : [];
            if (fraction.Length == 2
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int stream)
                && long.TryParse(fraction[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long num)
                && long.TryParse(fraction[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long den)
                && num > 0 && den > 0)
            {
                units[stream] = num * 1000.0 / den;
            }
        }
        return units;
    }

    /// <summary>Wszystkie pakiety z listy, w kolejności zapisu (dekodowania).</summary>
    /// <exception cref="InvalidDataException">Pakiet bez czasu wyświetlenia albo nieczytelna linia.</exception>
    public static List<FrameCrcPacket> Parse(IReadOnlyList<string> lines)
    {
        IReadOnlyDictionary<int, double> units = TimeUnits(lines);
        var packets = new List<FrameCrcPacket>();

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            // "0,      -7000,      -7000,     1000,   203646, 0x18c4e3e7, F=0x5"
            string[] f = line.Split(',');
            if (f.Length < 6
                || !int.TryParse(f[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int stream)
                || !long.TryParse(f[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long pts)
                || pts == long.MinValue   // AV_NOPTS_VALUE - pakiet bez czasu wyświetlenia
                || !long.TryParse(f[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long size))
            {
                throw new InvalidDataException(string.Format(Strings.Error_TimestampsUnreadable, line));
            }

            int flags = 0;
            foreach (string extra in f.Skip(6))
            {
                string field = extra.Trim();
                if (field.StartsWith("F=0x", StringComparison.Ordinal))
                {
                    int.TryParse(field[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out flags);
                }
            }

            double unitMs = units.TryGetValue(stream, out double u) ? u : 1.0;   // bez nagłówka: ms (Matroska)
            packets.Add(new FrameCrcPacket(stream, pts * unitMs, pts, size, f[5].Trim(), (flags & DiscardFlag) != 0));
        }
        return packets;
    }
}
