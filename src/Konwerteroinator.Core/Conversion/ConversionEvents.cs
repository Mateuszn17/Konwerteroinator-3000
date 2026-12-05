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

/// <summary>Bieżący krok: numer 1-10 (0 = poza krokami) i opis do paska stanu.</summary>
public sealed record StepEvent(int Step, string Text) : ConversionEvent;

/// <summary>Postęp pracującego narzędzia.</summary>
public sealed record ProgressEvent(ProcessProgress Progress) : ConversionEvent;

/// <summary>Kolejka faktycznie stoi w pauzie (true) albo ruszyła dalej (false).</summary>
public sealed record PauseEvent(bool IsPaused) : ConversionEvent;
