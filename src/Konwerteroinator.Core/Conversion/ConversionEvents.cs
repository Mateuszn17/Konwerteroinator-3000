using Konwerteroinator.Core.Tools;

namespace Konwerteroinator.Core.Conversion;

/// <summary>Rodzaj wpisu w dzienniku - okno koloruje wpisy według niego.</summary>
public enum LogKind
{
    Info,
    /// <summary>Nagłówek pliku / kolejki.</summary>
    Head,
    /// <summary>Start kroku pipeline'u.</summary>
    Step,
    /// <summary>Krok pominięty, bo jego wynik już istnieje (wznowienie).</summary>
    Skip,
    Warning,
    Error,
    Ok,
    /// <summary>Komunikat narzędzia zewnętrznego (mkvmerge, dovi_tool...).</summary>
    Tool,
}

/// <summary>
/// Etap pracy nad jednym filmem - okno pokazuje każdy jako osobny chip,
/// w kolejności wykonywania. Kroki [8] (zmiana nazwy pliku) i [10] (sprzątanie)
/// trwają chwilę i nie mają własnego etapu.
/// </summary>
public enum ConversionStage
{
    /// <summary>Krok 0: MediaInfo, plan kontenera.</summary>
    Analysis,
    /// <summary>[1] Wyjęcie oryginalnego HEVC (tylko Dolby Vision / HDR10+).</summary>
    ExtractSource,
    /// <summary>[2] Metadane Dolby Vision (RPU).</summary>
    DolbyVisionMetadata,
    /// <summary>[3] Metadane HDR10+ (JSON).</summary>
    Hdr10PlusMetadata,
    /// <summary>[4] Transkodowanie - najdłuższy etap.</summary>
    Encode,
    /// <summary>[5] Wyjęcie przetranskodowanego HEVC.</summary>
    ExtractEncoded,
    /// <summary>[6] Wstrzyknięcie Dolby Vision.</summary>
    InjectDolbyVision,
    /// <summary>[7] Wstrzyknięcie HDR10+.</summary>
    InjectHdr10Plus,
    /// <summary>[9] przed muxem: czasy klatek źródła i start obrazu względem dźwięku.</summary>
    FrameTiming,
    /// <summary>[9] mkvmerge.</summary>
    Mux,
    /// <summary>[9] po muxie: kontrola synchronizacji klatka po klatce i dźwięku.</summary>
    SyncCheck,
    /// <summary>[9] na końcu: opis pliku (metadane) dla właściwości pliku w Windows.</summary>
    FileTags,
}

/// <summary>
/// Zdarzenie z przebiegu konwersji. Wszystkie płyną jednym kanałem
/// (IProgress&lt;ConversionEvent&gt;), więc okno dostaje je w tej samej
/// kolejności, w jakiej zaszły, i rozpoznaje typ przez dopasowanie wzorca:
/// <c>switch (e) { case LogEvent log: ... }</c>.
/// </summary>
public abstract record ConversionEvent;

/// <summary>Wpis do dziennika.</summary>
public sealed record LogEvent(LogKind Kind, string Text) : ConversionEvent;

/// <summary>Liczniki kolejki.</summary>
public sealed record QueueEvent(int Total, int Processed, int Succeeded, int Failed) : ConversionEvent;

/// <summary>Przejście do kolejnego filmu (jeszcze przed ewentualną pauzą).</summary>
public sealed record FileEvent(VideoFile File) : ConversionEvent;

/// <summary>Etapy, przez które przejdzie bieżący film (znane po analizie pliku), w kolejności.</summary>
public sealed record StagesEvent(IReadOnlyList<ConversionStage> Stages, StageDetails Details) : ConversionEvent;

/// <summary>Rozmiar obrazu filmu zmienia się w trakcie - okno zapamiętuje fragmenty do podglądu w KADRZE.</summary>
public sealed record FrameSizesEvent(VideoFile File, Media.FrameSizes Sizes) : ConversionEvent;

/// <summary>Szczegóły pracy nad filmem, od których zależy wygląd etapów w oknie (animacja, opis).</summary>
/// <param name="UsesGpu">Kodowanie przez NVENC; false = x265.</param>
/// <param name="Denoise">Odszumianie (filtr hqdn3d) przed kodowaniem.</param>
/// <param name="DvSourceProfile">
/// Profil Dolby Vision źródła (np. "7"), gdy metadane są konwertowane do profilu 8.1; null = bez konwersji.
/// </param>
/// <param name="IsCopy">Tryb bez kodowania - te same etapy robią wtedy co innego (np. przepisanie obrazu z nowym kadrem).</param>
public sealed record StageDetails(bool UsesGpu, bool Denoise, string? DvSourceProfile, bool IsCopy = false);

/// <summary>
/// Bieżący krok: numer 1-10 (0 = poza krokami), opis do paska stanu i etap;
/// <paramref name="Stage"/> = null - etap się nie zmienia (krótkie kroki bez własnego etapu).
/// </summary>
public sealed record StepEvent(int Step, string Text, ConversionStage? Stage = null) : ConversionEvent;

/// <summary>
/// Etap się skończył, a następny zacznie się po <paramref name="Duration"/> - przerwa,
/// żeby przy krótkich plikach etapy nie migały (okno wygasza w niej animację etapu).
/// </summary>
public sealed record StageWaitEvent(TimeSpan Duration) : ConversionEvent;

/// <summary>Postęp pracującego narzędzia.</summary>
public sealed record ProgressEvent(ProcessProgress Progress) : ConversionEvent;

/// <summary>Kolejka faktycznie stoi w pauzie (true) albo ruszyła dalej (false).</summary>
public sealed record PauseEvent(bool IsPaused) : ConversionEvent;
