namespace Konwerteroinator.Core.Tools;

/// <summary>
/// IProgress, który wywołuje akcję od razu, w tym samym wątku. W przeciwieństwie
/// do Progress&lt;T&gt; nie przekazuje raportów na inny wątek, więc kolejność
/// zostaje zachowana. Służy do przepinania raportów jednego typu na inny
/// (np. ProcessProgress -> ConversionEvent).
/// </summary>
internal sealed class ActionProgress<T>(Action<T> action) : IProgress<T>
{
    public void Report(T value) => action(value);
}
