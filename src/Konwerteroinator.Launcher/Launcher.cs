// Program startowy wydania portable ("Konwerteroinator 3000.exe" w folderze głównym).
// Uruchamia Konwerteroinator.exe z podfolderu "Application data" i od razu się kończy.
//
// Celowo .NET Framework 4.8 i C# 5: ten framework jest w każdym Windows 10/11,
// a kompilator csc.exe razem z nim - plik ma kilka KB i nie potrzebuje .NET 10
// (właściwy program w podfolderze ma własne środowisko .NET). Kompiluje go
// scripts\make-portable.ps1; nie jest częścią rozwiązania Konwerteroinator.slnx.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("Konwerteroinator 3000")]
[assembly: AssemblyProduct("Konwerteroinator 3000")]

internal static class Launcher
{
    private const string ProgramFolder = "Application data";
    private const string ProgramExe = "Konwerteroinator.exe";

    [STAThread]
    private static int Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string programFolder = Path.Combine(root, ProgramFolder);
        string exe = Path.Combine(programFolder, ProgramExe);

        if (!File.Exists(exe))
        {
            bool polish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl";
            string text = polish
                ? "Nie znaleziono programu:\n" + exe + "\n\nFolder \"" + ProgramFolder + "\" musi leżeć obok tego pliku."
                : "Program not found:\n" + exe + "\n\nThe \"" + ProgramFolder + "\" folder must be next to this file.";
            MessageBox.Show(text, "Konwerteroinator 3000", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        // Folder roboczy procesu = folder programu; folder z filmami program
        // ustala sam (tryb portable - znacznik portable.txt obok Konwerteroinator.exe)
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = programFolder,
        };
        Process.Start(start);
        return 0;
    }
}
