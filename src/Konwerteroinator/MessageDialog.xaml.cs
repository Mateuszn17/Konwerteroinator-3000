using System.Windows;
using System.Windows.Controls;
using Konwerteroinator.Core;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>
/// Okno komunikatu w motywie programu - zamiennik systemowego MessageBox,
/// którego wyglądu nie da się zmienić. Przyciski i wynik są te same co
/// w MessageBox (MessageBoxButton, MessageBoxResult), więc wywołania
/// wyglądają tak samo. Enter wybiera pierwszy przycisk, a Esc i zamknięcie
/// okna - odpowiedź bezpieczną (Anuluj albo Nie).
/// </summary>
public partial class MessageDialog : Window
{
    private MessageBoxResult _result;

    private MessageDialog(string text, string? title, MessageBoxButton buttons, MessageBoxImage icon,
                          IReadOnlyList<string>? labels = null)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);

        TxtHeader.Text = HeaderText(title, icon);
        TxtMessage.Text = text;
        TxtMessage.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        ShowIcon(icon);
        AddButtons(buttons, labels);
    }

    /// <summary>Pokazuje komunikat i czeka na odpowiedź - jak MessageBox.Show.</summary>
    /// <param name="owner">Okno, nad którym pojawi się komunikat; null = środek ekranu.</param>
    /// <param name="labels">
    /// Własne napisy przycisków w kolejności Tak, Nie, Anuluj (np. "Natychmiast",
    /// "Po bieżącym pliku", "Anuluj") - przycisk mówi wtedy sam, co zrobi.
    /// Wynik pozostaje ten sam (Yes, No, Cancel). null = napisy standardowe.
    /// </param>
    public static MessageBoxResult Show(Window? owner, string text, string? title = null,
                                        MessageBoxButton buttons = MessageBoxButton.OK,
                                        MessageBoxImage icon = MessageBoxImage.None,
                                        IReadOnlyList<string>? labels = null)
    {
        var dialog = new MessageDialog(text, title, buttons, icon, labels);
        return dialog.ShowFor(owner);
    }

    /// <summary>Podsumowanie pracy kolejki: kafle z liczbą sukcesów, błędów i czasem pracy.</summary>
    public static void ShowSummary(Window? owner, int succeeded, int failed, TimeSpan elapsed, string note)
    {
        var dialog = new MessageDialog(note, Strings.Summary_Title,
                                       MessageBoxButton.OK, failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        dialog.TxtSucceeded.Text = succeeded.ToString();
        dialog.TxtFailed.Text = failed.ToString();
        if (failed > 0) dialog.TxtFailed.Foreground = Anim.ToBrush("#EF4444");
        dialog.TxtElapsed.Text = DisplayFormat.Duration(elapsed);
        dialog.CardSummary.Visibility = Visibility.Visible;
        dialog.ShowFor(owner);
    }

    private MessageBoxResult ShowFor(Window? owner)
    {
        // Właściciel musi być już wyświetlony - przy błędzie w trakcie startu go jeszcze nie ma
        if (owner is { IsLoaded: true }) Owner = owner;
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        ShowDialog();
        return _result;
    }

    /// <summary>Tytuł okna jako nagłówek; bez własnego tytułu - nazwa rodzaju komunikatu.</summary>
    private static string HeaderText(string? title, MessageBoxImage icon)
    {
        if (!string.IsNullOrWhiteSpace(title) && title != AppInfo.Name) return title.ToUpperInvariant();
        return icon switch
        {
            MessageBoxImage.Error => Strings.Dialog_Header_Error,
            MessageBoxImage.Warning => Strings.Dialog_Header_Warning,
            MessageBoxImage.Question => Strings.Dialog_Header_Question,
            _ => Strings.Dialog_Header_Info,
        };
    }

    /// <summary>Okrągły znaczek przed nagłówkiem - czerwony dla błędów i ostrzeżeń, szary dla reszty.</summary>
    private void ShowIcon(MessageBoxImage icon)
    {
        (string glyph, string color)? badge = icon switch
        {
            MessageBoxImage.Error => ("×", "#EF4444"),
            MessageBoxImage.Warning => ("!", "#F87171"),
            MessageBoxImage.Question => ("?", "#A1A1AA"),
            MessageBoxImage.Information => ("i", "#A1A1AA"),
            _ => null,
        };
        if (badge is not var (glyph, color)) return;

        IconGlyph.Text = glyph;
        IconGlyph.Foreground = Anim.ToBrush(color);
        IconBadge.BorderBrush = Anim.ToBrush(color);
        IconBadge.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Przyciski w kolejności jak w Windows (Tak, Nie, Anuluj). Pierwszy jest
    /// wyróżniony i reaguje na Enter, a ostatni (bezpieczny) - na Esc.
    /// </summary>
    private void AddButtons(MessageBoxButton buttons, IReadOnlyList<string>? labels)
    {
        (MessageBoxResult Result, string Text)[] spec = buttons switch
        {
            MessageBoxButton.YesNo => [(MessageBoxResult.Yes, Strings.Dialog_Yes), (MessageBoxResult.No, Strings.Dialog_No)],
            MessageBoxButton.YesNoCancel => [(MessageBoxResult.Yes, Strings.Dialog_Yes), (MessageBoxResult.No, Strings.Dialog_No),
                                             (MessageBoxResult.Cancel, Strings.Dialog_Cancel)],
            MessageBoxButton.OKCancel => [(MessageBoxResult.OK, Strings.Dialog_OK), (MessageBoxResult.Cancel, Strings.Dialog_Cancel)],
            _ => [(MessageBoxResult.OK, Strings.Dialog_OK)],
        };

        if (labels is not null)
        {
            // Zła liczba napisów to błąd w kodzie wywołującym, a nie sytuacja do obsłużenia
            if (labels.Count != spec.Length)
            {
                throw new ArgumentException(
                    string.Format(Strings.Dialog_LabelCountMismatch, labels.Count, spec.Length), nameof(labels));
            }
            for (int i = 0; i < spec.Length; i++) spec[i].Text = labels[i];
        }

        // Zamknięcie okna krzyżykiem = odpowiedź bezpieczna
        _result = spec[^1].Result;

        for (int i = 0; i < spec.Length; i++)
        {
            MessageBoxResult result = spec[i].Result;
            var button = new Button
            {
                Content = spec[i].Text,
                MinWidth = 96,
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                Style = (Style)FindResource(i == 0 ? "BtnAccent" : "Btn"),
                IsDefault = i == 0,
                IsCancel = i == spec.Length - 1,
            };
            button.Click += (_, _) =>
            {
                _result = result;
                Close();
            };
            PnlButtons.Children.Add(button);
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // Fokus na pierwszym przycisku - Tab przechodzi dalej jak w oknach Windows
        if (PnlButtons.Children.Count > 0) PnlButtons.Children[0].Focus();
        Anim.FadeSlideIn((UIElement)Content, fromY: 8, ms: 220);
    }
}
