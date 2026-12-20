<div align="center">

<img src="src/Konwerteroinator/Assets/icon.png" width="128" alt="Konwerteroinator 3000">

# Konwerteroinator 3000

**Konwersja filmów do HEVC z zachowaniem HDR10, HDR10+ i Dolby Vision**<br>
**Batch HEVC transcoding that keeps HDR10, HDR10+ and Dolby Vision intact**

[![Najnowsza wersja / Latest release](https://img.shields.io/github/v/release/Mateuszn17/Konwerteroinator-3000?label=najnowsza%20wersja%20%2F%20latest&style=flat-square&color=be232d)](https://github.com/Mateuszn17/Konwerteroinator-3000/releases/latest)
[![Windows 10/11](https://img.shields.io/badge/Windows-10%20%2F%2011-1e5aaa?style=flat-square&logo=windows)](#wymagania)
[![.NET 10](https://img.shields.io/badge/.NET-10-512bd4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![C# / WPF](https://img.shields.io/badge/C%23-WPF-239120?style=flat-square)](src/Konwerteroinator)
[![x265 / NVENC](https://img.shields.io/badge/encoder-x265%20%7C%20NVENC-be232d?style=flat-square)](#jak-to-działa)
[![PL / EN](https://img.shields.io/badge/język%20%2F%20language-PL%20%7C%20EN-555?style=flat-square)](src/Konwerteroinator.Localization)
[![Licencja / License: GPLv3](https://img.shields.io/badge/licencja%20%2F%20license-GPLv3-555?style=flat-square)](LICENSE)

**[Polski](#polski)** · **[English](#english)**

</div>

## Pobieranie · Download

<div align="center">
<table>
<tr>
<td align="center" width="720">
<img src="src/Konwerteroinator/Assets/icon.png" width="56" alt=""><br>
<b>Windows 10 / 11</b> — wersja portable / portable build<br>
<sub>bez instalacji, bez .NET, z narzędziami w środku · no install, no .NET, tools included</sub><br><br>
<a href="https://github.com/Mateuszn17/Konwerteroinator-3000/releases/latest/download/Konwerteroinator-3000-portable-win-x64.zip"><img src="https://img.shields.io/badge/Pobierz%20%2F%20Download-Windows%20x64-be232d?style=for-the-badge&logo=windows" alt="Pobierz dla Windows / Download for Windows"></a><br><br>
<sub>Rozpakuj, wrzuć filmy do folderu <code>Konwerteroinator 3000</code> i uruchom <code>Konwerteroinator 3000.exe</code><br>
Extract, put your videos into the <code>Konwerteroinator 3000</code> folder and run <code>Konwerteroinator 3000.exe</code><br>
<a href="https://github.com/Mateuszn17/Konwerteroinator-3000/releases">wszystkie wydania / all releases</a></sub>
</td>
</tr>
</table>
</div>

## 🎬 Wideo · Demo

<!--
  MIEJSCE NA WIDEO Z DZIAŁANIA PROGRAMU.
  Jak dodać: na GitHubie otwórz README.md → ołówek (Edit) → przeciągnij plik .mp4 (do 100 MB) w to miejsce.
  GitHub wstawi link w rodzaju https://github.com/user-attachments/assets/... - zostaw go w osobnej linii,
  wtedy wyświetli się jako odtwarzacz. Potem usuń poniższą tabelkę z zapowiedzią.
-->

<div align="center">
<table>
<tr>
<td align="center" width="720">
<br>
<b>🎥 Tu pojawi się wideo z działania programu</b><br>
<sub>A demo video of the app is coming soon</sub>
<br><br>
</td>
</tr>
</table>
</div>

---

<a id="polski"></a>

## Polski

### Co to jest

**Konwerteroinator 3000** to program na Windows, który zamienia kolekcję filmów i seriali na mniejsze pliki
HEVC (H.265) **bez utraty HDR**. Dolby Vision i HDR10+ to dynamiczne metadane zapisane obok obrazu — zwykłe
przekodowanie po cichu je gubi i telewizor pokazuje potem płaski obraz HDR10 albo SDR. Konwerteroinator
wyciąga je przed kodowaniem, a po kodowaniu wstrzykuje z powrotem, klatka w klatkę.

Wystarczy wskazać folder z filmami, ustawić każdy plik (albo jeden i „zastosuj dla wszystkich”) i nacisnąć
START. Kolejka sama przejdzie przez wszystkie pliki — na procesorze (x265) albo na karcie NVIDIA (NVENC).

### Funkcje

**HDR bez kompromisów**
- automatyczne wykrywanie HDR10, HDR10+ i Dolby Vision (MediaInfo);
- Dolby Vision: RPU wyciągane przez `dovi_tool`, profile inne niż 8 konwertowane do **profilu 8.1**
  (zgodny z telewizorami), po kodowaniu wstrzykiwane z powrotem, a opis aktywnego obszaru obrazu jest przeliczany
  na nowy kadr i rozdzielczość;
- HDR10+: metadane dynamiczne przez `hdr10plus_tool` (JSON) — także razem z Dolby Vision w jednym pliku;
- mastering display i MaxCLL czytane ze źródła; przy NVENC, który ich nie zapisuje, trafiają do nagłówka
  ścieżki MKV.

**Trzy tryby**
- **JAKOŚĆ** — stały CRF, rozmiar wynika z materiału; przy GPU CRF jest mapowany na skalę CQ NVENC;
- **ROZMIAR** — budżet w GB na godzinę (2-pass ABR, ±5%) z ochroną scen akcji (profile VBV);
  panel na żywo przelicza budżet na Mb/s i Mb/s na megapiksel i ostrzega, gdy wynik byłby większy niż źródło;
- **BEZ KODOWANIA** — zmienia się tylko kadr i zawartość kontenera, a obraz jest przepisywany bit w bit
  (przycięcie w nagłówku strumienia HEVC i H.264);
- **test rozmiaru** — szybkie kodowanie kilku fragmentów pokazuje przed konwersją, ile zajmie wideo; próby z różnymi
  ustawieniami zostają na liście do porównania;
- presety x265 i NVENC, odszumianie (hqdn3d), skalowanie w dół do Full HD / HD, automatyczne usuwanie
  przeplotu (yadif) dla nagrań telewizyjnych.

**Kadr**
- wykrywanie czarnych pasów (cropdetect) z podglądem klatki: obszar do obcięcia zaznaczany na żywo przy
  ręcznej edycji, duży podgląd oryginału i kadru na pełną wysokość ekranu;
- analiza szybka (10 s od wybranej klatki) albo **dokładna**: 40 miejsc z całego filmu z miniaturami - wykrywa filmy,
  w których kadr zmienia się między scenami (np. sceny IMAX), i proponuje kadr, który nigdzie nie przytnie obrazu;
- filmy, w których rozmiar obrazu zmienia się w trakcie, są wykrywane przed kodowaniem, a klatki różnych rozmiarów
  można porównać obok siebie.

**Kontener — jak MKVToolNix, tylko przed konwersją**
- wybór, kolejność, język, nazwa i flagi (domyślna / wymuszona) ścieżek audio i napisów; przy każdej widać, czy będzie
  kodowana, kopiowana czy pominięta;
- dodawanie ścieżek z innych plików (lektor, `.srt`, `.ac3`) z językiem rozpoznawanym z nazwy (`Film.pl.srt`);
  każdy plik ma swój kolor;
- załączniki, rozdziały, tytuł i rok, z **rozmiarem każdego elementu** — mierzonym w tle, gdy plik nie ma statystyk;
- plan kontenera kopiowany na wszystkie odcinki o tym samym układzie ścieżek.

**Kolejka, której można zaufać**
- każdy film ma własny folder roboczy, a konwersja idzie w 10 krokach — **każdy wznawialny**; po przerwaniu
  (nawet po zaniku zasilania) START zaczyna od miejsca, w którym praca stanęła;
- **dokładna synchronizacja obrazu z dźwiękiem**: czasy klatek przenoszone ze źródła (także nagrania z gier
  ze zmiennym klatkażem), a po złożeniu MKV każda klatka jest porównywana ze źródłem — wynik z rozjazdem
  jest odrzucany, zanim trafi na dysk jako gotowy;
- PAUZA i STOP (natychmiast albo po bieżącym pliku), test NVENC przed startem z propozycją przejścia na CPU;
- panel na żywo: obciążenie GPU (silnik Video Encode), CPU, dysku, FPS, bitrate, prędkość i ETA;
- **obrazowy przebieg konwersji**: chipy etapów pliku i zapętlona animacja bieżącego etapu z opisem
  i używanymi narzędziami — także dla niewtajemniczonych; jednym kliknięciem zamiast niej szczegółowy dziennik;
- komputer nie usypia się w trakcie kolejki (na życzenie nie gaśnie też ekran), restart po aktualizacji
  Windows jest wstrzymany, a po zakończeniu można go **automatycznie wyłączyć** (z odliczaniem i możliwością anulowania).

**Wygoda**
- zakładka PRZEKONWERTOWANE: rozmiary przed i po, przenoszenie gotowych filmów do wspólnego folderu;
- gotowy plik ma opis widoczny we właściwościach w Windows (Szczegóły): rozdzielczość, rodzaj HDR, audio, napisy;
- interfejs po **polsku i angielsku** (język Windows albo wybrany w POMOC);
- ciemny motyw OLED, wbudowana pomoc z objaśnieniem każdego ustawienia;
- wersja **portable** — jeden folder, bez instalowania .NET.

### Jak to działa

```mermaid
flowchart LR
    src[("Plik źródłowy<br/>MKV · MP4 · TS · M2TS · AVI")] --> an["Analiza<br/>MediaInfo · mkvmerge -J"]
    an --> meta["1–3 · metadane<br/>RPU Dolby Vision · JSON HDR10+"]
    an --> enc["4 · kodowanie HEVC<br/>x265 albo NVENC"]
    enc --> inj["5–8 · wstrzyknięcie metadanych<br/>FINAL.hevc"]
    meta --> inj
    inj --> mux["9 · mux mkvmerge<br/>+ kontrola synchronizacji<br/>+ opis pliku"]
    src -. "audio · napisy · rozdziały · załączniki" .-> mux
    mux --> out[("FINAL_*.mkv")]
```

| Krok | Co się dzieje | Narzędzie |
|---|---|---|
| 1 | ekstrakcja strumienia HEVC (tylko Dolby Vision / HDR10+) | ffmpeg |
| 2 | RPU Dolby Vision, konwersja do profilu 8.1 | dovi_tool |
| 3 | metadane HDR10+ do JSON | hdr10plus_tool |
| 4 | transkodowanie: yadif → crop → scale → hqdn3d → x265 (CRF / 2-pass) albo hevc_nvenc | ffmpeg |
| 5–8 | ekstrakcja wyniku, wstrzyknięcie RPU i HDR10+, `FINAL.hevc` | ffmpeg, dovi_tool, hdr10plus_tool |
| 9 | czasy klatek ze źródła, mux z audio/napisami (bez zmian albo wg planu kontenera), kontrola synchronizacji, opis pliku dla Windows | mkvmerge, ffmpeg, mkvpropedit |
| 10 | sprzątanie plików pośrednich | — |

Każdy krok pisze do pliku `*.part` i dostaje właściwą nazwę dopiero po udanym zakończeniu, więc urwany wynik
nigdy nie zostanie wzięty za gotowy. Plik jest ukończony dopiero, gdy istnieje `FINAL_*.mkv`.

### Wymagania

- Windows 10 lub 11 (64-bit);
- tryb GPU: karta NVIDIA **Turing lub nowsza** (GTX 1650 SUPER, GTX 1660, RTX 20/30/40/50) — konwersja używa
  klatek B jako referencji, których starsze enkodery nie obsługują; tryb CPU działa na każdym komputerze.

### Budowanie ze źródeł

Narzędzia z folderu `apps\` (m.in. `ffmpeg.exe`, 130 MB) są w repozytorium przez **Git LFS** — przed
sklonowaniem zainstaluj [Git LFS](https://git-lfs.com/) (`git lfs install`).

```powershell
git clone https://github.com/Mateuszn17/Konwerteroinator-3000.git
cd Konwerteroinator-3000
dotnet build Konwerteroinator.slnx
dotnet run --project src\Konwerteroinator
```

Wymagany [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). W Visual Studio projektem
startowym musi być `Konwerteroinator`. Przy kompilacji narzędzia trafiają do `tools\` obok exe.

Wydanie portable (self-contained, bez instalowania .NET) buduje skrypt:

```powershell
.\scripts\make-portable.ps1
```

Wynik: `Wydania\Konwerteroinator 3000\` — program startowy `Konwerteroinator 3000.exe` i folder
`Application data`. Filmy wrzuca się do folderu wydania; program pracuje w nim od razu po uruchomieniu.

### Struktura projektu

```
src\Konwerteroinator\                okno WPF: zakładki USTAWIENIA / KADR / KONTENER / KONWERSJA / POMOC
src\Konwerteroinator.Core\           cała logika bez interfejsu: analiza, filtry, enkodery, kolejka, mux
src\Konwerteroinator.Localization\   teksty programu (Strings.resx - angielski, Strings.pl.resx - polski)
src\Konwerteroinator.Launcher\       program startowy wydania portable (.NET Framework 4.8)
scripts\                             wydanie portable, ikona, klipy testowe (SDR, HDR10, DV, HDR10+, TS z przeplotem)
apps\                                ffmpeg, mkvmerge, mkvpropedit, MediaInfo, dovi_tool, hdr10plus_tool (Git LFS)
```

Core nie zależy od WPF — postęp trafia do okna przez `IProgress<T>`, procesy narzędzi są uruchamiane
asynchronicznie z przechwytywaniem wyjścia, a przerwanie zabija całe drzewo procesów.

### Narzędzia zewnętrzne

Konwerteroinator zleca pracę sprawdzonym narzędziom open source. Ich pliki wykonywalne leżą w `apps\`
bez zmian, na licencjach swoich autorów:

| Narzędzie | Wersja | Licencja | Do czego |
|---|---|---|---|
| [FFmpeg](https://ffmpeg.org/) (kompilacja [BtbN](https://github.com/BtbN/FFmpeg-Builds)) | N-117208 (2024-09-27) | GPL v3 | dekodowanie, filtry, x265, NVENC |
| [MKVToolNix](https://mkvtoolnix.download/) — mkvmerge | 88.0 | GPL v2 | składanie MKV |
| [MKVToolNix](https://mkvtoolnix.download/) — mkvpropedit | 104.0 | GPL v2 | opis pliku (tytuł, komentarz, tagi) |
| [MediaInfo](https://mediaarea.net/MediaInfo) | 23.11 | BSD-2-Clause | analiza plików |
| [dovi_tool](https://github.com/quietvoid/dovi_tool) | 108f789 | MIT | metadane Dolby Vision |
| [hdr10plus_tool](https://github.com/quietvoid/hdr10plus_tool) | 1.6.0 | MIT | metadane HDR10+ |

Dolby Vision jest znakiem towarowym Dolby Laboratories. Program nie jest związany z Dolby ani z autorami
powyższych narzędzi.

### Licencja

Konwerteroinator 3000 jest wolnym oprogramowaniem na licencji
[GNU General Public License v3.0](LICENSE): możesz go używać, zmieniać i rozpowszechniać, pod warunkiem
że zmienione wersje też udostępnisz na GPL v3 razem z kodem źródłowym. Program jest dostarczany bez
żadnej gwarancji.

---

<a id="english"></a>

## English

### What it is

**Konwerteroinator 3000** is a Windows app that shrinks a movie and TV collection into HEVC (H.265) files
**without losing HDR**. Dolby Vision and HDR10+ are dynamic metadata stored next to the picture — a plain
re-encode silently drops them and the TV falls back to flat HDR10 or SDR. Konwerteroinator extracts them
before encoding and injects them back afterwards, frame for frame.

Point it at a folder, set up each file (or one, then “apply to all”) and press START. The queue works through
every file on the CPU (x265) or on an NVIDIA GPU (NVENC).

### Features

- **HDR done right** — HDR10, HDR10+ and Dolby Vision detected automatically; DV RPU converted to
  **profile 8.1** and re-injected (`dovi_tool`) with the active area matched to the new crop, HDR10+ preserved (`hdr10plus_tool`), also both in one file;
  mastering display and MaxCLL read from the source (written to the MKV track header for NVENC).
- **Three modes** — **QUALITY** (constant CRF, mapped to NVENC CQ on the GPU), **SIZE** (GB per hour budget,
  2-pass ABR within ±5%, VBV protection for action scenes) with a live bitrate preview, and **NO ENCODING**
  (only the crop and the container change, the picture is copied bit for bit).
- **Size test** — encodes a few short fragments and estimates the size of the video before the conversion.
- **Filters** — automatic deinterlacing (yadif) for TV recordings, letterbox detection with a live crop
  preview (quick, or thorough: 40 points across the film, catching framing that changes between scenes such as
  IMAX), downscaling to Full HD / HD, denoising; films whose picture size changes along the way are caught
  before encoding.
- **Container editor, MKVToolNix-style** — pick, reorder, rename and flag audio and subtitle tracks, add
  tracks from other files (language taken from `Movie.en.srt`), attachments, chapters, title and year — with the
  size of every element, measured in the background when the file has no statistics tags.
- **Finished files** — sizes before and after, moving results to one folder, and a description of every file
  visible in Windows file properties (Details).
- **A queue you can trust** — 10 resumable steps per file (even after a power cut), frame timestamps carried
  over from the source and **verified frame by frame after muxing** so audio never drifts (variable frame
  rate game recordings included), pause / stop, NVENC check before start.
- **Live dashboard** — GPU Video Encode load, CPU, disk, FPS, bitrate, speed and ETA.
- **See what is happening** — stage chips for every file and a looping animation of the current stage with
  a short description and the tools at work, readable without any video know-how; one click switches to the
  detailed log.
- **Unattended runs** — no sleep during the queue (optionally the screen stays on too), Windows Update
  restarts held back, optional **shutdown when done** with a cancellable countdown.
- **Polish and English UI**, dark OLED theme, built-in help for every setting, **portable** build that needs
  no .NET install.

### How it works

Source → analysis (MediaInfo, `mkvmerge -J`) → [1–3] DV RPU / HDR10+ metadata → [4] HEVC encode
(x265 or NVENC) → [5–8] metadata injection → `FINAL.hevc` → [9] mkvmerge mux with source timestamps and
sync check → `FINAL_*.mkv`. See the diagram and the step table in the [Polish section](#jak-to-działa).

### Requirements

- Windows 10 or 11 (64-bit);
- GPU mode: NVIDIA **Turing or newer** (GTX 1650 SUPER, GTX 1660, RTX 20/30/40/50 series); CPU mode runs
  anywhere.

### Building from source

The tools in `apps\` (including the 130 MB `ffmpeg.exe`) are stored with **Git LFS** — install
[Git LFS](https://git-lfs.com/) before cloning.

```powershell
git clone https://github.com/Mateuszn17/Konwerteroinator-3000.git
cd Konwerteroinator-3000
dotnet build Konwerteroinator.slnx
dotnet run --project src\Konwerteroinator
```

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). `.\scripts\make-portable.ps1`
builds a self-contained portable release in `Wydania\Konwerteroinator 3000\`.

### Third-party tools

FFmpeg (GPL v3), MKVToolNix mkvmerge and mkvpropedit (GPL v2), MediaInfo (BSD-2-Clause), dovi_tool (MIT) and hdr10plus_tool
(MIT) are shipped unmodified in `apps\` under their own licenses — see the table in the
[Polish section](#narzędzia-zewnętrzne). Dolby Vision is a trademark of Dolby Laboratories; this project is not
affiliated with Dolby or with the authors of these tools.

### License

Konwerteroinator 3000 is free software licensed under the
[GNU General Public License v3.0](LICENSE): you may use, modify and redistribute it, provided that modified
versions are also released under GPL v3 together with their source code. It comes with no warranty.
