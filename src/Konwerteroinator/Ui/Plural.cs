using Konwerteroinator.Localization;

namespace Konwerteroinator.Ui;

/// <summary>Liczba z rzeczownikiem w bieżącym języku: 1 plik, 2 pliki, 5 plików / 1 file, 5 files.</summary>
internal static class Plural
{
    public static string Files(int n) =>
        $"{n} {Plurals.Choose(n, Strings.Plural_File_One, Strings.Plural_File_Few, Strings.Plural_File_Many)}";
}
