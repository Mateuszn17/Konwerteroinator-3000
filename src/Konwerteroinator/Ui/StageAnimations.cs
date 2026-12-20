using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Konwerteroinator.Core.Conversion;
using Konwerteroinator.Localization;
using static Konwerteroinator.Ui.AnimScene;

namespace Konwerteroinator.Ui;

/// <summary>
/// Animacje etapów konwersji w sekcji PRZEBIEG KONWERSJI - po jednej na etap
/// (<see cref="ConversionStage"/>), z wariantami: konwersja profilu Dolby Vision
/// i kodowanie z odszumianiem. Wszystkie są zapętlone i zbudowane z prostych
/// kształtów na scenie 640 x 230 (<see cref="AnimScene"/>).
/// </summary>
internal static class StageAnimations
{
    // Paleta programu: czerń, szarości, czerwień
    private static readonly Color Red = Anim.ToColor("#EF4444");
    private static readonly Color DarkRed = Anim.ToColor("#7F1D1D");
    private static readonly Color Gray1 = Anim.ToColor("#141414");
    private static readonly Color Gray2 = Anim.ToColor("#2A2A2A");
    private static readonly Color Gray3 = Anim.ToColor("#3A3A3A");
    private static readonly Color Gray5 = Anim.ToColor("#8A8A8A");

    private static readonly Brush R = Anim.ToBrush("#EF4444");
    private static readonly Brush RD = Anim.ToBrush("#7F1D1D");
    private static readonly Brush G1 = Anim.ToBrush("#141414");
    private static readonly Brush G2 = Anim.ToBrush("#2A2A2A");
    private static readonly Brush G3 = Anim.ToBrush("#3A3A3A");
    private static readonly Brush G5 = Anim.ToBrush("#8A8A8A");
    private static readonly Brush TX = Anim.ToBrush("#EAEAEA");
    private static readonly Brush Box = Anim.ToBrush("#0A0A0A");
    private static readonly Brush Black = Anim.ToBrush("#000000");

    private static readonly DependencyProperty Opacity = UIElement.OpacityProperty;

    /// <summary>
    /// Scena dla etapu; <paramref name="stage"/> = null - plansza spoczynku (konwersja nie trwa).
    /// <paramref name="details"/> wybiera wariant (konwersja profilu DV, odszumianie); null = podstawowy.
    /// </summary>
    public static AnimScene Build(ConversionStage? stage, StageDetails? details)
    {
        var scene = new AnimScene();
        // Treść odsunięta od górnej krawędzi; kodowanie ma u góry pasek klatek, więc bardziej
        Canvas main = scene.Group(scene.Root, 0, stage == ConversionStage.Encode ? 13 : 8);

        switch (stage)
        {
            case null: Idle(scene, main); break;
            case ConversionStage.Analysis: Analysis(scene, main); break;
            case ConversionStage.ExtractSource: Container(scene, main, withAudio: true); break;
            case ConversionStage.DolbyVisionMetadata:
                if (details?.DvSourceProfile is string profile) DolbyVisionConvert(scene, main, profile);
                else Extractor(scene, main, "RPU", "DoVi.bin", "dovi_tool");
                break;
            case ConversionStage.Hdr10PlusMetadata: Hdr10Plus(scene, main); break;
            case ConversionStage.Encode: Encode(scene, main, details?.Denoise ?? false); break;
            case ConversionStage.ExtractEncoded: Container(scene, main, withAudio: false); break;
            case ConversionStage.InjectDolbyVision: Injector(scene, main, "RPU", "DoVi.bin", "dovi_tool"); break;
            case ConversionStage.InjectHdr10Plus: Injector(scene, main, "SEI", "HDR10+.json", "hdr10plus_tool"); break;
            case ConversionStage.FrameTiming: FrameTiming(scene, main); break;
            case ConversionStage.Mux: Mux(scene, main); break;
            case ConversionStage.SyncCheck: SyncCheck(scene, main); break;
            default: FileTags(scene, main); break;
        }
        return scene;
    }

    /// <summary>Chwile poza etapami: spoczynek, pauza kolejki, koniec kolejki.</summary>
    public enum Moment { Idle, Pause, Finish }

    /// <summary>Scena dla chwili poza etapami (<see cref="Moment"/>).</summary>
    public static AnimScene BuildMoment(Moment moment)
    {
        var scene = new AnimScene();
        Canvas main = scene.Group(scene.Root, 0, 8);
        switch (moment)
        {
            case Moment.Pause: Pause(scene, main); break;
            case Moment.Finish: Finish(scene, main); break;
            default: Idle(scene, main); break;
        }
        return scene;
    }

    /// <summary>
    /// Opis etapu pod animacją i używane narzędzia (do nawiasu "Używane narzędzia: ...").
    /// </summary>
    public static (string Text, string Tools) Caption(ConversionStage stage, StageDetails? details)
    {
        string encoder = details?.UsesGpu == true ? "NVENC" : "x265";
        return stage switch
        {
            ConversionStage.Analysis => (Strings.Anim_Analysis, "MediaInfo, mkvmerge"),
            ConversionStage.ExtractSource => (details?.IsCopy == true ? Strings.Anim_CopyCrop : Strings.Anim_ExtractSource, "ffmpeg"),
            ConversionStage.DolbyVisionMetadata => details?.DvSourceProfile is string profile
                ? (string.Format(Strings.Anim_DolbyVisionConvert, profile), "dovi_tool")
                : (Strings.Anim_DolbyVision, "dovi_tool"),
            ConversionStage.Hdr10PlusMetadata => (Strings.Anim_Hdr10Plus, "hdr10plus_tool"),
            ConversionStage.Encode => details?.Denoise == true
                ? (Strings.Anim_EncodeDenoise, $"ffmpeg (hqdn3d), {encoder}")
                : (Strings.Anim_Encode, $"ffmpeg, {encoder}"),
            ConversionStage.ExtractEncoded => (Strings.Anim_ExtractEncoded, "ffmpeg"),
            ConversionStage.InjectDolbyVision => (details?.IsCopy == true ? Strings.Anim_CopyDolbyVision : Strings.Anim_InjectDolbyVision, "dovi_tool"),
            ConversionStage.InjectHdr10Plus => (Strings.Anim_InjectHdr10Plus, "hdr10plus_tool"),
            ConversionStage.FrameTiming => (Strings.Anim_FrameTiming, "ffmpeg, mkvmerge"),
            ConversionStage.Mux => (Strings.Anim_Mux, "mkvmerge"),
            ConversionStage.SyncCheck => (Strings.Anim_SyncCheck, "ffmpeg"),
            _ => (Strings.Anim_FileTags, "mkvpropedit, MediaInfo, ffmpeg"),
        };
    }

    // ---------------------------------------------------------------------
    //  Elementy wspólne
    // ---------------------------------------------------------------------

    /// <summary>Liczba w zapisie ścieżki (kropka dziesiętna niezależnie od języka).</summary>
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Klatka obrazu: ramka, góry i słońce.</summary>
    private static Canvas Frame(AnimScene s, Panel parent, double x, double y, double w, double h, Brush? stroke = null)
    {
        Canvas g = s.Group(parent, x, y);
        s.Rect(g, 0, 0, w, h, G1, stroke ?? G3, radius: 3);
        s.Path(g, $"M{F(w * .12)} {F(h * .82)}L{F(w * .38)} {F(h * .42)}L{F(w * .55)} {F(h * .64)}L{F(w * .7)} {F(h * .48)}L{F(w * .9)} {F(h * .82)}Z", G2);
        s.Circle(g, w * .74, h * .27, h * .1, G3);
        return g;
    }

    /// <summary>Znacznik metadanych (RPU, SEI, profil Dolby Vision).</summary>
    private static Canvas Tag(AnimScene s, Panel parent, double x, double y, string text, bool gray = false, double opacity = 1)
    {
        double w = text.Length > 3 ? 34 : 30;
        Canvas g = s.Group(parent, x, y, opacity);
        s.Rect(g, 0, 0, w, 15, gray ? G2 : RD, gray ? G5 : R, radius: 3);
        s.Text(g, w / 2, 11.5, text, TX, 11, Anchor.Middle);
        return g;
    }

    /// <summary>Stos plików z metadanymi (DoVi.bin, HDR10+.json) z podpisem.</summary>
    private static void FileStack(AnimScene s, Panel parent, double x, double y, string label)
    {
        Canvas g = s.Group(parent, x, y);
        s.Rect(g, 8, 0, 44, 26, G1, G3, radius: 3);
        s.Rect(g, 4, 4, 44, 26, G1, G3, radius: 3);
        s.Rect(g, 0, 8, 44, 26, G1, R, radius: 3);
        s.Text(g, 22, 52, label, G5, 11, Anchor.Middle);
    }

    /// <summary>Równy strumień <paramref name="count"/> klatek przez całą szerokość sceny.</summary>
    private static void FrameStream(AnimScene s, Panel parent, int count, double seconds, double y, Action<Canvas, double>? inner = null)
    {
        for (int i = 0; i < count; i++)
        {
            double begin = -i * seconds / count;
            Canvas g = s.Group(parent);
            s.Move(g, seconds, [(-40, y), (640, y)], begin: begin);
            Frame(s, g, 0, 0, 36, 24);
            inner?.Invoke(g, begin);
        }
    }

    /// <summary>Przerywana linia w miejscu, w którym narzędzie zajmuje się klatkami.</summary>
    private static void Gate(AnimScene s, Panel parent, string tool)
    {
        AnimScene.Dash(s.Line(parent, 310, 55, 310, 165, R, opacity: .6), 4, 4);
        s.Text(parent, 310, 185, tool, G5, 11, Anchor.Middle);
    }

    private static SolidColorBrush Animated(Color color) => new(color);   // pędzel z animowanym kolorem - niezamrożony

    // ---------------------------------------------------------------------
    //  Plansza spoczynku
    // ---------------------------------------------------------------------

    private static void Idle(AnimScene s, Canvas p)
    {
        Canvas g = s.Group(p);
        s.Animate(g, Opacity, 3, [.35, 1, .35]);
        Frame(s, g, 260, 70, 120, 68);
    }

    /// <summary>Pauza kolejki: pulsujący znak pauzy w pierścieniu, od którego odchodzi fala.</summary>
    private static void Pause(AnimScene s, Canvas p)
    {
        const double cx = 320, cy = 100, r = 64, d = 1.6;

        Ellipse ripple = s.Circle(p, cx, cy, r, null, R, 2);
        s.Animate(ripple, Opacity, d, [.5, 0, 0], [0, .7, 1]);
        s.Scale(ripple, d, [1, 1.35, 1.35], [0, .7, 1]);

        Ellipse ring = s.Circle(p, cx, cy, r, null, R, 3);
        s.Animate(ring, Opacity, d, [.9, .35, .9]);

        Canvas bars = s.Group(p);
        s.Rect(bars, cx - 24, cy - 32, 16, 64, R, radius: 4);
        s.Rect(bars, cx + 8, cy - 32, 16, 64, R, radius: 4);
        s.Animate(bars, Opacity, d, [1, .4, 1]);
    }

    /// <summary>
    /// Koniec kolejki: szachownica mety na maszcie. Każda kolumna flagi faluje w pionie
    /// z opóźnieniem względem poprzedniej (fala biegnie od masztu), a cień na kolumnie
    /// udaje fałdy materiału. Przy maszcie flaga prawie się nie rusza.
    /// </summary>
    private static void Finish(AnimScene s, Canvas p)
    {
        const double d = 1.8, poleX = 250, top = 40, cell = 18, lag = .16;
        const int columns = 8, rows = 5, samples = 8;

        Line pole = s.Line(p, poleX, top - 4, poleX, 198, G5, 4);
        pole.StrokeStartLineCap = pole.StrokeEndLineCap = PenLineCap.Round;
        s.Circle(p, poleX, top - 9, 5, R);

        double[] wave = [.. Enumerable.Range(0, samples + 1).Select(k => Math.Sin(2 * Math.PI * k / samples))];
        for (int c = 0; c < columns; c++)
        {
            double amplitude = 1 + c * 1.3, x = poleX + 3 + c * cell, begin = -c * lag;
            Canvas column = s.Group(p);
            for (int row = 0; row < rows; row++) s.Rect(column, x, top + row * cell, cell, cell, (c + row) % 2 == 0 ? TX : G3);
            Rectangle fold = s.Rect(column, x, top, cell, rows * cell, Black, opacity: 0);
            s.Move(column, d, [.. wave.Select(w => (0.0, w * amplitude))], begin: begin);
            s.Animate(fold, Opacity, d, [.. wave.Select(w => Math.Max(0, w) * .35)], begin: begin);
        }
    }

    // ---------------------------------------------------------------------
    //  Analiza pliku
    // ---------------------------------------------------------------------

    private static void Analysis(AnimScene s, Canvas p)
    {
        const double d = 3.5;
        Frame(s, p, 50, 40, 230, 130);
        s.Animate(s.Rect(p, 50, 40, 230, 130, R, opacity: 0), Opacity, d, [0, .1, 0]);
        s.Animate(s.Rect(p, 50, 40, 3, 130, R), Canvas.LeftProperty, d, [50, 277, 50]);

        // Wiersze "parametrów" - neutralne paski zamiast wartości (każdy plik ma inne)
        double[] labels = [46, 62, 38, 54, 70, 44];
        double[] values = [118, 84, 132, 70, 104, 92];
        for (int i = 0; i < labels.Length; i++)
        {
            double k = .08 + i * .11, y = 48 + i * 23;
            Canvas row = s.Group(p, opacity: 0);
            s.Animate(row, Opacity, d, [0, 0, 1, 1, 0], [0, k, k + .04, .94, 1]);
            s.Rect(row, 330, y + 2, 8, 8, R);
            s.Rect(row, 348, y + 1, labels[i], 10, G2, radius: 3);
            Rectangle value = s.Rect(row, 356 + labels[i], y + 1, 0, 10, G3, radius: 3);
            s.Animate(value, FrameworkElement.WidthProperty, d, [0, 0, values[i], values[i], 0], [0, k + .02, k + .1, .94, 1]);
        }
    }

    // ---------------------------------------------------------------------
    //  Ekstrakcja: obraz wychodzi z kontenera
    // ---------------------------------------------------------------------

    private static void Container(AnimScene s, Canvas p, bool withAudio)
    {
        const double d = 4;
        const int count = 7;
        double h = withAudio ? 150 : 96, y0 = withAudio ? 30 : 58;

        s.Rect(p, 40, y0, 280, h, Box, radius: 10);
        Line lane = s.Line(p, 56, y0 + 35, 320, y0 + 35, G2, 26);
        lane.StrokeStartLineCap = lane.StrokeEndLineCap = PenLineCap.Round;

        if (withAudio)
        {
            // Dźwięk i napisy płyną w kontenerze, ale zostają w nim
            Canvas inside = s.ClipGroup(p, 42, y0 + 2, 276, h - 4, 9);
            Path audio = s.Path(inside, "M56 104L306 104", null, G5, 14, .55);
            AnimScene.Dash(audio, 3, 5);
            s.Animate(audio, Shape.StrokeDashOffsetProperty, 1.6, [0, -64 / 14.0]);
            Path subtitles = s.Path(inside, "M56 134L306 134", null, TX, 4, .35);
            AnimScene.Dash(subtitles, 34, 30);
            s.Animate(subtitles, Shape.StrokeDashOffsetProperty, 1.6, [0, -64 / 4.0]);
        }

        for (int i = 0; i < count; i++)
        {
            double begin = -i * d / count;
            Canvas g = s.Group(p);
            s.Move(g, d, [(50, y0 + 23), (640, y0 + 23)], begin: begin);
            s.Animate(g, Opacity, d, [1, 1, 0], [0, .88, 1], begin);
            Frame(s, g, 0, 0, 36, 24);
            s.Animate(s.Rect(g, 0, 0, 36, 24, null, R, radius: 3, opacity: 0), Opacity, d, [0, 0, 1, 1], [0, .44, .47, 1], begin);
        }

        // Ścianki kontenera z otworem na wysokości obrazu
        s.Path(p, $"M320 {F(y0 + 50)}V{F(y0 + h - 10)}a10 10 0 0 1-10 10H50a10 10 0 0 1-10-10V{F(y0 + 10)}a10 10 0 0 1 10-10H310a10 10 0 0 1 10 10V{F(y0 + 20)}",
               null, R, 1.5);
        s.Rect(p, 54, y0 + h - 26, 34, 15, G1, G3, radius: 3);
        s.Text(p, 71, y0 + h - 14.5, "MKV", G5, 11, Anchor.Middle);
    }

    // ---------------------------------------------------------------------
    //  Metadane: wyjmowanie z klatek i wkładanie do klatek
    // ---------------------------------------------------------------------

    private static void Extractor(AnimScene s, Canvas p, string tag, string file, string tool)
    {
        const double d = 4;
        const int count = 6;
        Gate(s, p, tool);
        FileStack(s, p, 520, 14, file);
        FrameStream(s, p, count, d, 110, (g, begin) =>
            s.Animate(Tag(s, g, 3, -20, tag), Opacity, d, [1, 1, 0, 0], [0, .49, .5, 1], begin));

        for (int i = 0; i < count; i++)
        {
            double begin = -i * d / count;
            Canvas flying = s.Group(p, opacity: 0);
            s.Move(flying, d, [(296, 90), (296, 90), (524, 22), (524, 22)], [0, .49, .72, 1], begin);
            s.Animate(flying, Opacity, d, [0, 0, 1, 1, 0, 0], [0, .49, .5, .71, .72, 1], begin);
            Tag(s, flying, 0, 0, tag);
        }
    }

    /// <summary>
    /// Wyjmowanie RPU z konwersją profilu: znacznik profilu źródła w drodze do DoVi.bin
    /// przechodzi przez węzeł konwersji i wychodzi z niego jako profil 8.1.
    /// </summary>
    private static void DolbyVisionConvert(AnimScene s, Canvas p, string profile)
    {
        const double d = 4, nx = 418, ny = 63;
        const int count = 6;
        string source = "P" + profile;
        Gate(s, p, "dovi_tool");
        FileStack(s, p, 520, 14, "DoVi.bin");

        Canvas node = s.Group(p, nx, ny);
        s.Circle(node, 0, 0, 15, Box, G3);
        Canvas arcs = s.Group(node);
        s.Path(arcs, "M0 -15A15 15 0 0 1 15 0", null, R, 2);
        s.Path(arcs, "M0 15A15 15 0 0 1 -15 0", null, R, 2);
        s.Spin(arcs, 2.4, 0, 0);
        Ellipse ring = s.Circle(node, 0, 0, 15, null, R);
        ring.Opacity = 0;
        s.Animate(ring, Opacity, d / count, [0, 0, .9, 0], [0, .55, .62, 1]);
        s.Scale(ring, d / count, [1, 1, 1, 26 / 15.0], [0, .55, .62, 1]);

        FrameStream(s, p, count, d, 110, (g, begin) =>
            s.Animate(Tag(s, g, 3, -20, source, gray: true), Opacity, d, [1, 1, 0, 0], [0, .49, .5, 1], begin));

        for (int i = 0; i < count; i++)
        {
            double begin = -i * d / count;
            double[] path = [0, .49, .6, .72, 1];
            Canvas before = s.Group(p, opacity: 0);
            s.Move(before, d, [(296, 90), (296, 90), (nx - 15, ny - 7), (522, 22), (522, 22)], path, begin);
            s.Animate(before, Opacity, d, [0, 0, 1, 1, 0, 0], [0, .49, .5, .595, .6, 1], begin);
            Tag(s, before, 0, 0, source, gray: true);

            Canvas after = s.Group(p, opacity: 0);
            s.Move(after, d, [(296, 90), (296, 90), (nx - 17, ny - 7), (522, 22), (522, 22)], path, begin);
            s.Animate(after, Opacity, d, [0, 0, 1, 1, 0, 0], [0, .595, .6, .71, .72, 1], begin);
            Tag(s, after, 0, 0, "P8.1");
        }
    }

    private static void Injector(AnimScene s, Canvas p, string tag, string file, string tool)
    {
        const double d = 4;
        const int count = 6;
        Gate(s, p, tool);
        FrameStream(s, p, count, d, 110, (g, begin) =>
            s.Animate(Tag(s, g, 3, -20, tag, opacity: 0), Opacity, d, [0, 0, 1, 1], [0, .49, .5, 1], begin));

        for (int i = 0; i < count; i++)
        {
            double begin = -i * d / count;
            Canvas flying = s.Group(p, opacity: 0);
            s.Move(flying, d, [(44, 22), (44, 22), (296, 90), (296, 90)], [0, .28, .49, 1], begin);
            s.Animate(flying, Opacity, d, [0, 0, 1, 1, 0, 0], [0, .28, .29, .49, .5, 1], begin);
            Tag(s, flying, 0, 0, tag);
        }
        FileStack(s, p, 40, 14, file);
    }

    // ---------------------------------------------------------------------
    //  Metadane HDR10+: jasność scen
    // ---------------------------------------------------------------------

    private static void Hdr10Plus(AnimScene s, Canvas p)
    {
        const double d = 4, H = 130, top = 30;
        static double CurveY(double x) => 150 - (38 + 30 * Math.Sin(x / 26) + 18 * Math.Sin(x / 9 + 1));

        s.Line(p, 40, 160, 400, 160, G2);
        s.Line(p, 40, 30, 40, 160, G2);
        var curve = new System.Text.StringBuilder("M40 160");
        for (int x = 40; x <= 400; x += 6) curve.Append($"L{x} {F(CurveY(x))}");
        Path line = s.Path(p, curve.ToString(), null, R, 2);
        AnimScene.Dash(line, 1200, 1200);
        s.Animate(line, Shape.StrokeDashOffsetProperty, d, [600, 0, 0], [0, .82, 1]);   // 1200 jednostek / grubość 2

        Line scan = s.Line(p, 40, 30, 40, 160, R, opacity: .5);
        s.Animate(scan, System.Windows.Shapes.Line.X1Property, d, [40, 400, 400], [0, .82, 1]);
        s.Animate(scan, System.Windows.Shapes.Line.X2Property, d, [40, 400, 400], [0, .82, 1]);

        // Jasność w miejscu skanu: miernik i słońce
        const int samples = 16;
        var brightness = new List<double>();
        var times = new List<double>();
        for (int i = 0; i <= samples; i++)
        {
            double x = 40 + 360.0 * i / samples;
            brightness.Add(Math.Clamp((150 - CurveY(x) + 10) / 96, .05, 1));
            times.Add(.82 * i / samples);
        }
        brightness.Add(brightness[^1]);
        times.Add(1);
        double[] kt = [.. times];

        s.Rect(p, 450, top, 26, H, G1, G3, radius: 6);
        for (int i = 1; i < 5; i++) s.Line(p, 478, top + H * i / 5, 484, top + H * i / 5, G3);
        Rectangle fill = s.Rect(p, 453, top + 3, 20, 0, R, radius: 4);
        s.Animate(fill, FrameworkElement.HeightProperty, d, [.. brightness.Select(b => (H - 6) * b)], kt);
        s.Animate(fill, Canvas.TopProperty, d, [.. brightness.Select(b => top + 3 + (H - 6) * (1 - b))], kt);

        double[] glow = [.. brightness.Select(b => .15 + .85 * b)];
        Canvas rays = s.Group(p);
        for (int i = 0; i < 12; i++)
        {
            double a = i * Math.PI / 6, c = Math.Cos(a), n = Math.Sin(a);
            Line ray = s.Line(rays, 570 + c * 26, 95 + n * 26, 570 + c * 40, 95 + n * 40, R, 3);
            ray.StrokeStartLineCap = ray.StrokeEndLineCap = PenLineCap.Round;
        }
        s.Animate(rays, Opacity, d, glow, kt);
        s.Animate(s.Circle(p, 570, 95, 18, R), Opacity, d, glow, kt);
        s.Circle(p, 570, 95, 18, null, R);
    }

    // ---------------------------------------------------------------------
    //  KODOWANIE (najdłuższy etap - najbogatsza animacja)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Cykl 9 s: (odszumianie) → bloki klatki po kolei z podziałami i wektorami ruchu →
    /// klatka leci na stos po prawej i wyostrza się z mozaiki → po chwili trafia do kontenera.
    /// U góry szereg klatek I/P/B (wysokość = rozmiar) z ramką bieżącej klatki, na dole bitrate.
    /// </summary>
    private static void Encode(AnimScene s, Canvas p, bool denoise)
    {
        const double d = 9, FY = 46;
        const int N = 20;
        double g0 = denoise ? .17 : .04, step = denoise ? .0145 : .018;
        static double Q(double x) => x * 8 / 9;   // momenty pierwszych 8 s cyklu

        // ----- Szereg klatek: ramka przechodzi o jedną klatkę na cykl -----
        const string types = "IBBPBBPBBPBBIBBPBBPB";
        for (int i = 0; i < N; i++)
        {
            double x = 40 + i * 28, h = types[i] == 'I' ? 14 : types[i] == 'P' ? 9 : 5;
            SolidColorBrush tile = Animated(Gray2);
            s.Rect(p, x, 24 - h, 20, h, tile, G3, radius: 2);
            s.AnimateColor(tile, d * N, [Gray2, DarkRed, DarkRed], [0, (i + 1.0) / N, 1], discrete: true);
            s.Text(p, x + 10, 8, types[i].ToString(), types[i] == 'I' ? TX : G5, 11, Anchor.Middle);
        }
        Canvas marker = s.Group(s.ClipGroup(p, 34, -12, 572, 46));
        s.Move(marker, d * N, [.. Enumerable.Range(0, N).Select(i => (i * 28.0, 0.0))],
               [.. Enumerable.Range(0, N).Select(i => (double)i / N)], discrete: true);
        s.Rect(marker, 36, -5, 28, 32, null, R, 1.5, radius: 4);
        AnimScene.Dash(s.Path(marker, "M48 27Q34 33 22 27", null, R, 1.2), 2, 2);
        AnimScene.Dash(s.Path(marker, "M52 27Q80 34 106 27", null, R, 1.2), 2, 2);
        s.Circle(marker, 22, 27, 2, R);
        s.Circle(marker, 106, 27, 2, R);

        // ----- Klatka i jej bloki -----
        Frame(s, p, 40, FY, 240, 136);
        if (denoise)
        {
            for (int i = 0; i < 140; i++)
            {
                double x = 42 + (i * 53) % 236, y = FY + 2 + (i * 37) % 132, k = .02 + .12 * (x - 40) / 240;
                s.Animate(s.Rect(p, x, y, 2, 2, i % 3 != 0 ? G5 : TX, opacity: 0), Opacity, d,
                          [.75, .75, 0, 0, .75], [0, Q(k), Q(k + .006), .97, 1]);
            }
            Canvas sweep = s.Group(p, opacity: 0);
            s.Animate(sweep, Opacity, d, [0, 1, 1, 0, 0], [0, Q(.01), Q(.14), Q(.15), 1]);
            s.Animate(s.Rect(sweep, 40, FY, 3, 136, TX), Canvas.LeftProperty, d, [40, 40, 277, 277], [0, Q(.02), Q(.14), 1]);
        }
        for (int i = 0; i < 32; i++)
        {
            int c = i % 8, r = i / 8;
            double k = g0 + i * step, x = 40 + c * 30, y = FY + r * 34;
            Canvas block = s.Group(p, opacity: 0);
            s.Animate(block, Opacity, d, [0, 0, .9, .22, .22, 0, 0], [0, Q(k), Q(k + .012), Q(k + .05), Q(.84), Q(.86), 1]);
            s.Rect(block, x, y, 30, 34, R, Black);
            if (i * 3 % 5 == 0) s.Path(block, $"M{F(x + 15)} {F(y)}V{F(y + 34)}M{F(x)} {F(y + 17)}H{F(x + 30)}", null, Black, 1.5);

            if (i * 5 % 7 < 2)
            {
                double cx = x + 15, cy = y + 17, dx = (i * 7 % 9 - 4) * 2.5, dy = (i * 11 % 7 - 3) * 2.5;
                Canvas vector = s.Group(p, opacity: 0);
                s.Animate(vector, Opacity, d, [0, 0, 1, 0, 0], [0, Q(k), Q(k + .02), Q(k + .09), 1]);
                s.Line(vector, cx, cy, cx + dx, cy + dy, TX, 1.5);
                s.Circle(vector, cx + dx, cy + dy, 2, TX);
            }
        }
        double gEnd = g0 + 32 * step;
        Rectangle scanLine = s.Rect(p, 40, FY, 240, 2, R, opacity: 0);
        s.Animate(scanLine, Opacity, d, [0, 0, 1, 1, 0, 0], [0, Q(g0 - .01), Q(g0), Q(gEnd), Q(gEnd + .01), 1]);
        s.Animate(scanLine, Canvas.TopProperty, d, [FY, FY, FY + 134, FY + 134], [0, Q(g0), Q(gEnd), 1]);

        for (int i = 0; i < 3; i++)
        {
            s.Animate(s.Path(p, $"M{300 + i * 14} {F(FY + 56)}l9 14l-9 14", null, R, 2, .2), Opacity, 1.2,
                      [.15, 1, .15], begin: -1.2 + i * .2);
        }

        // ----- Stos gotowych klatek: przednia wyostrza się z mozaiki -----
        const double ox = 412, oy = 58;
        Canvas output = s.Group(p, ox, oy);
        Frame(s, output, 12, -12, 120, 68);
        Frame(s, output, 6, -6, 120, 68);
        Frame(s, output, 0, 0, 120, 68);
        Brush[] shades = [Anim.ToBrush("#202020"), G2, G3, Anim.ToBrush("#1A1A1A"), Anim.ToBrush("#262626"), Anim.ToBrush("#303030")];
        for (int i = 0; i < 18; i++)
        {
            double k = .81 + i * 7 % 18 * .004;
            s.Animate(s.Rect(output, i % 6 * 20, i / 6 * 22.67, 20, 22.67, shades[i * 5 % 6]), Opacity, d,
                      [1, 1, 0, 0, 1], [0, Q(k), Q(k + .02), .97, 1]);
        }
        SolidColorBrush border = Animated(Gray3);
        s.Rect(output, 0, 0, 120, 68, null, border, radius: 3);
        s.AnimateColor(border, d, [Gray3, Gray3, Red, Red, Gray3], [0, .711, .729, .893, .91]);

        // ----- Kontener: każda gotowa klatka dokłada kreskę -----
        const double cx0 = 430, cy0 = 158;
        SolidColorBrush boxBorder = Animated(Gray3);
        s.Rect(p, cx0, cy0, 150, 44, Box, boxBorder, radius: 8);
        s.AnimateColor(boxBorder, d, [Gray3, Gray3, Red, Gray3, Gray3], [0, .958, .965, .99, 1]);
        s.Rect(p, cx0 + 8, cy0 + 15, 34, 15, G1, G3, radius: 3);
        s.Text(p, cx0 + 25, cy0 + 26.5, "MKV", G5, 11, Anchor.Middle);
        for (int i = 0; i < N; i++)
        {
            s.Animate(s.Rect(p, cx0 + 50 + i * 4.6, cy0 + 10, 3, 24, RD, radius: 1, opacity: 0), Opacity, d * N,
                      [0, 1, 1], [0, (i + .96) / N, 1], discrete: true);
        }

        // Klatka ze stosu do kontenera (sekundę po wyostrzeniu)
        Canvas toBox = s.Group(p, opacity: 0);
        s.Move(toBox, d, [(ox + 40, oy + 22), (ox + 40, oy + 22), (cx0 + 52, cy0 + 10), (cx0 + 52, cy0 + 10)], [0, .893, .96, 1]);
        s.Animate(toBox, Opacity, d, [0, 0, 1, 1, 0, 0], [0, .892, .893, .96, .965, 1]);
        Canvas small = s.Group(toBox);
        s.Scale(small, d, [1, 1, .45, .45], [0, .893, .96, 1]);
        s.Rect(small, 0, 0, 40, 23, G1, R, 1.5, radius: 2);
        s.Path(small, "M5 19L15 9L22 15L28 11L36 19Z", G2);

        // Zakodowana klatka z pola bloków na stos
        Canvas toStack = s.Group(p, opacity: 0);
        s.Move(toStack, d, [(40, FY), (40, FY), (ox, oy), (ox, oy)], [0, Q(.66), Q(.8), 1]);
        s.Animate(toStack, Opacity, d, [0, 0, 1, 1, 0, 0], [0, Q(.65), Q(.66), Q(.8), Q(.81), 1]);
        Canvas big = s.Group(toStack);
        s.Scale(big, d, [1, 1, .5, .5], [0, Q(.66), Q(.8), 1]);
        var tint = new SolidColorBrush(DarkRed) { Opacity = .35 };
        tint.Freeze();
        s.Rect(big, 0, 0, 240, 136, tint, R, 2, radius: 3);

        // ----- Bitrate -----
        int[] heights = [8, 14, 6, 18, 10, 7, 15, 9, 5, 12];
        var area = new System.Text.StringBuilder("M0 214");
        var edge = new System.Text.StringBuilder();
        for (int i = 0; i <= 90; i++)
        {
            string point = $"{i * 10} {F(214 - heights[i % 10] * 1.1)}";
            area.Append('L').Append(point);
            edge.Append(i == 0 ? 'M' : 'L').Append(point);
        }
        area.Append("L900 214Z");
        Canvas chart = s.Group(s.ClipGroup(p, 40, 188, 240, 27));
        s.Move(chart, 2, [(40, 0), (-60, 0)]);
        s.Path(chart, area.ToString(), RD, opacity: .55);
        s.Path(chart, edge.ToString(), null, R, 1.5);
    }

    // ---------------------------------------------------------------------
    //  Czasy klatek, mux, synchronizacja
    // ---------------------------------------------------------------------

    private static void FrameTiming(AnimScene s, Canvas p)
    {
        const double d = 5;
        s.Line(p, 40, 150, 600, 150, G3);
        for (int x = 40; x <= 600; x += 20) s.Line(p, x, 150, x, (x - 40) % 100 != 0 ? 155 : 160, G3);
        for (int x = 40; x <= 600; x += 100) s.Text(p, x, 176, $"{(x - 40) * 2} ms", G5, 11, Anchor.Middle);

        // Klatki opadają na oś w nierównych odstępach (zmienne tempo)
        int i = 0;
        for (double x = 46; x < 592; x += 15 + i * 7 % 5 * 2, i++)
        {
            double k = .04 + .8 * (x - 40) / 560, k2 = k + .03;
            Canvas g = s.Group(p, opacity: 0);
            s.Move(g, d, [(0, -34), (0, -34), (0, 0), (0, 0)], [0, k, k2, 1]);
            s.Animate(g, Opacity, d, [0, 0, 1, 1, 0], [0, k, k2, .95, 1]);
            s.Rect(g, x - 4, 130, 8, 18, RD, R, radius: 1);
        }
        s.Move(s.Line(p, 40, 60, 40, 150, R), d, [(0, 0), (560, 0), (560, 0)], [0, .86, 1]);
    }

    private static void Mux(AnimScene s, Canvas p)
    {
        (string Data, Brush Color, double Width, double Dash, double Gap, string Label, double Y, double Opacity)[] lanes =
        [
            ("M20 70C300 70 380 78 462 90", R, 10, 22, 10, Strings.Anim_LabelVideo, 58, .85),
            ("M20 110L462 110", G5, 14, 3, 5, Strings.Anim_LabelAudio, 96, .85),
            ("M20 150C300 150 380 142 462 130", TX, 4, 34, 30, Strings.Anim_LabelSubtitles, 140, .5),
        ];
        foreach (var lane in lanes)
        {
            Path path = s.Path(p, lane.Data, null, lane.Color, lane.Width, lane.Opacity);
            path.StrokeStartLineCap = path.StrokeEndLineCap = PenLineCap.Flat;
            AnimScene.Dash(path, lane.Dash, lane.Gap);
            s.Animate(path, Shape.StrokeDashOffsetProperty, 1.6, [0, -64 / lane.Width]);
            s.Text(p, 20, lane.Y, lane.Label, G5, 11);
        }

        SolidColorBrush border = Animated(Red);
        s.Rect(p, 460, 45, 150, 120, Box, border, radius: 8);
        s.Animate(border, Brush.OpacityProperty, 1.6, [1, .35, 1]);
        (Brush Color, double Y)[] tracks = [(R, 82), (G5, 102), (TX, 122)];
        for (int i = 0; i < tracks.Length; i++)
        {
            s.Animate(s.Rect(p, 480, tracks[i].Y, 6, 8, tracks[i].Color, radius: 2, opacity: .7), FrameworkElement.WidthProperty,
                      3, [6, 110, 110], [0, .8, 1], -i * .3);
        }
        s.Text(p, 535, 152, "FINAL.mkv", TX, 12, Anchor.Middle);
    }

    private static void SyncCheck(AnimScene s, Canvas p)
    {
        const double d = 4, cx = 555, cy = 96, r = 52;

        // Klatki wyniku nad osią czasu źródła - skan sprawdza każdą
        s.Line(p, 40, 140, 470, 140, G3);
        for (int x = 40; x <= 470; x += 10) s.Line(p, x, 140, x, (x - 40) % 50 != 0 ? 144 : 149, G3);
        s.Text(p, 40, 166, Strings.Anim_LabelSourceTime, G5, 11);
        s.Text(p, 40, 38, Strings.Anim_LabelVideo, G5, 11);
        for (int x = 45; x < 450; x += 50)
        {
            double c = x + 15, k = (c - 40) / 430 * .9;
            Frame(s, p, x, 46, 30, 20);
            s.Path(p, $"M{F(c - 4)} 132l4 6l4-6z", G5);
            Canvas check = s.Group(p, opacity: 0);
            s.Animate(check, Opacity, d, [0, 0, 1, 1, 0], [0, k, k + .02, .96, 1]);
            AnimScene.Dash(s.Line(check, c, 67, c, 130, R, opacity: .75), 3, 3);
            s.Path(check, $"M{F(c + 5)} 96l4 4l8-9", null, TX, 2);
        }
        s.Move(s.Line(p, 40, 40, 40, 150, R, 2), d, [(0, 0), (430, 0), (430, 0)], [0, .9, 1]);

        // Zegar
        s.Circle(p, cx, cy, r, G1, G3, 2);
        for (int i = 0; i < 60; i++)
        {
            double a = i * Math.PI / 30, c = Math.Cos(a), n = Math.Sin(a);
            bool hour = i % 5 == 0;
            double r1 = hour ? r - 10 : r - 5;
            s.Line(p, cx + c * r1, cy + n * r1, cx + c * (r - 2), cy + n * (r - 2), hour ? G5 : G2, hour ? 2 : 1);
        }
        Canvas second = s.Group(p);
        Line secondHand = s.Line(second, cx, cy + 8, cx, cy - r + 12, R, 2.5);
        secondHand.StrokeStartLineCap = secondHand.StrokeEndLineCap = PenLineCap.Round;
        s.Spin(second, d, cx, cy);
        Canvas minute = s.Group(p);
        Line minuteHand = s.Line(minute, cx, cy, cx, cy - r + 26, TX, 3);
        minuteHand.StrokeStartLineCap = minuteHand.StrokeEndLineCap = PenLineCap.Round;
        s.Spin(minute, d * 12, cx, cy);
        s.Circle(p, cx, cy, 4, R);
        s.Text(p, cx, cy + r + 22, "Δt", TX, 12, Anchor.Middle);   // bez wartości - każdy plik ma inną
    }

    // ---------------------------------------------------------------------
    //  Opis pliku: zawieszka z opisem przyczepiana do gotowego pliku
    // ---------------------------------------------------------------------

    private static void FileTags(AnimScene s, Canvas p)
    {
        const double d = 5;

        // Gotowy plik - ścieżki stoją, film jest już złożony i sprawdzony
        s.Rect(p, 70, 40, 190, 130, Box, R, 1.5, radius: 8);
        s.Animate(s.Rect(p, 70, 40, 190, 130, R, radius: 8, opacity: 0), Opacity, d, [0, 0, .16, 0, 0], [0, .7, .74, .84, 1]);
        s.Rect(p, 86, 68, 158, 10, R, radius: 2, opacity: .7);
        s.Rect(p, 86, 92, 158, 10, G5, radius: 2, opacity: .7);
        s.Rect(p, 86, 116, 158, 10, TX, radius: 2, opacity: .5);
        s.Rect(p, 86, 144, 34, 15, G1, G3, radius: 3);
        s.Text(p, 103, 155.5, "MKV", G5, 11, Anchor.Middle);
        s.Text(p, 165, 192, "FINAL.mkv", TX, 12, Anchor.Middle);

        // Sznurek pojawia się, gdy zawieszka dojedzie do pliku
        s.Animate(s.Path(p, "M260 96C276 88 290 94 302 105", null, G5, 1.5, 0), Opacity, d, [0, 0, 1, 1, 0, 0], [0, .7, .72, .92, .97, 1]);

        // Zawieszka: linie opisu wpisują się po kolei (neutralne paski - każdy plik ma inny opis),
        // potem całość podjeżdża do pliku i chwilę się buja
        Canvas tag = s.Group(p, opacity: 0);
        s.Animate(tag, Opacity, d, [0, 1, 1, 0, 0], [0, .06, .92, .97, 1]);
        s.Move(tag, d, [(0, 0), (0, 0), (-120, 0), (-120, 0)], [0, .58, .7, 1]);
        Canvas swing = s.Group(tag);
        s.Swing(swing, d, 422, 105, [0, 0, 7, -4, 2, 0, 0], [0, .7, .75, .8, .85, .9, 1]);
        s.Path(swing, "M426 60H576V150H426L406 130V80Z", G1, R, 1.5);
        s.Circle(swing, 422, 105, 5, Black, G3, 1.5);
        (double Width, Color Done)[] lines = [(100, Gray5), (72, Gray3), (112, Gray3), (56, Gray3)];
        for (int i = 0; i < lines.Length; i++)
        {
            double k = .1 + i * .11;
            SolidColorBrush ink = Animated(Red);
            Rectangle line = s.Rect(swing, 442, 76 + i * 18, 0, 8, ink, radius: 3);
            s.Animate(line, FrameworkElement.WidthProperty, d, [0, 0, lines[i].Width, lines[i].Width], [0, k, k + .1, 1]);
            s.AnimateColor(ink, d, [Red, Red, lines[i].Done, lines[i].Done], [0, k + .1, k + .14, 1]);
        }
    }
}
