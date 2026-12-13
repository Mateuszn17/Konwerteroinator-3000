using System.Globalization;
using System.Text.RegularExpressions;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Ffmpeg;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Conversion;

/// <summary>Wynik konwersji jednego filmu.</summary>
public enum FileResult
{
    Succeeded,
    Failed,

    /// <summary>Przerwano natychmiastowym zatrzymaniem.</summary>
    Cancelled,
}

/// <summary>
/// Konwersja jednego filmu, krok po kroku:
/// <code>
///  [1] wyjęcie oryginalnego HEVC          (tylko Dolby Vision / HDR10+)
///  [2] wyjęcie metadanych Dolby Vision    (dovi_tool, konwersja profilu do 8)
///  [3] wyjęcie metadanych HDR10+          (hdr10plus_tool)
///  [4] transkodowanie                     (x265 CRF / x265 2-pass / NVENC)
///  [5] wyjęcie przetranskodowanego HEVC
///  [6] wstrzyknięcie Dolby Vision
///  [7] wstrzyknięcie HDR10+
///  [8] FINAL.hevc
///  [9] mux mkvmerge: nowe wideo + audio, napisy, rozdziały i załączniki
///      ze źródła - bez zmian albo według planu kontenera (container.json)
/// [10] sprzątanie plików pośrednich
/// </code>
/// Każdy krok zostawia plik wynikowy w folderze roboczym; jeśli plik już
/// istnieje, krok jest pomijany. Dzięki temu przerwaną konwersję wznawia
/// się od miejsca przerwania. Po błędzie usuwane są półprodukty kroku,
/// w którym wystąpił - ukończone kroki zostają.
/// </summary>
internal sealed class FileConverter
{
    private static readonly Regex CropPattern = new(@"^(\d+):(\d+)$");

    private readonly ToolSet _tools;
    private readonly string _rootDir;
    private readonly IProgress<ConversionEvent> _events;
    private readonly IProgress<ProcessProgress> _processProgress;
    private readonly IProgress<string> _toolLog;
    private readonly CancellationToken _ct;

    /// <summary>Bieżący krok - decyduje, co posprzątać po błędzie.</summary>
    private int _step;

    /// <summary>Bieżący etap pliku (do przerwy między etapami); null = żaden jeszcze się nie zaczął.</summary>
    private ConversionStage? _stage;

    /// <summary>
    /// Przerwa po każdym etapie: przy krótkich plikach etapy trwają ułamki sekundy i okno
    /// przeskakiwałoby po nich bez ładu (decyzja Matiego 2026-12-13). Kosztuje kilkadziesiąt
    /// sekund na plik - przy filmach liczonych w godzinach to nic.
    /// </summary>
    private static readonly TimeSpan StageDwell = TimeSpan.FromSeconds(5);

    // ----- Postęp etapu: pasek idzie 0-100% przez cały etap, a nie przez każdą operację osobno -----

    /// <summary>Część paska etapu (w procentach) zajmowana przez bieżącą operację.</summary>
    private double _shareFrom, _shareTo = 100;

    /// <summary>Bieżąca operacja to kodowanie - tylko wtedy FPS i bitrate z ffmpeg coś mówią.</summary>
    private bool _encoderStats;

    /// <summary>Ostatni raport postępu etapu - koniec etapu pokazuje go z paskiem na 100%.</summary>
    private ProcessProgress _lastProgress = new();

    public FileConverter(ToolSet tools, string rootDir, IProgress<ConversionEvent> events, CancellationToken ct)
    {
        _tools = tools;
        _rootDir = rootDir;
        _events = events;
        _ct = ct;
        _processProgress = new ActionProgress<ProcessProgress>(ReportOperationProgress);
        _toolLog = new ActionProgress<string>(line => Log(LogKind.Tool, line));
    }

    public async Task<FileResult> ConvertAsync(VideoFile file)
    {
        _step = 0;
        _stage = null;
        bool usesGpu = false;

        Log(LogKind.Head, Separator);
        Log(LogKind.Head, string.Format(Strings.Log_File, file.Name));
        Log(LogKind.Head, Separator);

        try
        {
            ConversionSettings settings = SettingsFile.Load(file.SettingsPath);
            usesGpu = settings.UseGpu;
            await ConvertAsync(file, settings).ConfigureAwait(false);
            return FileResult.Succeeded;
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            CleanUpStep(file);
            Log(LogKind.Warning, string.Format(Strings.Log_Interrupted, file.Name, StepDescription(_step)));
            Log(LogKind.Warning, Strings.Log_InterruptedCleanup);
            return FileResult.Cancelled;
        }
        catch (Exception ex)
        {
            Log(LogKind.Error, string.Format(Strings.Log_FileError, file.Name));
            Log(LogKind.Error, string.Format(Strings.Log_Step, StepDescription(_step)));
            if (_step == 4 && usesGpu)
            {
                string details = ex is ToolFailedException tf ? $"{tf.Message}\n{tf.StdErr}" : ex.Message;
                foreach (string hint in NvencProbe.TranscodeFailureHints(details)) Log(LogKind.Error, hint);
            }
            CleanUpStep(file);
            Log(LogKind.Error, string.Format(Strings.Log_ErrorText, ex.Message));
            return FileResult.Failed;
        }
    }

    private async Task ConvertAsync(VideoFile file, ConversionSettings s)
    {
        string wd = file.Directory;
        string W(string name) => Path.Combine(wd, name);   // ścieżka pliku w folderze roboczym

        string presetName = s.PresetName;
        bool isQuality = s.Mode == ConversionMode.Quality;

        // Strumienie transportowe z nagrań TV potrafią mieć dziury i skoki
        // w znacznikach czasu. +genpts odtwarza je ze stałego framerate -
        // bez tego przy -vsync 0 wynik potrafi mieć rozjechany dźwięk.
        bool annexB = VideoLibrary.IsAnnexB(file);
        string[] inputFlags = annexB ? ["-fflags", "+genpts"] : [];

        Log(LogKind.Info, isQuality ? Strings.Log_ModeQuality : Strings.Log_ModeSize);
        Log(LogKind.Info, string.Format(Strings.Log_Encoder, s.UseGpu ? "GPU NVENC" : "CPU x265", presetName));

        // ----- Analiza źródła -----
        await EnterStageAsync(ConversionStage.Analysis).ConfigureAwait(false);
        Step(Strings.Step_Analysis, ConversionStage.Analysis);
        MediaAnalysis media = await MediaAnalysis.AnalyzeAsync(_tools.PathOf(Tool.MediaInfo), file.Path, _ct)
                                                 .ConfigureAwait(false);
        double duration = media.DurationSeconds ?? 0;
        if (duration <= 0)
        {
            duration = await FfmpegProbe.GetDurationSecondsAsync(_tools.PathOf(Tool.Ffmpeg), file.Path, _ct)
                                        .ConfigureAwait(false) ?? 0;
        }

        HdrMetadata hdr = media.Hdr;
        bool hasDv = hdr.HasDolbyVision;
        bool hasHdr10Plus = hdr.HasHdr10Plus;
        bool isHdr = hdr.IsHdr;

        if (isHdr)
        {
            string kind = hasDv ? "Dolby Vision " + hdr.DvProfileShort : hasHdr10Plus ? "HDR10+" : "HDR10";
            Log(LogKind.Info, string.Format(Strings.Log_Hdr, kind));
            if (hasDv && !hdr.IsDvProfile8)
            {
                Log(LogKind.Info, string.Format(Strings.Log_DvConvert, hdr.DvProfileShort));
            }
        }
        else
        {
            Log(LogKind.Info, Strings.Log_Sdr);
        }
        if (media.IsVariableFrameRate)
        {
            Log(LogKind.Info, Strings.Log_SourceVfr);
        }

        // ----- Przeplot -----
        bool deinterlace = s.Deinterlace switch
        {
            DeinterlaceMode.Always => true,
            DeinterlaceMode.Never => false,
            _ => media.IsInterlaced,
        };
        if (deinterlace)
        {
            string reason = s.Deinterlace == DeinterlaceMode.Always ? Strings.Log_DeintForced : Strings.Log_DeintDetected;
            Log(LogKind.Info, string.Format(Strings.Log_Deint, reason));
        }
        else if (media.IsInterlaced)
        {
            Log(LogKind.Warning, Strings.Log_DeintDisabled);
        }
        else
        {
            Log(LogKind.Info, Strings.Log_Progressive);
        }

        // ----- Zewnętrzny plik Dolby Vision (.bin) obok filmu w folderze głównym -----
        string externalRpu = Path.Combine(_rootDir, file.BaseName + ".bin");
        if (File.Exists(externalRpu))
        {
            File.Move(externalRpu, W(WorkFiles.DoviRpu));
            Log(LogKind.Info, Strings.Log_ExternalRpu);
            hasDv = true;
            isHdr = true;
        }

        // Rodzaj HDR jest już znany - okno dostaje listę etapów tego filmu
        string? dvConversion = hdr.HasDolbyVision && !hdr.IsDvProfile8 ? DvProfileNumber(hdr.DvProfileShort) : null;
        _events.Report(new StagesEvent(PlanStages(hasDv, hasHdr10Plus),
                                       new StageDetails(s.UseGpu, s.DenoiseIndex > 0, dvConversion)));

        // ----- Skalowanie: decyduje szerokość PO CROPIE, tylko w dół -----
        int cropWidth = media.Width;
        Match crop = CropPattern.Match(s.Crop);
        if (crop.Success) cropWidth = int.Parse(crop.Groups[1].Value);

        int scaleWidth = VideoFilter.GetScaleWidth(s.ResolutionIndex, cropWidth);
        Log(LogKind.Info, scaleWidth > 0
            ? string.Format(Strings.Log_Scaling, cropWidth, scaleWidth)
            : Strings.Log_NoScaling);

        // ----- Sterowanie bitrate -----
        RateControlPlan rate = RateControl.Plan(s.Mode, s.SizeLimitGiBPerHour, s.VbvProtectionIndex);
        if (isQuality)
        {
            Log(LogKind.Info, string.Format(Strings.Log_RateCrf, s.Crf));
        }
        else
        {
            Log(LogKind.Info, string.Format(Strings.Log_RateAbr, rate.TargetKbps / 1000.0, s.SizeLimitGiBPerHour, rate.Vbv.Name));
            Log(LogKind.Info, string.Format(Strings.Log_Vbv, rate.VbvMaxKbps / 1000.0, rate.VbvBufKbps / 1000.0));
        }

        int cq = s.Crf;
        if (s.UseGpu && isQuality)
        {
            cq = EncoderParameters.MapCrfToCq(s.Crf);
            Log(LogKind.Info, string.Format(Strings.Log_GpuMapping, s.Crf, cq));
        }

        string videoFilter = VideoFilter.Build(s.Crop, scaleWidth, s.DenoiseIndex, deinterlace);
        Log(LogKind.Info, string.Format(Strings.Log_VideoFilter, videoFilter));

        // ----- Zawartość kontenera: plan sprawdzany przed kodowaniem -----
        // Brakujący dodany plik albo zmieniony układ ścieżek wychodzi teraz,
        // a nie po godzinach transkodowania, dopiero w kroku [9]
        await CheckContainerPlanAsync(file, s.Container).ConfigureAwait(false);

        // Wznowienie po przerwanym muxie: FINAL.hevc jest już gotowy,
        // a pliki z kroków 5-7 zostały przez niego zużyte
        bool finalHevcReady = File.Exists(W(WorkFiles.FinalHevc));
        if (finalHevcReady)
        {
            Log(LogKind.Skip, Strings.Log_SkipFinal);
        }
        else
        {
            await ExtractAndTranscodeAsync();
        }

        // =========================================================
        // [9] Mux: nowe wideo + audio, napisy, rozdziały i załączniki
        //     ze źródła (bez zmian albo według planu kontenera)
        // =========================================================
        _step = 9;
        List<string> videoOptions = [];

        // hevc_nvenc nie zapisuje w strumieniu metadanych HDR10 (mastering
        // display, MaxCLL) - trafiają do nagłówka ścieżki wideo w MKV.
        // x265 ma je już w SEI, więc tam nic nie dopisujemy.
        if (s.UseGpu && isHdr)
        {
            IReadOnlyList<string> hdrOptions = hdr.ToMkvMergeTrackOptions(trackId: 0);
            if (hdrOptions.Count > 0) Log(LogKind.Info, Strings.Log_HdrInContainer);
            videoOptions.AddRange(hdrOptions);
        }

        // FINAL.hevc nie ma znaczników czasu - klatki dostają czasy klatek źródła
        // i start obrazu w tym samym miejscu względem dźwięku co w źródle
        VideoTiming timing = await PrepareVideoTimingAsync(file, inputFlags, duration, s.Container).ConfigureAwait(false);
        videoOptions.AddRange(timing.MuxOptions);

        // FINAL_*.mkv (= plik ukończony) dostaje swoją nazwę dopiero po muxie i kontroli
        // synchronizacji - przerwany albo wadliwy wynik nigdy nie wygląda na ukończony
        await ProduceAsync(file.FinalOutputPath, async output =>
        {
            List<string> muxArgs = MuxArguments.Build(file.Path, W(WorkFiles.FinalHevc), output, videoOptions, s.Container);
            await RunToolAsync(Tool.MkvMerge, ConversionStage.Mux, Strings.Step_Mux, muxArgs,
                okExitCodes: [0, 1]).ConfigureAwait(false);   // mkvmerge zwraca 1 przy ostrzeżeniach

            // ----- Kontrola synchronizacji: każda klatka wyniku w czasie klatki źródła -----
            await CheckSynchronizationAsync(file, output, timing, duration).ConfigureAwait(false);
        }).ConfigureAwait(false);

        // ----- Kontrola rozmiaru (tylko tryb Rozmiar) -----
        if (!isQuality && File.Exists(file.FinalOutputPath))
        {
            await CheckFinalSizeAsync(file, s.SizeLimitGiBPerHour).ConfigureAwait(false);
        }

        // Ostatni etap pliku też dostaje swoją przerwę, zanim zacznie się następny plik
        await WaitAfterStageAsync().ConfigureAwait(false);

        // =========================================================
        // [10] Sprzątanie
        // =========================================================
        _step = 10;
        Step(Strings.Step_Cleanup);
        foreach (string name in WorkFiles.Temporary)
        {
            DeleteQuietly(W(name));
            DeleteQuietly(WorkFiles.Partial(W(name)));   // pozostałości po nagłym przerwaniu
        }

        _step = 11;
        Log(LogKind.Ok, string.Format(Strings.Log_Done, file.Name));
        Log(LogKind.Ok, Separator);

        // ---------------------------------------------------------------------
        //  Kroki 1-8 jako funkcja lokalna - widzi zmienne z analizy powyżej
        // ---------------------------------------------------------------------
        async Task ExtractAndTranscodeAsync()
        {
            // =========================================================
            // [1] Oryginalny HEVC - źródło metadanych DV / HDR10+
            // =========================================================
            if (hasDv || hasHdr10Plus)
            {
                _step = 1;
                if (!File.Exists(W(WorkFiles.OriginalHevc)))
                {
                    // MKV/MP4: HEVC w postaci hvcC -> potrzebny filtr hevc_mp4toannexb.
                    // TS/M2TS: strumień jest już Annex B -> filtr skończyłby się błędem.
                    await ProduceAsync(W(WorkFiles.OriginalHevc), output =>
                    {
                        List<string> args = [.. inputFlags, "-i", file.Path, "-v", "error", "-c:v", "copy"];
                        if (!annexB) args.AddRange(["-bsf:v", "hevc_mp4toannexb"]);
                        args.AddRange(["-f", "hevc", output]);
                        return RunFfmpegAsync(ConversionStage.ExtractSource, Strings.Step_ExtractHevc, args, duration);
                    }).ConfigureAwait(false);
                }
                else
                {
                    Log(LogKind.Skip, Strings.Log_SkipHevc);
                }
            }

            // =========================================================
            // [2] Metadane Dolby Vision (RPU)
            // =========================================================
            if (hasDv)
            {
                _step = 2;
                if (!File.Exists(W(WorkFiles.DoviRpu)))
                {
                    // -m 2: konwersja do profilu 8.1 (kompatybilnego z telewizorami);
                    // -m 0: profil 8 zostaje bez zmian
                    (string mode, string label) = hdr.IsDvProfile8
                        ? ("0", Strings.Step_ExtractRpu)
                        : ("2", Strings.Step_ExtractRpuConvert);

                    // dovi_tool czyta cały HEVC raz - z tego liczony jest postęp
                    await ProduceAsync(W(WorkFiles.DoviRpu), output => RunToolAsync(Tool.DoviTool,
                        ConversionStage.DolbyVisionMetadata, label,
                        ["-m", mode, "extract-rpu", W(WorkFiles.OriginalHevc), "-o", output],
                        expectedReadBytes: SizeOf(W(WorkFiles.OriginalHevc)))).ConfigureAwait(false);
                }
                else
                {
                    Log(LogKind.Skip, Strings.Log_SkipRpu);
                }
            }

            // =========================================================
            // [3] Metadane HDR10+
            // =========================================================
            if (hasHdr10Plus)
            {
                _step = 3;
                if (!File.Exists(W(WorkFiles.Hdr10PlusJson)))
                {
                    await ProduceAsync(W(WorkFiles.Hdr10PlusJson), output => RunToolAsync(Tool.Hdr10PlusTool,
                        ConversionStage.Hdr10PlusMetadata, Strings.Step_ExtractHdr10Plus,
                        ["extract", W(WorkFiles.OriginalHevc), "-o", output],
                        expectedReadBytes: SizeOf(W(WorkFiles.OriginalHevc)))).ConfigureAwait(false);
                }
                else
                {
                    Log(LogKind.Skip, Strings.Log_SkipHdr10Plus);
                }
            }

            // =========================================================
            // [4] Transkodowanie
            // =========================================================
            _step = 4;
            if (!File.Exists(W(WorkFiles.TranscodedMkv)))
            {
                await ProduceAsync(W(WorkFiles.TranscodedMkv), TranscodeAsync).ConfigureAwait(false);
                ValidateTranscoded(W(WorkFiles.TranscodedMkv));
            }
            else
            {
                Log(LogKind.Skip, Strings.Log_SkipTranscode);
            }

            // =========================================================
            // [5] Przetranskodowany HEVC
            // =========================================================
            _step = 5;
            if (!File.Exists(W(WorkFiles.TranscodedHevc)))
            {
                await ProduceAsync(W(WorkFiles.TranscodedHevc), output => RunFfmpegAsync(
                    ConversionStage.ExtractEncoded, Strings.Step_ExtractTranscoded,
                    ["-i", W(WorkFiles.TranscodedMkv), "-v", "error", "-c:v", "copy",
                     "-bsf:v", "hevc_mp4toannexb", "-f", "hevc", output],
                    duration)).ConfigureAwait(false);
            }
            else
            {
                Log(LogKind.Skip, Strings.Log_SkipTranscodedHevc);
            }

            // =========================================================
            // [6] Wstrzyknięcie Dolby Vision
            // =========================================================
            string? injected = null;   // ostatni plik z wstrzykniętymi metadanymi
            if (File.Exists(W(WorkFiles.DoviRpu)))
            {
                _step = 6;
                injected = W(WorkFiles.DoviHevc);
                if (!File.Exists(injected))
                {
                    // Wstrzykiwanie czyta HEVC dwa razy: kolejność klatek, potem przepisanie z RPU
                    await ProduceAsync(injected, output => RunToolAsync(Tool.DoviTool,
                        ConversionStage.InjectDolbyVision, Strings.Step_InjectDv,
                        ["inject-rpu", "-i", W(WorkFiles.TranscodedHevc), "--rpu-in", W(WorkFiles.DoviRpu), "-o", output],
                        expectedReadBytes: 2 * SizeOf(W(WorkFiles.TranscodedHevc)) + SizeOf(W(WorkFiles.DoviRpu))))
                        .ConfigureAwait(false);
                }
                else
                {
                    Log(LogKind.Skip, Strings.Log_SkipDv);
                }
            }

            // =========================================================
            // [7] Wstrzyknięcie HDR10+ (do strumienia z DV, jeśli jest)
            // =========================================================
            if (File.Exists(W(WorkFiles.Hdr10PlusJson)))
            {
                _step = 7;
                bool afterDv = File.Exists(W(WorkFiles.DoviHevc));
                string source = afterDv ? W(WorkFiles.DoviHevc) : W(WorkFiles.TranscodedHevc);
                injected = afterDv ? W(WorkFiles.DoviHdr10PlusHevc) : W(WorkFiles.Hdr10PlusHevc);

                if (!File.Exists(injected))
                {
                    await ProduceAsync(injected, output => RunToolAsync(Tool.Hdr10PlusTool,
                        ConversionStage.InjectHdr10Plus, Strings.Step_InjectHdr10Plus,
                        ["inject", "-i", source, "-j", W(WorkFiles.Hdr10PlusJson), "-o", output],
                        expectedReadBytes: 2 * SizeOf(source) + SizeOf(W(WorkFiles.Hdr10PlusJson)))).ConfigureAwait(false);
                }
                else
                {
                    Log(LogKind.Skip, Strings.Log_SkipHdr10PlusInject);
                }
            }

            // =========================================================
            // [8] FINAL.hevc
            // =========================================================
            _step = 8;
            Step(Strings.Step_FinalHevc);
            if (injected is not null && File.Exists(injected))
            {
                File.Move(injected, W(WorkFiles.FinalHevc));
            }
            else if (File.Exists(W(WorkFiles.TranscodedHevc)))
            {
                File.Move(W(WorkFiles.TranscodedHevc), W(WorkFiles.FinalHevc));
            }
        }

        // ---------------------------------------------------------------------
        //  [4] Transkodowanie: NVENC / x265 CRF / x265 2-pass
        // ---------------------------------------------------------------------
        // output: plik tymczasowy (*.part) - rozszerzenie nie mówi ffmpeg, jaki to kontener,
        // więc format Matroska jest podany jawnie (-f matroska)
        async Task TranscodeAsync(string output)
        {
            string[] input = [.. inputFlags, "-i", file.Path, "-vf", videoFilter, "-v", "error"];
            string[] mkvOutput = ["-an", "-sn", "-f", "matroska", output];

            if (s.UseGpu)
            {
                IReadOnlyList<string> nvenc = EncoderParameters.BuildNvencArgs(s.Mode, isHdr, cq, rate.TargetKbps,
                                                                               rate.VbvMaxKbps, rate.VbvBufKbps, presetName);
                await RunFfmpegAsync(ConversionStage.Encode, string.Format(Strings.Step_TranscodeNvenc, presetName),
                    [.. input, .. nvenc, .. mkvOutput], duration, encoding: true).ConfigureAwait(false);
                return;
            }

            // Wspólna część x265 dla wszystkich przebiegów.
            // -vsync 0 przenosi czasy klatek ze źródła bez dokładania i gubienia klatek;
            // -enc_time_base:v filter zostawia je w dokładnej jednostce źródła (np. 1 ms).
            // Domyślna jednostka enkodera to 1/kl/s - czasy MKV (41, 42, 41... ms) wpadały
            // wtedy po dwa do jednej klatki siatki i wynik miał zdublowane znaczniki czasu.
            // Tempo w nagłówku strumienia (i budżet bitów enkodera) się nie zmienia.
            string[] x265 =
            [
                "-c:v", "libx265", "-pix_fmt", "yuv420p10le", "-profile:v", "main10",
                "-preset", presetName, "-level", "5.1",
                "-max_muxing_queue_size", "4096", "-vsync", "0", "-enc_time_base:v", "filter",
            ];

            if (isQuality)
            {
                string p = EncoderParameters.BuildX265Params(s.Mode, isHdr, hdr, s.Crf,
                                                             rate.VbvMaxKbps, rate.VbvBufKbps, X265Pass.Single);
                await RunFfmpegAsync(ConversionStage.Encode, string.Format(Strings.Step_TranscodeCrf, s.Crf, presetName),
                    [.. input, .. x265, "-x265-params", p, .. mkvOutput],
                    duration, encoding: true).ConfigureAwait(false);
                return;
            }

            // Tryb Rozmiar: 2-pass ABR. Plik statystyk podany nazwą WZGLĘDNĄ
            // i ffmpeg uruchamiany w folderze roboczym - ścieżka absolutna
            // zawiera ':' po literze dysku, a dwukropek rozdziela parametry x265.
            string bitrate = $"{rate.TargetKbps}k";

            string pass1 = EncoderParameters.BuildX265Params(s.Mode, isHdr, hdr, s.Crf, rate.VbvMaxKbps, rate.VbvBufKbps,
                                                             X265Pass.First, WorkFiles.X265Stats);
            await RunFfmpegAsync(ConversionStage.Encode, string.Format(Strings.Step_Pass1, presetName),
                [.. input, .. x265, "-b:v", bitrate, "-x265-params", pass1, "-an", "-sn", "-f", "null", "-"],
                duration, workingDirectory: wd, encoding: true, share: (0, 50)).ConfigureAwait(false);

            string pass2 = EncoderParameters.BuildX265Params(s.Mode, isHdr, hdr, s.Crf, rate.VbvMaxKbps, rate.VbvBufKbps,
                                                             X265Pass.Second, WorkFiles.X265Stats);
            await RunFfmpegAsync(ConversionStage.Encode, string.Format(Strings.Step_Pass2, presetName),
                [.. input, .. x265, "-b:v", bitrate, "-x265-params", pass2, .. mkvOutput],
                duration, workingDirectory: wd, encoding: true, share: (50, 100)).ConfigureAwait(false);

            DeleteQuietly(W(WorkFiles.X265Stats));
            DeleteQuietly(W(WorkFiles.X265StatsCutree));
        }
    }

    // ---------------------------------------------------------------------
    //  Kontrole
    // ---------------------------------------------------------------------

    /// <summary>
    /// Sprawdza plan kontenera z bieżącą zawartością pliku i opisuje w dzienniku,
    /// co trafi do wyniku.
    /// </summary>
    /// <exception cref="InvalidDataException">Plan nie pasuje do pliku albo brakuje dodanego pliku.</exception>
    private async Task CheckContainerPlanAsync(VideoFile file, ContainerPlan? plan)
    {
        if (plan is null)
        {
            Log(LogKind.Info, Strings.Log_ContainerUnchanged);
            return;
        }

        ContainerInfo source = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), file.Path, _ct)
                                                  .ConfigureAwait(false);
        if (plan.FindProblem(source) is string problem)
        {
            throw new InvalidDataException(problem);
        }

        // Ścieżki filmu danego rodzaju (bez dodanych plików)
        static int FromSource(IEnumerable<PlannedTrack> tracks, TrackKind kind) =>
            tracks.Count(t => t.Kind == kind && !t.IsExternal);

        Log(LogKind.Info, string.Format(Strings.Log_ContainerEdited,
            FromSource(plan.KeptTracks, TrackKind.Audio), FromSource(plan.Tracks, TrackKind.Audio),
            FromSource(plan.KeptTracks, TrackKind.Subtitles), FromSource(plan.Tracks, TrackKind.Subtitles),
            plan.KeptTracks.Count(t => t.IsExternal)));

        int position = 1;
        foreach (PlannedTrack track in plan.KeptTracks)
        {
            Log(LogKind.Info, $"    {position++}. {DescribeTrack(track)}");
        }

        if (!plan.KeepChapters && source.ChapterCount > 0)
        {
            Log(LogKind.Info, string.Format(Strings.Log_ContainerChaptersRemoved, source.ChapterCount));
        }
        int removedAttachments = plan.Attachments.Count(a => !a.Keep);
        if (removedAttachments > 0)
        {
            Log(LogKind.Info, string.Format(Strings.Log_ContainerAttachmentsRemoved, removedAttachments, plan.Attachments.Count));
        }
        if (plan.Title != source.Title)
        {
            Log(LogKind.Info, plan.Title.Length > 0
                ? string.Format(Strings.Log_ContainerTitle, plan.Title)
                : Strings.Log_ContainerTitleRemoved);
        }
    }

    /// <summary>Opis ścieżki w dzienniku, np. "Audio [pol] E-AC-3 "Lektor" (domyślna)".</summary>
    private static string DescribeTrack(PlannedTrack track)
    {
        string kind = track.Kind == TrackKind.Audio ? Strings.Container_KindAudio : Strings.Container_KindSubtitles;
        string text = $"{kind} [{track.Language}] {track.Codec}";
        if (track.Name.Length > 0) text += $" \"{track.Name}\"";

        List<string> flags = [];
        if (track.IsDefault) flags.Add(Strings.Container_FlagDefault);
        if (track.IsForced) flags.Add(Strings.Container_FlagForced);
        if (flags.Count > 0) text += $" ({string.Join(", ", flags)})";

        if (track.IsExternal) text += " - " + string.Format(Strings.Log_ContainerFromFile, Path.GetFileName(track.File));
        return text;
    }

    /// <summary>
    /// Czasy klatek obrazu w wyniku.
    /// </summary>
    /// <param name="Source">Czasy klatek źródła; null = uszkodzone, kontrola po muxie niemożliwa.</param>
    /// <param name="StartMs">Gdzie ma stać pierwsza klatka (oś czasu wyniku mkvmerge).</param>
    /// <param name="Anchor">Przesunięcie ścieżek źródła w wyniku i dźwięk wzorcowy.</param>
    /// <param name="MuxOptions">Opcje ścieżki wideo dla mkvmerge (--timestamps albo --sync).</param>
    private sealed record VideoTiming(VideoTimestamps? Source, double StartMs, MuxAnchor Anchor, IReadOnlyList<string> MuxOptions);

    /// <summary>
    /// Czasy klatek obrazu do muxu. Wzorcem są czasy klatek źródła w jego pełnej
    /// dokładności (-vsync 0 w kroku [4] zachowuje każdą klatkę), przesunięte tak samo,
    /// jak mkvmerge przesuwa dźwięk źródła (<see cref="MuxAnchor"/>) - obraz i dźwięk
    /// są wtedy zgrane tak jak w źródle.
    /// <para>
    /// mkvmerge nadaje klatkom surowego HEVC stałe tempo z nagłówka strumienia;
    /// gdy ono odtwarza czasy klatek źródła z dokładnością źródła (zwykły film),
    /// plik znaczników nie jest potrzebny - wystarczy ewentualne przesunięcie startu.
    /// </para>
    /// </summary>
    private async Task<VideoTiming> PrepareVideoTimingAsync(VideoFile file, IReadOnlyList<string> inputFlags, double duration,
                                                            ContainerPlan? plan)
    {
        string wd = file.Directory;

        // ----- Czasy klatek źródła (lista zostaje do sprzątania - wznowienie jej nie powtarza) -----
        string sourceList = Path.Combine(wd, WorkFiles.SourceFrames);
        if (File.Exists(sourceList))
        {
            Log(LogKind.Skip, Strings.Log_SkipSourceFrames);
        }
        else
        {
            await ProduceAsync(sourceList, output => RunFfmpegAsync(ConversionStage.FrameTiming, Strings.Step_ReadSourceFrames,
                VideoTimestamps.FrameListArguments(file.Path, output, inputFlags), duration, share: (0, 95))).ConfigureAwait(false);
        }
        VideoTimestamps source = VideoTimestamps.FromFrameCrc(File.ReadLines(sourceList));

        // ----- Start obrazu: przesunięty tak jak dźwięk źródła, który trafi do wyniku -----
        // (pierwsza ścieżka dźwięku ze źródła w kolejności wyniku; bez planu - pierwsza w pliku)
        await StepWithoutProgressAsync(Strings.Step_VideoStart, ConversionStage.FrameTiming, at: 95).ConfigureAwait(false);
        int? audioTrackId = plan is null
            ? (await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), file.Path, _ct).ConfigureAwait(false))
                  .Tracks.FirstOrDefault(t => t.Kind == TrackKind.Audio)?.Id
            : plan.KeptTracks.FirstOrDefault(t => t.Kind == TrackKind.Audio && !t.IsExternal)?.Id;

        MuxAnchor anchor = await MuxAnchor.MeasureAsync(_tools.PathOf(Tool.MkvMerge), _tools.PathOf(Tool.Ffmpeg), file.Path,
                                                        audioTrackId, source.FirstPacketMs, inputFlags,
                                                        Path.Combine(wd, WorkFiles.VideoStartProbe), _ct)
                                          .ConfigureAwait(false);
        double startMs = source.FirstMs + anchor.ShiftMs;

        if (anchor.AudioNotMatched) Log(LogKind.Info, Strings.Log_AudioAnchorNotMatched);
        Log(LogKind.Info, anchor.AudioTrackId is int track
            ? string.Format(Strings.Log_VideoStartAudio, startMs, track)
            : string.Format(Strings.Log_VideoStartVideo, startMs));

        if (source.HasDuplicates)
        {
            // Dwie klatki źródła w tym samym czasie - nie ma czego przenieść ani z czym porównać
            Log(LogKind.Warning, Strings.Log_SourceTimestampsDuplicated);
            return new VideoTiming(null, startMs, anchor, SyncOptions(startMs));
        }

        // ----- Stałe tempo z nagłówka FINAL.hevc czy czasy klatek źródła -----
        ContainerInfo final = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), Path.Combine(wd, WorkFiles.FinalHevc), _ct)
                                                 .ConfigureAwait(false);
        long? frameNs = final.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video)?.DefaultDurationNs;

        if (frameNs is long ns && ns > 0)
        {
            double frameMs = ns / 1e6;
            if (source.MatchesConstantRate(frameMs))
            {
                Log(LogKind.Info, string.Format(Strings.Log_TimestampsConstant, 1e9 / ns, source.UnitMs));
                return new VideoTiming(source, startMs, anchor, SyncOptions(startMs));
            }
            Log(LogKind.Info, string.Format(Strings.Log_TimestampsVariable,
                source.AverageFrameRate, 1e9 / ns, source.MaxDeviationFromConstantRate(frameMs) / 1000));
        }
        else
        {
            Log(LogKind.Info, string.Format(Strings.Log_TimestampsNoHeaderRate, source.AverageFrameRate));
        }

        string timestampsPath = Path.Combine(wd, WorkFiles.VideoTimestamps);
        source.SaveV2(timestampsPath, startMs);
        return new VideoTiming(source, startMs, anchor, ["--timestamps", $"0:{timestampsPath}"]);

        // Przesunięcie startu przy stałym tempie; mkvmerge zapisuje czas co do 1 ms
        static IReadOnlyList<string> SyncOptions(double startMs)
        {
            long ms = (long)Math.Round(startMs, MidpointRounding.ToEven);
            return ms == 0 ? [] : ["--sync", $"0:{ms.ToString(CultureInfo.InvariantCulture)}"];
        }
    }

    /// <summary>
    /// Kontrola synchronizacji po muxie, klatka po klatce: wynik musi mieć tyle klatek
    /// co źródło, a każda klatka musi stać w czasie klatki źródła (przesuniętym tak jak
    /// cały obraz w <see cref="VideoTiming.StartMs"/>). Dopuszczalna różnica to dokładność
    /// zapisu czasu w źródle i w MKV (1 ms). Dźwięk jest kopiowany ze źródła bez zmian;
    /// sprawdzane jest, czy jego pierwszy pakiet stoi tam, gdzie wyznaczono przed muxem -
    /// obraz i dźwięk są wtedy zgrane tak dokładnie jak w źródle.
    /// </summary>
    /// <exception cref="InvalidDataException">Inna liczba klatek, klatka albo dźwięk w innym czasie niż wyznaczony.</exception>
    /// <param name="outputPath">Plik wynikowy (jeszcze pod nazwą tymczasową).</param>
    private async Task CheckSynchronizationAsync(VideoFile file, string outputPath, VideoTiming timing, double duration)
    {
        if (timing.Source is not VideoTimestamps source)
        {
            Log(LogKind.Warning, Strings.Log_SyncCheckSkipped);
            return;
        }

        string listPath = Path.Combine(file.Directory, WorkFiles.OutputFrames);
        await RunFfmpegAsync(ConversionStage.SyncCheck, Strings.Step_ReadOutputFrames,
            VideoTimestamps.FrameListArguments(outputPath, listPath), duration, share: (0, 95)).ConfigureAwait(false);
        VideoTimestamps result = VideoTimestamps.FromFrameCrc(File.ReadLines(listPath));
        DeleteQuietly(listPath);

        FrameTimingComparison check = VideoTimestamps.Compare(source, timing.StartMs, result);
        if (!check.FrameCountMatches)
        {
            throw new InvalidDataException(string.Format(Strings.Error_SyncFrameCount,
                result.FrameCount, Frames(result.FrameCount), source.FrameCount));
        }
        if (!check.IsInSync)
        {
            TimeSpan at = TimeSpan.FromMilliseconds(source.Milliseconds[check.WorstFrame]);
            throw new InvalidDataException(string.Format(Strings.Error_SyncDeviation,
                check.WorstFrame + 1, at.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture),
                check.MaxDeviationMs, check.AllowedDeviationMs));
        }
        Log(LogKind.Ok, string.Format(Strings.Log_SyncCheckOk, result.FrameCount, Frames(result.FrameCount),
                                      Math.Abs(check.MaxDeviationMs), check.AllowedDeviationMs));

        // ----- Dźwięk wzorcowy: w wyniku tam, gdzie w próbnym muxie, względem którego stoi obraz -----
        if (timing.Anchor.AudioTrackId is int track)
        {
            await StepWithoutProgressAsync(Strings.Step_SyncAudio, ConversionStage.SyncCheck, at: 95).ConfigureAwait(false);
            double? measured = await timing.Anchor.MeasureOutputDifferenceAsync(_tools.PathOf(Tool.Ffmpeg), outputPath, _ct)
                                                  .ConfigureAwait(false);
            if (measured is not double difference)
            {
                throw new InvalidDataException(string.Format(Strings.Error_SyncAudioMissing, track));
            }

            double allowed = result.UnitMs + 1e-6;   // obie wartości z MKV - ta sama dokładność
            if (Math.Abs(difference) > allowed)
            {
                throw new InvalidDataException(string.Format(Strings.Error_SyncAudio, track, difference, allowed));
            }
            Log(LogKind.Ok, string.Format(Strings.Log_SyncCheckAudioOk, track, Math.Abs(difference)));
        }

        // 1 klatka / 2 klatki / 5 klatek
        static string Frames(int n) => Plurals.Choose(n, Strings.Plural_Frame_One, Strings.Plural_Frame_Few, Strings.Plural_Frame_Many);
    }

    private static void ValidateTranscoded(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(Strings.Error_TranscodedMissing);
        }

        long size = new FileInfo(path).Length;
        if (size < WorkFiles.MinTranscodedBytes)
        {
            DeleteQuietly(path);
            throw new InvalidOperationException(string.Format(Strings.Error_TranscodedTooSmall, size));
        }
    }

    /// <summary>
    /// Porównanie rozmiaru wyniku z budżetem. Budżet dotyczy tylko wideo -
    /// przekroczenie zwykle oznacza ciężkie audio albo dużo napisów PGS.
    /// </summary>
    private async Task CheckFinalSizeAsync(VideoFile file, double gibPerHour)
    {
        double? seconds = await FfmpegProbe.GetDurationSecondsAsync(_tools.PathOf(Tool.Ffmpeg), file.Path, _ct)
                                           .ConfigureAwait(false);
        if (seconds is not double duration || duration <= 0) return;

        const double GiB = 1073741824;
        double maxBytes = gibPerHour * GiB * (duration / 3600);
        long actualBytes = new FileInfo(file.FinalOutputPath).Length;

        Log(LogKind.Ok, string.Format(Strings.Log_FinalSize, actualBytes / GiB, maxBytes / GiB));
        if (actualBytes > maxBytes * 1.10)
        {
            Log(LogKind.Warning, Strings.Log_SizeExceeded);
            Log(LogKind.Warning, Strings.Log_SizeExceededCauses);
        }
    }

    // ---------------------------------------------------------------------
    //  Sprzątanie po błędzie: półprodukty kroku, w którym wystąpił
    // ---------------------------------------------------------------------

    private void CleanUpStep(VideoFile file)
    {
        string[] partial = _step switch
        {
            1 => [WorkFiles.OriginalHevc],
            2 => [WorkFiles.DoviRpu],
            3 => [WorkFiles.Hdr10PlusJson],
            4 => [WorkFiles.TranscodedMkv, WorkFiles.X265Stats, WorkFiles.X265StatsCutree],
            5 => [WorkFiles.TranscodedHevc],
            6 => [WorkFiles.DoviHevc],
            7 => [WorkFiles.DoviHdr10PlusHevc, WorkFiles.Hdr10PlusHevc],
            8 => [WorkFiles.FinalHevc],
            _ => [],
        };
        foreach (string name in partial)
        {
            DeleteQuietly(Path.Combine(file.Directory, name));
            DeleteQuietly(WorkFiles.Partial(Path.Combine(file.Directory, name)));
        }
        if (_step == 9)
        {
            DeleteQuietly(file.FinalOutputPath);
            DeleteQuietly(WorkFiles.Partial(file.FinalOutputPath));
            DeleteQuietly(WorkFiles.Partial(Path.Combine(file.Directory, WorkFiles.SourceFrames)));
            DeleteQuietly(Path.Combine(file.Directory, WorkFiles.OutputFrames));
            DeleteQuietly(Path.Combine(file.Directory, WorkFiles.VideoStartProbe));
        }
    }

    private static string StepDescription(int step) => step switch
    {
        0 => Strings.StepDesc_0,
        1 => Strings.StepDesc_1,
        2 => Strings.StepDesc_2,
        3 => Strings.StepDesc_3,
        4 => Strings.StepDesc_4,
        5 => Strings.StepDesc_5,
        6 => Strings.StepDesc_6,
        7 => Strings.StepDesc_7,
        8 => Strings.StepDesc_8,
        9 => Strings.StepDesc_9,
        10 => Strings.StepDesc_10,
        11 => Strings.StepDesc_11,
        _ => string.Format(Strings.StepDesc_Unknown, step),
    };

    // ---------------------------------------------------------------------
    //  Uruchamianie narzędzi z opisem kroku
    // ---------------------------------------------------------------------

    /// <summary>
    /// Wykonuje krok, który tworzy plik <paramref name="path"/>: <paramref name="run"/> pisze
    /// pod nazwą tymczasową (<see cref="WorkFiles.Partial"/>), a właściwą nazwę plik dostaje
    /// dopiero, gdy krok skończy się bez błędu. Obecność pliku oznacza więc ukończony krok
    /// także po nagłym przerwaniu programu - wtedy zostaje tylko "*.part", usuwany przy
    /// następnej próbie.
    /// </summary>
    private static async Task ProduceAsync(string path, Func<string, Task> run)
    {
        string partial = WorkFiles.Partial(path);
        DeleteQuietly(partial);
        await run(partial).ConfigureAwait(false);
        File.Move(partial, path, overwrite: true);
    }

    /// <param name="encoding">Kodowanie obrazu - jedyna operacja ffmpeg, przy której FPS i bitrate mają sens.</param>
    /// <param name="share">Część paska etapu dla tej operacji (procenty); domyślnie cały pasek.</param>
    private async Task RunFfmpegAsync(ConversionStage stage, string label, IEnumerable<string> args, double duration,
                                      string? workingDirectory = null, bool encoding = false,
                                      (double From, double To)? share = null)
    {
        await EnterStageAsync(stage).ConfigureAwait(false);
        BeginOperation(share ?? (0, 100), encoding);
        Step(label, stage);
        Log(LogKind.Step, label);
        await FfmpegRunner.RunAsync(_tools.PathOf(Tool.Ffmpeg), args, duration, _processProgress, _ct, workingDirectory)
                          .ConfigureAwait(false);
    }

    /// <param name="expectedReadBytes">Postęp z liczby przeczytanych bajtów (<see cref="ExternalToolRunner.RunAsync"/>).</param>
    private async Task<int> RunToolAsync(Tool tool, ConversionStage stage, string label, IEnumerable<string> args,
                                         IReadOnlyCollection<int>? okExitCodes = null, long expectedReadBytes = 0)
    {
        await EnterStageAsync(stage).ConfigureAwait(false);
        BeginOperation((0, 100), encoding: false);
        Step(label, stage);
        Log(LogKind.Step, label);
        return await ExternalToolRunner.RunAsync(_tools.PathOf(tool), args, _processProgress, _toolLog, okExitCodes, _ct,
                                                 expectedReadBytes).ConfigureAwait(false);
    }

    /// <summary>
    /// Krótka operacja bez postępu (próbny mux, położenie dźwięku): pasek stoi na
    /// <paramref name="at"/> procentach etapu, a wskaźniki i ETA pokazują "---" - narzędzie
    /// nie mówi, ile pracy zostało. Do 100% pasek dochodzi na końcu etapu.
    /// </summary>
    private async Task StepWithoutProgressAsync(string label, ConversionStage stage, double at)
    {
        await EnterStageAsync(stage).ConfigureAwait(false);
        BeginOperation((at, 100), encoding: false);
        Step(label, stage);
        Log(LogKind.Step, label);
        ReportOperationProgress(new ProcessProgress());
    }

    private void BeginOperation((double From, double To) share, bool encoding)
    {
        (_shareFrom, _shareTo) = share;
        _encoderStats = encoding;
    }

    /// <summary>
    /// Postęp operacji (0-100%) przeliczony na jej część paska etapu. Przy operacjach innych
    /// niż kodowanie zostaje tylko prędkość - FPS i bitrate kopiowania strumienia nic nie mówią.
    /// </summary>
    private void ReportOperationProgress(ProcessProgress operation)
    {
        ProcessProgress stage = operation with { Percent = _shareFrom + operation.Percent * (_shareTo - _shareFrom) / 100 };
        if (!_encoderStats) stage = stage with { Fps = null, Bitrate = null };
        _lastProgress = stage;
        _events.Report(new ProgressEvent(stage));
    }

    /// <summary>Początek etapu; jeśli poprzedni etap właśnie się skończył - najpierw przerwa.</summary>
    private async Task EnterStageAsync(ConversionStage stage)
    {
        if (_stage == stage) return;   // kolejny krok tego samego etapu (np. drugie przejście x265)
        await WaitAfterStageAsync().ConfigureAwait(false);
        _stage = stage;
        _lastProgress = new ProcessProgress();
    }

    /// <summary>
    /// Przerwa po zakończonym etapie (<see cref="StageDwell"/>). Okno pokazuje wtedy
    /// "Oczekiwanie...", a chipy dalej wskazują zakończony etap.
    /// </summary>
    private async Task WaitAfterStageAsync()
    {
        if (_stage is null) return;
        _stage = null;

        // Etap skończony - pasek na 100% także po operacjach bez postępu (analiza, próbny mux),
        // prędkość z ostatniego raportu zostaje
        _events.Report(new ProgressEvent(_lastProgress with { Percent = 100, Eta = TimeSpan.Zero, EtaPending = false }));
        _events.Report(new StepEvent(_step, Strings.Step_StageWait));
        _events.Report(new StageWaitEvent(StageDwell));
        await Task.Delay(StageDwell, _ct).ConfigureAwait(false);
    }

    /// <summary>Etapy filmu w kolejności wykonywania - te same warunki co kroki w <see cref="ConvertAsync(VideoFile, ConversionSettings)"/>.</summary>
    private static List<ConversionStage> PlanStages(bool hasDv, bool hasHdr10Plus)
    {
        List<ConversionStage> stages = [ConversionStage.Analysis];
        if (hasDv || hasHdr10Plus) stages.Add(ConversionStage.ExtractSource);
        if (hasDv) stages.Add(ConversionStage.DolbyVisionMetadata);
        if (hasHdr10Plus) stages.Add(ConversionStage.Hdr10PlusMetadata);
        stages.AddRange([ConversionStage.Encode, ConversionStage.ExtractEncoded]);
        if (hasDv) stages.Add(ConversionStage.InjectDolbyVision);
        if (hasHdr10Plus) stages.Add(ConversionStage.InjectHdr10Plus);
        stages.AddRange([ConversionStage.FrameTiming, ConversionStage.Mux, ConversionStage.SyncCheck]);
        return stages;
    }

    /// <summary>Numer profilu Dolby Vision z zapisu "dvhe.07" ("7"); inny zapis zostaje bez zmian.</summary>
    private static string DvProfileNumber(string shortProfile)
    {
        int dot = shortProfile.IndexOf('.');
        return dot >= 0 && int.TryParse(shortProfile.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number.ToString(CultureInfo.InvariantCulture)
            : shortProfile;
    }

    private static long SizeOf(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private const string Separator = "===========================================================";

    private void Log(LogKind kind, string text) => _events.Report(new LogEvent(kind, text));

    private void Step(string text, ConversionStage? stage = null) => _events.Report(new StepEvent(_step, text, stage));

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);   // brak pliku to nie błąd
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
