using Konwerteroinator.Core.Container;
using Konwerteroinator.Core.Media;
using Konwerteroinator.Core.Settings;
using Konwerteroinator.Core.Tools;
using Konwerteroinator.Localization;

namespace Konwerteroinator.Core.Conversion;

// Tryb Bez kodowania: zmienia się tylko kadr i zawartość kontenera, a obraz jest
// przepisywany bit w bit.
//
//  - pełny kadr: mkvmerge bierze ścieżkę wideo prosto ze źródła (każdy kodek);
//  - przycięcie: [1] wideo do surowego strumienia z nowym przycięciem w nagłówku
//    (StreamCrop), [2] i [6] przy Dolby Vision - opis obszaru obrazu przeliczony na nowy
//    kadr, [9] mux jak po kodowaniu: czasy klatek źródła i kontrola synchronizacji.
//
// Krok [1] trwa tyle, co skopiowanie pliku, więc po przerwaniu zaczyna się od nowa -
// wznawianie mogłoby użyć strumienia z innym, zmienionym w międzyczasie kadrem.
internal sealed partial class FileConverter
{
    private async Task CopyAsync(VideoFile file, ConversionSettings s)
    {
        string wd = file.Directory;
        string W(string name) => Path.Combine(wd, name);
        bool annexB = VideoLibrary.IsAnnexB(file);
        string[] inputFlags = annexB ? ["-fflags", "+genpts"] : [];

        Log(LogKind.Info, Strings.Log_ModeCopy);

        // ----- Analiza źródła -----
        await EnterStageAsync(ConversionStage.Analysis).ConfigureAwait(false);
        Step(Strings.Step_Analysis, ConversionStage.Analysis);
        MediaAnalysis media = await MediaAnalysis.AnalyzeAsync(_tools.PathOf(Tool.MediaInfo), file.Path, _ct).ConfigureAwait(false);
        double duration = media.DurationSeconds
            ?? await FfmpegProbe.GetDurationSecondsAsync(_tools.PathOf(Tool.Ffmpeg), file.Path, _ct).ConfigureAwait(false) ?? 0;

        StreamCrop crop = CropSize.TryParse(s.Crop, out CropSize size) ? StreamCrop.For(media, size) : new StreamCrop(0, 0, 0, 0);
        bool cropped = !crop.IsEmpty;
        if (cropped && !StreamCrop.IsSupported(media))
        {
            throw new InvalidDataException(string.Format(Strings.Error_CopyCropUnsupported, media.VideoFormat));
        }
        Log(LogKind.Info, cropped
            ? string.Format(Strings.Log_CopyCrop, crop.ApplyTo(media), crop.Left, crop.Right, crop.Top, crop.Bottom)
            : Strings.Log_CopyNoCrop);

        bool fixDolbyVision = cropped && media.Hdr.HasDolbyVision;
        _events.Report(new StagesEvent(PlanCopyStages(cropped, fixDolbyVision, _tools.IsAvailable(Tool.MkvPropEdit)), new StageDetails(false, false, null, IsCopy: true)));
        await CheckContainerPlanAsync(file, s.Container).ConfigureAwait(false);
        if (cropped)
        {
            // Nowy nagłówek obcina wszędzie tyle samo pikseli, a w mniejszym obrazie to za dużo
            await CheckFrameSizesAsync(file, media, s.Crop, inputFlags, duration).ConfigureAwait(false);
            if (_variableFrameSize) throw new InvalidDataException(Strings.Error_CopyCropVariable);
        }

        // ----- Obraz z nowym kadrem -----
        string? video = null;   // null = ścieżka prosto ze źródła
        if (cropped)
        {
            video = W(media.VideoFormat == "HEVC" ? WorkFiles.CroppedHevc : WorkFiles.CroppedH264);
            StreamCrop hidden = await StreamCrop.ReadHiddenAsync(_tools.PathOf(Tool.Ffmpeg), file.Path, _ct).ConfigureAwait(false);

            _step = 1;
            await ProduceAsync(video, output => RunFfmpegAsync(ConversionStage.ExtractSource, Strings.Step_CopyCrop,
                [.. inputFlags, "-i", file.Path, "-v", "error", .. crop.Arguments(media, annexB, hidden), output], duration))
                .ConfigureAwait(false);

            if (fixDolbyVision)
            {
                // -m 0: profil i warstwa EL bez zmian. Pliku DoVi.bin z poprzedniej próby nie ma
                // co używać ponownie - krok [1] i tak zaczyna się od nowa.
                _step = 2;
                string input = video, rpu = W(WorkFiles.DoviRpu);
                await ProduceAsync(rpu, output => RunToolAsync(Tool.DoviTool, ConversionStage.DolbyVisionMetadata, Strings.Step_ExtractRpu,
                    ["-m", "0", "extract-rpu", input, "-o", output], expectedReadBytes: SizeOf(input))).ConfigureAwait(false);

                _step = 6;
                string adjusted = await AdjustDolbyVisionAreaAsync(wd, rpu, DolbyVisionArea.ForStreamCrop(media, crop)).ConfigureAwait(false);
                if (adjusted != rpu)
                {
                    // inject-rpu podmienia metadane, które już są w strumieniu; obraz i warstwa EL zostają bez zmian.
                    // (convert --edit-config wygląda na prostsze, ale pomija edycję bez żadnego komunikatu)
                    video = W(WorkFiles.CroppedDoviHevc);
                    await ProduceAsync(video, output => RunToolAsync(Tool.DoviTool, ConversionStage.InjectDolbyVision, Strings.Step_CopyDolbyVision,
                        ["inject-rpu", "-i", input, "--rpu-in", adjusted, "-o", output],
                        expectedReadBytes: 2 * SizeOf(input) + SizeOf(adjusted))).ConfigureAwait(false);
                    DeleteQuietly(input);
                }
            }
        }

        // ----- [9] Mux i kontrola -----
        _step = 9;
        if (video is not null)
        {
            VideoTiming timing = await PrepareVideoTimingAsync(file, video, inputFlags, duration, s.Container, everyPacket: true)
                .ConfigureAwait(false);
            await ProduceAsync(file.FinalOutputPath, async output =>
            {
                await MuxAsync(MuxArguments.Build(file.Path, video, output, timing.MuxOptions, s.Container, timing.SourceMuxOptions))
                    .ConfigureAwait(false);
                await CheckSynchronizationAsync(file, output, timing, duration).ConfigureAwait(false);
                await WriteTagsAsync(file, output, s).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        else
        {
            await RemuxAsync(file, s, inputFlags, duration).ConfigureAwait(false);
        }
        await WaitAfterStageAsync().ConfigureAwait(false);
        FinishFile(file);
    }

    private async Task MuxAsync(IReadOnlyList<string> arguments) =>
        await RunToolAsync(Tool.MkvMerge, ConversionStage.Mux, Strings.Step_Mux, arguments,
                           okExitCodes: [0, 1]).ConfigureAwait(false);   // mkvmerge zwraca 1 przy ostrzeżeniach

    /// <summary>
    /// Obraz prosto ze źródła. mkvmerge sam przenosi czasy klatek, ale każdą ścieżkę MP4
    /// z listą edycji kładzie od zera osobno - próbny mux mówi, o ile rozjechałby się obraz
    /// z dźwiękiem, i ta różnica jest wyrównywana. Po muxie pierwsze pakiety obrazu i dźwięku
    /// muszą stać tak jak w źródle.
    /// </summary>
    private async Task RemuxAsync(VideoFile file, ConversionSettings s, string[] inputFlags, double duration)
    {
        ContainerPlan? plan = s.Container;
        string ffmpeg = _tools.PathOf(Tool.Ffmpeg);
        bool hiddenStart = await MuxAnchor.HasHiddenStartAsync(ffmpeg, file.Path, inputFlags, _ct).ConfigureAwait(false);
        if (!hiddenStart)
        {
            await StepWithoutProgressAsync(Strings.Step_VideoStart, ConversionStage.FrameTiming, at: 50).ConfigureAwait(false);
        }
        ContainerInfo source = await ContainerInfo.IdentifyAsync(_tools.PathOf(Tool.MkvMerge), file.Path, _ct).ConfigureAwait(false);
        int videoId = source.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video)?.Id
            ?? throw new InvalidDataException(string.Format(Strings.Error_VideoStartProbe, "-"));

        if (hiddenStart)
        {
            await RemuxHiddenStartAsync(file, s, inputFlags, duration, source, videoId).ConfigureAwait(false);
            return;
        }

        double sourceFirstMs = await MuxAnchor.FirstVideoPacketMsAsync(ffmpeg, file.Path, inputFlags, _ct).ConfigureAwait(false);
        MuxAnchor anchor = await MuxAnchor.MeasureAsync(_tools.PathOf(Tool.MkvMerge), ffmpeg, file.Path, AnchorTrack(source, plan),
                                                        sourceFirstMs, inputFlags,
                                                        Path.Combine(file.Directory, WorkFiles.VideoStartProbe), ct: _ct).ConfigureAwait(false);

        // Gdzie obraz stanie sam, a gdzie powinien względem dźwięku; opóźniana jest ta strona, która wypada za wcześnie
        long delay = (long)Math.Round(sourceFirstMs + anchor.ShiftMs - anchor.VideoStartMs, MidpointRounding.ToEven);
        IReadOnlyList<string> sync = delay switch
        {
            0 => [],
            > 0 => MuxArguments.Delay(videoId, delay),
            _ => [.. source.AudioAndSubtitles.SelectMany(t => MuxArguments.Delay(t.Id, -delay))],
        };
        if (delay != 0) Log(LogKind.Info, string.Format(Strings.Log_CopySync, Math.Abs(delay)));

        await ProduceAsync(file.FinalOutputPath, async output =>
        {
            await MuxAsync(MuxArguments.BuildRemux(file.Path, videoId, output, sync, plan)).ConfigureAwait(false);

            await StepWithoutProgressAsync(Strings.Step_SyncAudio, ConversionStage.SyncCheck, at: 50).ConfigureAwait(false);
            double expected = anchor.VideoStartMs + Math.Max(0, delay);
            double actual = await MuxAnchor.FirstVideoPacketMsAsync(ffmpeg, output, [], _ct).ConfigureAwait(false);
            if (Math.Abs(actual - expected) > RemuxToleranceMs)
            {
                throw new InvalidDataException(string.Format(Strings.Error_CopyVideoStart, actual - expected));
            }
            await CheckAudioAnchorAsync(anchor, output, Math.Max(0, -delay), RemuxToleranceMs).ConfigureAwait(false);
            await WriteTagsAsync(file, output, s).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Film przycięty wcześniej bez kodowania (MP4 z listą edycji): każda klatka dostaje swój czas,
    /// a klatki sprzed początku filmu - czasy co 1 ms tuż przed nim (<see cref="VideoTimestamps.FromFrameCrc"/>).
    /// </summary>
    private async Task RemuxHiddenStartAsync(VideoFile file, ConversionSettings s, string[] inputFlags, double duration,
                                             ContainerInfo source, int videoId)
    {
        ContainerPlan? plan = s.Container;
        VideoTiming timing = await PrepareVideoTimingAsync(file, file.Path, inputFlags, duration, plan, everyPacket: true, videoId)
            .ConfigureAwait(false);

        // Znaczniki czasu obrazu są już przesunięte; opóźnić trzeba tylko dźwięk i napisy
        List<string> options = [.. timing.MuxOptions];
        if (timing.SourceDelayMs != 0)
        {
            options.AddRange(source.AudioAndSubtitles.SelectMany(t => MuxArguments.Delay(t.Id, timing.SourceDelayMs)));
        }

        await ProduceAsync(file.FinalOutputPath, async output =>
        {
            await MuxAsync(MuxArguments.BuildRemux(file.Path, videoId, output, options, plan)).ConfigureAwait(false);

            // mkvmerge bierze wszystkie klatki pliku - także te za końcem listy edycji, których ffmpeg nie wymienia
            await CheckSynchronizationAsync(file, output, timing, duration, allowLongerResult: true).ConfigureAwait(false);
            await WriteTagsAsync(file, output, s).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Dokładność kontroli przy przepisywaniu: czasy w MKV i przesunięcie --sync są zaokrąglone do 1 ms.</summary>
    private const double RemuxToleranceMs = 1.0 + 1e-6;

    private static List<ConversionStage> PlanCopyStages(bool cropped, bool fixDolbyVision, bool withTags)
    {
        List<ConversionStage> stages = [ConversionStage.Analysis];
        if (cropped) stages.Add(ConversionStage.ExtractSource);
        if (fixDolbyVision) stages.AddRange([ConversionStage.DolbyVisionMetadata, ConversionStage.InjectDolbyVision]);
        stages.AddRange([ConversionStage.FrameTiming, ConversionStage.Mux, ConversionStage.SyncCheck]);
        if (withTags) stages.Add(ConversionStage.FileTags);
        return stages;
    }
}
