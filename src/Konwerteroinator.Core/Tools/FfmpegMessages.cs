using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Tools;

/// <summary>
/// Komunikaty ffmpeg, które trzeba wyjaśnić użytkownikowi: błędy odczytu obrazu (praca idzie wtedy
/// dalej, a ffmpeg kończy się powodzeniem) i zmiana rozmiaru obrazu w trakcie filmu.
/// </summary>
public static class FfmpegMessages
{
    // "[hevc @ 0000017e...] PPS changed between slices."
    private static readonly Regex DecoderLine = new(@"^\[(?:hevc|h264|mpeg2video|mpeg4|vc1|vp9|av1|libdav1d)\s@\s[^\]]+\]\s*(?<text>.+?)\s*$");
    private static readonly Regex RepeatedLine = new(@"^\s*Last message repeated (?<n>\d+) times?");

    /// <summary>
    /// Błędy dekodera w dzienniku ffmpeg: ile ich było i jak brzmiały (bez powtórzeń).
    /// Oznaczają uszkodzone miejsca źródła - obraz może mieć tam zakłócenia.
    /// </summary>
    public static (int Count, IReadOnlyList<string> Texts) DecoderErrors(string ffmpegLog)
    {
        int count = 0;
        bool previousMatched = false;
        var texts = new List<string>();
        foreach (string line in ffmpegLog.Split('\n'))
        {
            if (DecoderLine.Match(line) is { Success: true } m)
            {
                count++;
                previousMatched = true;
                string text = m.Groups["text"].Value;
                if (!texts.Contains(text)) texts.Add(text);
            }
            else if (RepeatedLine.Match(line) is { Success: true } r)
            {
                if (previousMatched) count += int.Parse(r.Groups["n"].Value, CultureInfo.InvariantCulture);
            }
            else
            {
                previousMatched = false;
            }
        }
        return (count, texts);
    }

    /// <summary>Wyjaśnienie błędu, którym ffmpeg zakończył pracę; null = komunikat nie wymaga tłumaczenia.</summary>
    public static string? Explain(string ffmpegLog) =>
        ffmpegLog.Contains("Error reinitializing filters", StringComparison.Ordinal) ? Strings.Error_FrameSizeChanged : null;
}
