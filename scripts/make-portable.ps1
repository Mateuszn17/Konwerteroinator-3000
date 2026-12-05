<#
.SYNOPSIS
    Buduje wydanie portable Konwerteroinatora 3000 w folderze Wydania\.

.DESCRIPTION
    Wynik:

      Wydania\Konwerteroinator 3000\
          Konwerteroinator 3000.exe   program startowy (src\Konwerteroinator.Launcher, .NET Framework 4.8)
          Application data\           program: .NET 10 self-contained (win-x64, bez instalowania .NET),
                                      tools\ (ffmpeg, mkvmerge, MediaInfo, dovi_tool, hdr10plus_tool),
                                      pl\ (polskie teksty), portable.txt (znacznik trybu portable)

    Filmy do konwersji wrzuca się do folderu "Konwerteroinator 3000" - program po uruchomieniu
    pracuje w folderze, z którego go uruchomiono (Ui\PortableMode.cs).

    Folder "Application data" jest budowany od zera; pozostałe pliki folderu głównego (np. filmy)
    zostają. Przy pierwszym budowaniu dotnet pobiera z nuget.org pakiety środowiska .NET dla win-x64.

.PARAMETER Dotnet
    Ścieżka do dotnet.exe (domyślnie "dotnet" z PATH).

.PARAMETER NuGetPackages
    Folder na pakiety NuGet (zmienna NUGET_PACKAGES); pusty = domyślny w profilu użytkownika.

.EXAMPLE
    .\scripts\make-portable.ps1

.EXAMPLE
    .\scripts\make-portable.ps1 -Dotnet D:\Tools\dotnet\dotnet.exe -NuGetPackages D:\Tools\nuget
#>
param(
    [string]$Dotnet = "dotnet",
    [string]$NuGetPackages = ""
)

$ErrorActionPreference = "Stop"

$Root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$AppName = "Konwerteroinator 3000"
$ProgramFolderName = "Application data"        # ta sama nazwa w src\Konwerteroinator.Launcher\Launcher.cs
$Release = Join-Path $Root "Wydania\$AppName"
$ProgramDir = Join-Path $Release $ProgramFolderName
$Csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path -LiteralPath $Csc)) { throw "Brak kompilatora .NET Framework: $Csc" }
if ($NuGetPackages) { $env:NUGET_PACKAGES = $NuGetPackages }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

# --- 1. Program: .NET 10 self-contained -----------------------------------------

if (Test-Path -LiteralPath $ProgramDir) { Remove-Item -LiteralPath $ProgramDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $ProgramDir | Out-Null

# DebugType=None - bez plików .pdb (do wydania niepotrzebne)
& $Dotnet publish (Join-Path $Root "src\Konwerteroinator\Konwerteroinator.csproj") `
    -c Release -r win-x64 --self-contained true -o $ProgramDir `
    -p:DebugType=None -p:DebugSymbols=false -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish zakończył się kodem $LASTEXITCODE" }

foreach ($required in "Konwerteroinator.exe", "tools\ffmpeg.exe", "tools\mkvmerge.exe", "pl\Konwerteroinator.Localization.resources.dll") {
    if (-not (Test-Path -LiteralPath (Join-Path $ProgramDir $required))) { throw "Brak w wydaniu: $required" }
}

# --- 2. Znacznik trybu portable ------------------------------------------------

$marker = "Wydanie portable programu $AppName.`r`n" +
          "Folderem roboczym jest folder nadrzędny - tam wrzuca się filmy do konwersji.`r`n" +
          "Ustawienia programu (język) są zapisywane w tym folderze.`r`n"
[IO.File]::WriteAllText((Join-Path $ProgramDir "portable.txt"), $marker, (New-Object Text.UTF8Encoding($true)))

# --- 3. Program startowy w folderze głównym ------------------------------------

$launcher = Join-Path $Release "$AppName.exe"
& $Csc /nologo /target:winexe /optimize+ `
    "/win32icon:$Root\src\Konwerteroinator\Assets\Konwerteroinator.ico" `
    /reference:System.Windows.Forms.dll `
    "/out:$launcher" `
    "$Root\src\Konwerteroinator.Launcher\Launcher.cs"
if ($LASTEXITCODE -ne 0) { throw "csc zakończył się kodem $LASTEXITCODE" }

$sizeMb = (Get-ChildItem -LiteralPath $Release -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("Gotowe: {0} ({1:N0} MB)" -f $Release, $sizeMb)
