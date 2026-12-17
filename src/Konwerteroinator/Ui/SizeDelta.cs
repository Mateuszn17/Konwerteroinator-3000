using System.Windows.Media;
using Konwerteroinator.Core;

namespace Konwerteroinator.Ui;

/// <summary>
/// Zmiana rozmiaru do pokazania w tabelach (test rozmiaru, PRZEKONWERTOWANE):
/// "▼ −53%" i "−7,11 GB". Wzrost jest czerwony, spadek w kolorze zwykłego tekstu.
/// </summary>
/// <param name="Before">Rozmiar przed w bajtach; null = nieznany.</param>
/// <param name="After">Rozmiar po w bajtach; null = nieznany.</param>
internal readonly record struct SizeDelta(long? Before, long? After)
{
    private static readonly Brush GrowsBrush = Anim.ToBrush("#F87171");
    private static readonly Brush NormalBrush = Anim.ToBrush("#EAEAEA");

    /// <summary>Różnica w bajtach; null, gdy któregoś rozmiaru nie ma.</summary>
    public long? Bytes => Before > 0 ? After - Before : null;

    public string PercentText
    {
        get
        {
            if (Bytes is not long bytes || Before is not long before) return DisplayFormat.Unknown;
            double percent = Math.Round(bytes * 100.0 / before);
            return percent > 0 ? $"▲ +{percent:N0}%" : percent < 0 ? $"▼ −{-percent:N0}%" : "0%";
        }
    }

    public string BytesText => Bytes switch
    {
        null => DisplayFormat.Unknown,
        0 => DisplayFormat.Size(0),
        long b => (b > 0 ? "+" : "−") + DisplayFormat.Size(Math.Abs(b)),
    };

    public Brush Brush => Bytes > 0 ? GrowsBrush : NormalBrush;
}
