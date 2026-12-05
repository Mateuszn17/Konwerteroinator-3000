<#
.SYNOPSIS
    Generuje krótkie klipy testowe dla Konwerteroinatora 3000.

.DESCRIPTION
    Osiem klipów po 8 s (24 kl/s), każdy sprawdza inną ścieżkę programu:

      Gęś w kadrze (letterbox SDR).mkv   H.264 1080p z pasami 2.39:1 (crop 1920:800), AAC,
                                         napisy SRT UTF-8, polskie znaki w nazwie
      HDR10 4K.mkv                       HEVC 10 bit 3840x2160, HDR10 (ST 2086, MaxCLL 1000), AC-3
                                         - skalowanie do Full HD
      Przeplot 1080i.ts                  MPEG-2 25i (górne pole pierwsze) w TS, MP2
                                         - yadif i kontener Annex B
      DolbyVision P8.mkv                 HEVC 10 bit 1080p + RPU Dolby Vision profil 8.1, E-AC-3
      HDR10plus.mkv                      HEVC 10 bit 1080p + HDR10+ (dwie sceny), E-AC-3
      DV + HDR10plus.mkv                 oba rodzaje metadanych dynamicznych naraz
      Serial S01E01.mkv, S01E02.mkv      zakładka KONTENER: H.264 1080p, trzy ścieżki audio (AAC pol,
                                         AC-3 5.1 eng, E-AC-3 eng z nazwą), troje napisów (pol, pol
                                         wymuszone, eng), czcionka w załączniku, dwa rozdziały, tytuł.
                                         Oba odcinki mają ten sam układ ścieżek ("Zastosuj dla wszystkich").
      Serial S01E01.pl.ac3, .en.srt      pliki do dodania przyciskiem DODAJ PLIK... (język z nazwy)

    Obraz to wzorzec testsrc2 ffmpeg. Lewy, czerwony pas wzorca jest ciemny w luminancji
    (ok. 81 w 8 bit) - przy zbyt wysokim progu czerni cropdetect bierze go za czarny pas.

    Narzędzia (ffmpeg, dovi_tool, hdr10plus_tool, mkvmerge) są brane z folderu apps\ projektu.
    Program przy zapisie ustawień przenosi filmy do własnych podfolderów, a konwersja tworzy
    tam FINAL_*.mkv - przełącznik -Clean usuwa je, żeby wrócić do stanu "NOWY".

.PARAMETER OutDir
    Folder na klipy. Domyślnie Wideo\Konwerteroinator-test (systemowy folder Wideo).

.PARAMETER Clean
    Przed generowaniem usuwa z OutDir klipy testowe i ich foldery robocze (tylko te
    o nazwach klipów z tego skryptu - inne pliki zostają).

.EXAMPLE
    .\scripts\gen-test-clips.ps1

.EXAMPLE
    .\scripts\gen-test-clips.ps1 -Clean
#>
param(
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath("MyVideos")) "Konwerteroinator-test"),
    [switch]$Clean
)

$ErrorActionPreference = "Stop"

$Apps = Join-Path $PSScriptRoot "..\apps"
$Ffmpeg = Join-Path $Apps "ffmpeg.exe"
$DoviTool = Join-Path $Apps "dovi_tool.exe"
$Hdr10PlusTool = Join-Path $Apps "hdr10plus_tool.exe"
$Mkvmerge = Join-Path $Apps "mkvmerge.exe"

foreach ($tool in $Ffmpeg, $DoviTool, $Hdr10PlusTool, $Mkvmerge) {
    if (-not (Test-Path -LiteralPath $tool)) { throw "Brak narzędzia: $tool" }
}

$Clips = [ordered]@{
    Sdr        = "Gęś w kadrze (letterbox SDR).mkv"
    Hdr10      = "HDR10 4K.mkv"
    Interlaced = "Przeplot 1080i.ts"
    Dv         = "DolbyVision P8.mkv"
    Hdr10Plus  = "HDR10plus.mkv"
    DvHdr10Plus = "DV + HDR10plus.mkv"
    Episode1   = "Serial S01E01.mkv"
    Episode2   = "Serial S01E02.mkv"
}

# Pliki obok klipów, które nie są filmami (lista plików ich nie pokazuje)
$Extras = @("Serial S01E01.pl.ac3", "Serial S01E01.en.srt")
$Total = $Clips.Count

$Seconds = 8
$Fps = 24
$Frames = $Seconds * $Fps

# HDR10: BT.2020 + PQ, mastering display P3 1000 nit, MaxCLL 1000 / MaxFALL 400
$HdrParams = "hdr10=1:repeat-headers=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:" +
             "master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):" +
             "max-cll=1000,400:log-level=error"
$HdrTags = @("-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc")

$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Invoke-Tool([string]$Exe, [string[]]$Arguments, [int]$MaxExitCode = 0) {
    # Wyjście narzędzia pokazujemy tylko przy błędzie
    $output = & $Exe @Arguments
    if ($LASTEXITCODE -gt $MaxExitCode) {
        $output | Write-Host
        throw "$([IO.Path]::GetFileName($Exe)) zakończył się kodem $LASTEXITCODE"
    }
}

function Invoke-Ffmpeg([string[]]$Arguments) {
    Invoke-Tool $Ffmpeg (@("-hide_banner", "-loglevel", "error", "-y") + $Arguments)
}

# --- Sprzątanie poprzednich testów -------------------------------------------

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

if ($Clean) {
    foreach ($name in $Clips.Values) {
        $clip = Join-Path $OutDir $name
        $workDir = Join-Path $OutDir ([IO.Path]::GetFileNameWithoutExtension($name))
        if (Test-Path -LiteralPath $clip) { Remove-Item -LiteralPath $clip -Force }
        if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force }
    }
    foreach ($name in $Extras) {
        $extra = Join-Path $OutDir $name
        if (Test-Path -LiteralPath $extra) { Remove-Item -LiteralPath $extra -Force }
    }
    Write-Host "Usunięto poprzednie klipy testowe i ich foldery robocze."
}

$Work = Join-Path ([IO.Path]::GetTempPath()) "konw3000-test-clips"
New-Item -ItemType Directory -Force -Path $Work | Out-Null

try {
    # --- 1. SDR z letterboxem, audio i napisami ------------------------------

    $srt = "1`r`n00:00:01,000 --> 00:00:04,000`r`nZażółć gęślą jaźń`r`n`r`n" +
           "2`r`n00:00:05,000 --> 00:00:07,500`r`nTest napisów UTF-8`r`n"
    [IO.File]::WriteAllText((Join-Path $Work "subs.srt"), $srt, $Utf8NoBom)

    Invoke-Ffmpeg @(
        "-f", "lavfi", "-i", "testsrc2=size=1920x800:rate=${Fps}:duration=$Seconds",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=$Seconds",
        "-i", (Join-Path $Work "subs.srt"),
        "-vf", "pad=1920:1080:0:140:black,format=yuv420p",
        "-c:v", "libx264", "-preset", "fast", "-crf", "20",
        "-c:a", "aac", "-b:a", "160k", "-ac", "2", "-c:s", "srt",
        "-metadata:s:a:0", "language=pol", "-metadata:s:s:0", "language=pol",
        (Join-Path $OutDir $Clips.Sdr))
    Write-Host "[1/$Total] $($Clips.Sdr)"

    # --- 2. HDR10 4K ---------------------------------------------------------

    Invoke-Ffmpeg (@(
        "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=${Fps}:duration=$Seconds",
        "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=48000:duration=$Seconds",
        "-vf", "format=yuv420p10le",
        "-c:v", "libx265", "-preset", "ultrafast", "-crf", "22", "-x265-params", $HdrParams) + $HdrTags + @(
        "-c:a", "ac3", "-b:a", "384k", "-ac", "2",
        (Join-Path $OutDir $Clips.Hdr10)))
    Write-Host "[2/$Total] $($Clips.Hdr10)"

    # --- 3. Przeplot: 50p -> 25i (górne pole pierwsze), MPEG-2 w TS ----------

    Invoke-Ffmpeg @(
        "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=50:duration=$Seconds",
        "-f", "lavfi", "-i", "sine=frequency=550:sample_rate=48000:duration=$Seconds",
        "-vf", "tinterlace=mode=interleave_top,setfield=tff,format=yuv420p",
        "-c:v", "mpeg2video", "-b:v", "15M", "-maxrate", "20M", "-bufsize", "10M",
        "-flags", "+ilme+ildct", "-top", "1", "-alternate_scan", "1",
        "-c:a", "mp2", "-b:a", "192k", "-ac", "2", "-f", "mpegts",
        (Join-Path $OutDir $Clips.Interlaced))
    Write-Host "[3/$Total] $($Clips.Interlaced)"

    # --- Wspólna baza dla DV i HDR10+: surowy HEVC 10 bit PQ + osobne audio --

    $baseHevc = Join-Path $Work "base.hevc"
    $audio = Join-Path $Work "audio.mka"
    Invoke-Ffmpeg (@(
        "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=${Fps}:duration=$Seconds",
        "-vf", "format=yuv420p10le",
        "-c:v", "libx265", "-preset", "ultrafast", "-crf", "22", "-x265-params", $HdrParams) + $HdrTags + @(
        "-f", "hevc", $baseHevc))
    Invoke-Ffmpeg @(
        "-f", "lavfi", "-i", "sine=frequency=660:sample_rate=48000:duration=$Seconds",
        "-c:a", "eac3", "-b:a", "448k", "-ac", "2", $audio)

    # RPU Dolby Vision profil 8.1 z konfiguracji (L6 = metadane HDR10)
    $doviConfig = Join-Path $Work "dovi.json"
    $doviJson = [ordered]@{
        cm_version    = "V40"
        profile       = "8.1"
        length        = $Frames
        source_min_pq = 7
        source_max_pq = 3079
        level6        = [ordered]@{
            max_display_mastering_luminance = 1000
            min_display_mastering_luminance = 1
            max_content_light_level         = 1000
            max_frame_average_light_level   = 400
        }
    } | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText($doviConfig, $doviJson, $Utf8NoBom)
    $rpu = Join-Path $Work "rpu.bin"
    Invoke-Tool $DoviTool @("generate", "-j", $doviConfig, "-o", $rpu)

    # HDR10+ (profil A): metadane dla każdej klatki, dwie sceny po połowie klipu
    $half = $Frames / 2
    $sceneInfo = for ($i = 0; $i -lt $Frames; $i++) {
        $scene = [int]($i -ge $half)
        [ordered]@{
            LuminanceParameters                   = [ordered]@{
                AverageRGB             = 1037 + 200 * $scene
                LuminanceDistributions = [ordered]@{
                    DistributionIndex  = @(1, 5, 10, 25, 50, 75, 90, 95, 99)
                    DistributionValues = @(17, 64, 123, 268, 677, 1395, 2425, 3175, 6002)
                }
                MaxScl                 = @(17830, 16895, 14252)
            }
            NumberOfWindows                       = 1
            TargetedSystemDisplayMaximumLuminance = 0
            SceneFrameIndex                       = $i - $scene * $half
            SceneId                               = $scene
            SequenceFrameIndex                    = $i
        }
    }
    $hdr10PlusJson = [ordered]@{
        JSONInfo         = [ordered]@{ HDR10plusProfile = "A"; Version = "1.0" }
        SceneInfo        = @($sceneInfo)
        SceneInfoSummary = [ordered]@{ SceneFirstFrameIndex = @(0, $half); SceneFrameNumbers = @($half, $half) }
        ToolInfo         = [ordered]@{ Tool = "gen-test-clips"; Version = "1.0" }
    } | ConvertTo-Json -Depth 6
    $hdr10PlusConfig = Join-Path $Work "hdr10plus.json"
    [IO.File]::WriteAllText($hdr10PlusConfig, $hdr10PlusJson, $Utf8NoBom)

    $dvHevc = Join-Path $Work "dv.hevc"
    $hdr10PlusHevc = Join-Path $Work "hdr10plus.hevc"
    $dvHdr10PlusHevc = Join-Path $Work "dv_hdr10plus.hevc"
    Invoke-Tool $DoviTool @("inject-rpu", "-i", $baseHevc, "--rpu-in", $rpu, "-o", $dvHevc)
    Invoke-Tool $Hdr10PlusTool @("inject", "-i", $baseHevc, "-j", $hdr10PlusConfig, "-o", $hdr10PlusHevc)
    Invoke-Tool $DoviTool @("inject-rpu", "-i", $hdr10PlusHevc, "--rpu-in", $rpu, "-o", $dvHdr10PlusHevc)

    # --- 4-6. MKV z surowego HEVC: mkvmerge rozpoznaje DV i zapisuje konfigurację DOVI

    $step = 4
    foreach ($pair in @(@($dvHevc, $Clips.Dv), @($hdr10PlusHevc, $Clips.Hdr10Plus), @($dvHdr10PlusHevc, $Clips.DvHdr10Plus))) {
        # Kod 1 mkvmerge to ostrzeżenia - plik i tak powstaje
        Invoke-Tool $Mkvmerge @("-q", "-o", (Join-Path $OutDir $pair[1]),
                                "--default-duration", "0:${Fps}p", $pair[0], $audio) -MaxExitCode 1
        Write-Host "[$step/$Total] $($pair[1])"
        $step++
    }

    # --- 7-8. Odcinki z wieloma ścieżkami (zakładka KONTENER) -----------------
    # mkvmerge zapisuje tagi statystyk, więc rozmiary ścieżek są znane od razu
    # (klip SDR z ffmpeg sprawdza za to pomiar rozmiarów przez odczyt pliku).

    $epVideo = Join-Path $Work "ep_video.mkv"
    Invoke-Ffmpeg @(
        "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=${Fps}:duration=$Seconds",
        "-vf", "format=yuv420p", "-c:v", "libx264", "-preset", "fast", "-crf", "22", $epVideo)

    $epAac = Join-Path $Work "ep_pol.m4a"
    $epAc3 = Join-Path $Work "ep_eng51.ac3"
    $epEac3 = Join-Path $Work "ep_commentary.eac3"
    Invoke-Ffmpeg @("-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=$Seconds",
                    "-c:a", "aac", "-b:a", "128k", "-ac", "2", $epAac)
    Invoke-Ffmpeg @("-f", "lavfi", "-i", "sine=frequency=330:sample_rate=48000:duration=$Seconds",
                    "-c:a", "ac3", "-b:a", "448k", "-ac", "6", $epAc3)
    Invoke-Ffmpeg @("-f", "lavfi", "-i", "sine=frequency=550:sample_rate=48000:duration=$Seconds",
                    "-c:a", "eac3", "-b:a", "192k", "-ac", "2", $epEac3)

    $srtPol = Join-Path $Work "ep_pol.srt"
    $srtForced = Join-Path $Work "ep_forced.srt"
    $srtEng = Join-Path $Work "ep_eng.srt"
    [IO.File]::WriteAllText($srtPol, $srt, $Utf8NoBom)
    [IO.File]::WriteAllText($srtForced, "1`r`n00:00:02,000 --> 00:00:03,000`r`n[napis wymuszony]`r`n", $Utf8NoBom)
    [IO.File]::WriteAllText($srtEng, "1`r`n00:00:01,000 --> 00:00:04,000`r`nThe quick brown fox`r`n", $Utf8NoBom)

    $chapters = Join-Path $Work "chapters.txt"
    [IO.File]::WriteAllText($chapters,
        "CHAPTER01=00:00:00.000`r`nCHAPTER01NAME=Początek`r`nCHAPTER02=00:00:04.000`r`nCHAPTER02NAME=Środek`r`n", $Utf8NoBom)
    $font = Join-Path $env:WINDIR "Fonts\consola.ttf"

    $episodes = @(@($Clips.Episode1, "Serial.S01E01.1080p.WEB-DL-GROUP"), @($Clips.Episode2, "Serial.S01E02.1080p.WEB-DL-GROUP"))
    foreach ($episode in $episodes) {
        $episodeArgs = @("-q", "-o", (Join-Path $OutDir $episode[0]), "--title", $episode[1],
            "--chapter-charset", "UTF-8", "--chapters", $chapters,
            "--attachment-mime-type", "font/ttf", "--attach-file", $font,
            "--language", "0:und", $epVideo,
            "--language", "0:pol", "--track-name", "0:Lektor", "--default-track-flag", "0:yes", $epAac,
            "--language", "0:eng", "--default-track-flag", "0:no", $epAc3,
            "--language", "0:eng", "--track-name", "0:Komentarz reżysera", "--default-track-flag", "0:no", $epEac3,
            "--sub-charset", "0:UTF-8", "--language", "0:pol", "--track-name", "0:Pełne", "--default-track-flag", "0:yes", $srtPol,
            "--sub-charset", "0:UTF-8", "--language", "0:pol", "--forced-display-flag", "0:yes", "--default-track-flag", "0:no", $srtForced,
            "--sub-charset", "0:UTF-8", "--language", "0:eng", "--default-track-flag", "0:no", $srtEng)
        Invoke-Tool $Mkvmerge $episodeArgs -MaxExitCode 1
        Write-Host "[$step/$Total] $($episode[0])"
        $step++
    }

    # Pliki do dodania w zakładce KONTENER: lektor AC-3 i napisy angielskie
    Invoke-Ffmpeg @("-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=$Seconds",
                    "-c:a", "ac3", "-b:a", "192k", "-ac", "2", (Join-Path $OutDir $Extras[0]))
    [IO.File]::WriteAllText((Join-Path $OutDir $Extras[1]),
        "1`r`n00:00:05,000 --> 00:00:07,000`r`nAdded English subtitles`r`n", $Utf8NoBom)
    Write-Host "      + $($Extras -join ', ')"
}
finally {
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Gotowe: $OutDir"
