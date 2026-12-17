using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Konwerteroinator.Core;
using Konwerteroinator.Core.Container;
using Konwerteroinator.Localization;
using Konwerteroinator.Ui;

namespace Konwerteroinator;

/// <summary>Rodzaj wiersza w zakładce KONTENER.</summary>
public enum ContainerRowKind
{
    Video,
    Audio,
    Subtitles,
    Attachment,
    Chapters,
}

/// <summary>Co stanie się z elementem przy składaniu pliku wynikowego.</summary>
public enum ContainerOutcome
{
    /// <summary>Przepisany bez zmian.</summary>
    Copied,

    /// <summary>Kodowany od nowa (wideo w trybach JAKOŚĆ i ROZMIAR).</summary>
    Encoded,

    /// <summary>Nie trafi do wyniku.</summary>
    Skipped,

    /// <summary>Wideo, dopóki nie wybrano trybu konwersji.</summary>
    Undecided,
}

/// <summary>
/// Wiersz listy w zakładce KONTENER: ścieżka, załącznik albo rozdziały.
/// Kontrolki w wierszu są powiązane z właściwościami ({Binding Keep} itd.)
/// w obie strony - kliknięcie w pole wyboru zmienia właściwość, a zmiana
/// właściwości w kodzie odświeża kontrolkę (zdarzenie PropertyChanged).
/// </summary>
public sealed class ContainerRow : INotifyPropertyChanged
{
    /// <summary>Szerokość paska udziału w rozmiarze pliku (px) - ta sama co w XAML.</summary>
    public const double SizeBarMaxWidth = 72;

    private static readonly Brush EncodedText = Anim.ToBrush("#F87171"), EncodedLine = Anim.ToBrush("#EF4444");
    private static readonly Brush CopiedText = Anim.ToBrush("#D4D4D8"), CopiedLine = Anim.ToBrush("#3A3A3A");
    private static readonly Brush SkippedText = Anim.ToBrush("#7A7A7A"), SkippedLine = Anim.ToBrush("#242424");

    private bool _keep = true;
    private TrackLanguage _language = TrackLanguages.Find(TrackLanguages.Undetermined);
    private string _name = "";
    private bool _isDefault;
    private bool _isForced;
    private long? _sizeBytes;
    private double _sizeShare;
    private bool _isEditable;
    private bool _isMeasuring;
    private string _details = "";
    private ContainerOutcome _videoOutcome = ContainerOutcome.Undecided;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ContainerRowKind Kind { get; init; }

    /// <summary>Numer ścieżki albo załącznika w jego pliku (numeracja mkvmerge).</summary>
    public int Id { get; init; }

    /// <summary>Plik, z którego pochodzi element - daje wierszowi kolor i podpis.</summary>
    public required ContainerSource Source { get; init; }

    /// <summary>Dodany plik, z którego pochodzi ścieżka; pusty = film.</summary>
    public string File => Source.File;

    /// <summary>Kodek ścieżki albo nazwa pliku załącznika.</summary>
    public string Title { get; init; } = "";

    /// <summary>Szczegóły obok tytułu: kanały, próbkowanie, bitrate, wymiary; przy wideo filmu także to, co z niego powstanie.</summary>
    public string Details
    {
        get => _details;
        set => Set(ref _details, value);
    }

    /// <summary>Kodek w nazewnictwie mkvmerge - trafia do planu.</summary>
    public string Codec { get; init; } = "";

    /// <summary>Lista języków do wyboru - wspólna lista plus język ścieżki, jeśli go na niej nie ma.</summary>
    public IReadOnlyList<TrackLanguage> LanguageChoices { get; private init; } = TrackLanguages.Common;

    public bool IsTrack => Kind is ContainerRowKind.Audio or ContainerRowKind.Subtitles;
    public bool IsExternal => File.Length > 0;

    /// <summary>Wideo filmu - jedyne, które trafia do wyniku; wideo dodanego pliku jest tylko pokazane.</summary>
    public bool IsMainVideo => Kind == ContainerRowKind.Video && !IsExternal;

    public bool HasLanguage => IsTrack || IsMainVideo;

    public string KindLabel => Kind switch
    {
        ContainerRowKind.Video => Strings.Container_BadgeVideo,
        ContainerRowKind.Audio => Strings.Container_BadgeAudio,
        ContainerRowKind.Subtitles => Strings.Container_BadgeSubtitles,
        ContainerRowKind.Attachment => Strings.Container_BadgeAttachment,
        _ => Strings.Container_BadgeChapters,
    };

    // ----- Co stanie się z elementem -----

    /// <summary>Los wideo filmu - zależy od trybu konwersji, więc ustawia go okno.</summary>
    public ContainerOutcome VideoOutcome
    {
        get => _videoOutcome;
        set
        {
            if (Set(ref _videoOutcome, value)) RaiseOutcomeChanged();
        }
    }

    /// <summary>
    /// Przy wyłączonej edycji do wyniku trafia wszystko z filmu i nic z dodanych
    /// plików, niezależnie od zaznaczeń na liście.
    /// </summary>
    public ContainerOutcome Outcome
    {
        get
        {
            if (IsMainVideo) return VideoOutcome;
            bool included = IsExternal ? IsEditable && Keep : !IsEditable || Keep;
            return included ? ContainerOutcome.Copied : ContainerOutcome.Skipped;
        }
    }

    public bool IsSkipped => Outcome == ContainerOutcome.Skipped;

    public string OutcomeText => Outcome switch
    {
        ContainerOutcome.Encoded => Strings.Container_OutcomeEncoded,
        ContainerOutcome.Copied => Strings.Container_OutcomeCopied,
        ContainerOutcome.Undecided => Strings.Container_OutcomeUndecided,
        _ => Strings.Container_OutcomeSkipped,
    };

    public string OutcomeTooltip => Outcome switch
    {
        ContainerOutcome.Encoded => Strings.Container_OutcomeEncodedTooltip,
        ContainerOutcome.Copied => Strings.Container_OutcomeCopiedTooltip,
        ContainerOutcome.Undecided => Strings.Container_OutcomeUndecidedTooltip,
        _ when Kind == ContainerRowKind.Video => Strings.Container_OutcomeOtherVideoTooltip,
        _ => Strings.Container_OutcomeSkippedTooltip,
    };

    public Brush OutcomeBrush => Outcome switch
    {
        ContainerOutcome.Encoded => EncodedText,
        ContainerOutcome.Skipped => SkippedText,
        _ => CopiedText,
    };

    public Brush OutcomeLine => Outcome switch
    {
        ContainerOutcome.Encoded => EncodedLine,
        ContainerOutcome.Skipped => SkippedLine,
        _ => CopiedLine,
    };

    private void RaiseOutcomeChanged()
    {
        foreach (string name in (string[])[nameof(Outcome), nameof(IsSkipped), nameof(OutcomeText), nameof(OutcomeTooltip),
                                           nameof(OutcomeBrush), nameof(OutcomeLine)])
        {
            OnPropertyChanged(name);
        }
    }

    // ----- Wartości edytowane przez użytkownika -----

    /// <summary>false = element nie trafi do wyniku. Wideo filmu zostaje zawsze, wideo dodanego pliku - nigdy.</summary>
    public bool Keep
    {
        get => _keep;
        set
        {
            if (Set(ref _keep, value)) RaiseOutcomeChanged();
        }
    }

    public TrackLanguage Language
    {
        get => _language;
        set => Set(ref _language, value);
    }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public bool IsDefault
    {
        get => _isDefault;
        set => Set(ref _isDefault, value);
    }

    public bool IsForced
    {
        get => _isForced;
        set => Set(ref _isForced, value);
    }

    // ----- Rozmiar -----

    /// <summary>Rozmiar w bajtach; null = nieznany (jeszcze niezmierzony albo nie dotyczy).</summary>
    public long? SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (Set(ref _sizeBytes, value)) OnPropertyChanged(nameof(SizeText));
        }
    }

    /// <summary>Udział w rozmiarze pliku źródłowego, 0-1.</summary>
    public double SizeShare
    {
        get => _sizeShare;
        set
        {
            if (Set(ref _sizeShare, Math.Clamp(value, 0, 1))) OnPropertyChanged(nameof(SizeBarWidth));
        }
    }

    /// <summary>Trwa pomiar rozmiaru - zamiast "---" pokazujemy, że wynik jest w drodze.</summary>
    public bool IsMeasuring
    {
        get => _isMeasuring;
        set
        {
            if (Set(ref _isMeasuring, value)) OnPropertyChanged(nameof(SizeText));
        }
    }

    public string SizeText => Kind == ContainerRowKind.Chapters ? ""
                            : SizeBytes is null && IsMeasuring ? Strings.Container_Measuring
                            : DisplayFormat.Size(SizeBytes);

    public double SizeBarWidth => SizeShare * SizeBarMaxWidth;

    // ----- Co można zmieniać (zależy od przełącznika i rodzaju wiersza) -----

    /// <summary>Włączona edycja zawartości - inaczej wiersz tylko pokazuje stan źródła.</summary>
    public bool IsEditable
    {
        get => _isEditable;
        set
        {
            if (!Set(ref _isEditable, value)) return;
            OnPropertyChanged(nameof(CanToggleKeep));
            OnPropertyChanged(nameof(CanEditLanguage));
            OnPropertyChanged(nameof(CanEditFlags));
            OnPropertyChanged(nameof(CanMove));
            RaiseOutcomeChanged();
        }
    }

    public bool CanToggleKeep => IsEditable && Kind != ContainerRowKind.Video;
    public bool CanEditLanguage => IsEditable && HasLanguage;
    public bool CanEditFlags => IsEditable && IsTrack;
    public bool CanMove => IsEditable && IsTrack;

    /// <summary>Druga linia wiersza (plik źródłowy, język, nazwa, flagi) - tylko ścieżki.</summary>
    public bool HasSecondLine => IsTrack || Kind == ContainerRowKind.Video;

    public Visibility LanguageVisibility => HasLanguage ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FlagsVisibility => IsTrack ? Visibility.Visible : Visibility.Hidden;
    public Visibility MoveVisibility => IsTrack ? Visibility.Visible : Visibility.Hidden;
    public Visibility RemoveVisibility => IsExternal && IsTrack ? Visibility.Visible : Visibility.Collapsed;

    // ---------------------------------------------------------------------
    //  Tworzenie wierszy
    // ---------------------------------------------------------------------

    /// <summary>Wiersz ścieżki z właściwościami z planu i opisem ze ścieżki pliku (o ile jest znana).</summary>
    public static ContainerRow ForTrack(ContainerSource source, PlannedTrack planned, ContainerTrack? track, double? durationSeconds) => new()
    {
        Source = source,
        Kind = planned.Kind == TrackKind.Audio ? ContainerRowKind.Audio : ContainerRowKind.Subtitles,
        Id = planned.Id,
        Title = planned.Codec,
        Codec = planned.Codec,
        Details = DescribeTrack(track, durationSeconds),
        LanguageChoices = ChoicesWith(planned.Language),
        _keep = planned.Keep,
        _language = TrackLanguages.Find(planned.Language),
        _name = planned.Name,
        _isDefault = planned.IsDefault,
        _isForced = planned.IsForced,
        _sizeBytes = track?.SizeBytes,
    };

    /// <summary>Wiersz wideo filmu - kodek i rozmiar dotyczą wideo w źródle; co z niego powstanie, dopisuje okno (Details).</summary>
    public static ContainerRow ForVideo(ContainerSource source, ContainerTrack? track, string language, string name) => new()
    {
        Source = source,
        Kind = ContainerRowKind.Video,
        Id = track?.Id ?? 0,
        Title = ShortCodec(track?.Codec ?? ""),
        Details = track?.Dimensions ?? "",
        Dimensions = track?.Dimensions ?? "",
        LanguageChoices = ChoicesWith(language),
        _language = TrackLanguages.Find(language),
        _name = name,
        _sizeBytes = track?.SizeBytes,
    };

    /// <summary>Wideo dodanego pliku: pomijane, ale widać, że wynik bierze obraz z filmu, a nie stąd.</summary>
    public static ContainerRow ForOtherVideo(ContainerSource source, ContainerTrack track) => new()
    {
        Source = source,
        Kind = ContainerRowKind.Video,
        Id = track.Id,
        Title = ShortCodec(track.Codec),
        Details = track.Dimensions ?? "",
        _keep = false,
        _sizeBytes = track.SizeBytes,
    };

    /// <summary>Nazwa kodeka wideo bez trzeciego członu: "AVC/H.264/MPEG-4p10" -> "AVC/H.264" - zostaje miejsce na opis nowego wideo.</summary>
    private static string ShortCodec(string codec) => string.Join('/', codec.Split('/').Take(2));

    /// <summary>Wymiary wideo w źródle, np. "3840x2160".</summary>
    public string Dimensions { get; private init; } = "";

    public static ContainerRow ForAttachment(ContainerSource source, ContainerAttachment attachment, bool keep) => new()
    {
        Source = source,
        Kind = ContainerRowKind.Attachment,
        Id = attachment.Id,
        Title = attachment.FileName,
        Details = attachment.MimeType,
        _keep = keep,
        _sizeBytes = attachment.SizeBytes,
    };

    public static ContainerRow ForChapters(ContainerSource source, int count, bool keep) => new()
    {
        Source = source,
        Kind = ContainerRowKind.Chapters,
        Title = string.Format(Strings.Container_ChaptersTitle, count),
        Details = Strings.Container_ChaptersDetails,
        _keep = keep,
    };

    /// <summary>Wspólna lista języków; kod spoza niej (np. "baq") dopisywany na końcu, żeby dało się go zachować.</summary>
    private static IReadOnlyList<TrackLanguage> ChoicesWith(string code) =>
        TrackLanguages.Common.Any(l => l.Code == code) ? TrackLanguages.Common : [.. TrackLanguages.Common, new(code, "")];

    /// <summary>Opis ścieżki: "2 kan. · 48 kHz · 448 kb/s" albo "tekstowe".</summary>
    private static string DescribeTrack(ContainerTrack? track, double? durationSeconds)
    {
        var parts = new List<string>();
        if (track is not null)
        {
            if (track.Channels is int channels) parts.Add(string.Format(Strings.Container_Channels, channels));
            if (track.SamplingRate is int rate) parts.Add($"{rate / 1000.0:0.#} kHz");
            if (track.Kind == TrackKind.Subtitles)
            {
                parts.Add(track.IsTextSubtitles ? Strings.Container_SubsText : Strings.Container_SubsImage);
            }
            if (track.Kind == TrackKind.Audio && track.SizeBytes is long bytes && durationSeconds is double d and > 0)
            {
                parts.Add($"{bytes * 8 / d / 1000:N0} kb/s");
            }
        }
        return string.Join(" · ", parts);
    }

    // ---------------------------------------------------------------------
    //  INotifyPropertyChanged
    // ---------------------------------------------------------------------

    /// <summary>
    /// Ustawia pole i zgłasza zmianę. [CallerMemberName] - kompilator sam
    /// wstawia nazwę właściwości, z której wywołano metodę, więc nie trzeba
    /// jej pisać ręcznie (i nie da się pomylić).
    /// </summary>
    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Rozmiary do kafelków podsumowania. Null = nieznany (część rozmiarów
/// jeszcze niezmierzona).
/// </summary>
public sealed record ContainerSummary(long SourceBytes, long? SourceVideoBytes, long? KeptBytes, long? RemovedBytes, long? AddedBytes);

/// <summary>
/// Stan zakładki KONTENER dla jednego pliku: wiersze listy, tytuł
/// i przełącznik edycji. Każdy plik ma własny edytor (FileItem.ContainerEditor),
/// więc zmiany zostają po przejściu do innego pliku i z powrotem - aż do
/// zamknięcia programu albo zapisu ustawień.
/// </summary>
public sealed class ContainerEditor
{
    private bool _syncingDefaults;

    /// <summary>Zawartość pliku źródłowego (z rozmiarami, gdy są znane).</summary>
    public ContainerInfo Source { get; private set; }

    /// <summary>Wiersze w kolejności: wideo, ścieżki (kolejność w wyniku), załączniki, rozdziały.</summary>
    public ObservableCollection<ContainerRow> Rows { get; } = [];

    /// <summary>Pliki, z których składa się wynik: film, potem dodane.</summary>
    public ObservableCollection<ContainerSource> Sources { get; } = [];

    /// <summary>Edycja włączona; false = przepisanie bez zmian (domyślnie).</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>Tytuł pliku wynikowego.</summary>
    public string Title { get; set; }

    /// <summary>Rok wydania pliku wynikowego; pusty = bez roku.</summary>
    public string Year { get; set; }

    /// <summary>Zmiana, która wpływa na podsumowanie rozmiarów (zaznaczenie, rozmiar, nowy wiersz...).</summary>
    public event EventHandler? Changed;

    private ContainerEditor(ContainerInfo source, string title, string year)
    {
        Source = source;
        Title = title;
        Year = year;
    }

    /// <summary>Edytor ze stanem źródła - wszystko zostaje, edycja wyłączona.</summary>
    public static ContainerEditor FromSource(ContainerInfo source)
    {
        var editor = new ContainerEditor(source, source.Title, source.Year);
        editor.Fill(ContainerPlan.FromContainer(source), externals: new Dictionary<string, ContainerInfo>());
        return editor;
    }

    /// <summary>
    /// Edytor z zapisanym planem (edycja włączona). Dodane pliki opisuje
    /// <paramref name="externals"/> (ścieżka -> zawartość); brakujący plik
    /// zostaje na liście bez szczegółów - błąd zgłosi zapis albo konwersja.
    /// </summary>
    public static ContainerEditor FromPlan(ContainerInfo source, ContainerPlan plan,
                                           IReadOnlyDictionary<string, ContainerInfo> externals)
    {
        var editor = new ContainerEditor(source, plan.Title, plan.Year ?? source.Year);
        editor.Fill(plan, externals);
        editor.SetEnabled(true);
        return editor;
    }

    private void Fill(ContainerPlan plan, IReadOnlyDictionary<string, ContainerInfo> externals)
    {
        Rows.Clear();
        Sources.Clear();
        double? duration = Source.DurationSeconds;

        var film = ContainerSource.Film(Source);
        Sources.Add(film);
        Add(ContainerRow.ForVideo(film, Source.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video),
                                  plan.VideoLanguage, plan.VideoName));

        foreach (string file in plan.Tracks.Where(t => t.IsExternal).Select(t => t.File).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ContainerInfo? info = externals.GetValueOrDefault(file);
            AddOtherVideos(AddSource(file, info), info);
        }

        foreach (PlannedTrack planned in plan.Tracks)
        {
            ContainerTrack? track = planned.IsExternal
                ? ExternalTrack(externals.GetValueOrDefault(planned.File), planned.Id)
                : Source.Tracks.FirstOrDefault(t => t.Id == planned.Id);
            Add(ContainerRow.ForTrack(planned.IsExternal ? FindSource(planned.File)! : film, planned, track, duration));
        }

        foreach (ContainerAttachment attachment in Source.Attachments)
        {
            bool keep = plan.Attachments.FirstOrDefault(a => a.Id == attachment.Id)?.Keep ?? true;
            Add(ContainerRow.ForAttachment(film, attachment, keep));
        }

        if (Source.ChapterCount > 0) Add(ContainerRow.ForChapters(film, Source.ChapterCount, plan.KeepChapters));
        UpdateShares();
        UpdateSources();
    }

    private ContainerSource AddSource(string file, ContainerInfo? info)
    {
        ContainerSource source = ContainerSource.Added(file, info, Sources);
        Sources.Add(source);
        return source;
    }

    private ContainerSource? FindSource(string file) =>
        Sources.FirstOrDefault(s => s.File.Equals(file, StringComparison.OrdinalIgnoreCase));

    /// <summary>Wideo dodanego pliku staje pod wideo filmu (obok siebie widać, które zostaje).</summary>
    private void AddOtherVideos(ContainerSource source, ContainerInfo? info)
    {
        foreach (ContainerTrack track in info?.Tracks.Where(t => t.Kind == TrackKind.Video) ?? [])
        {
            Insert(Rows.Count(r => r.Kind == ContainerRowKind.Video), ContainerRow.ForOtherVideo(source, track));
        }
    }

    /// <summary>Ile ścieżek każdego pliku trafia do wyniku i czy plik można usunąć.</summary>
    private void UpdateSources()
    {
        foreach (ContainerSource source in Sources)
        {
            List<ContainerRow> tracks = [.. Rows.Where(r => r.Source == source && (r.IsTrack || r.Kind == ContainerRowKind.Video))];
            source.UsedText = string.Format(Strings.Container_SourceUsed, tracks.Count(r => !r.IsSkipped), tracks.Count);
            source.CanRemove = IsEnabled && !source.IsFilm;
        }
    }

    /// <summary>
    /// Ścieżka dodanego pliku z rozmiarem. Plik z jedną ścieżką (np. .ac3, .srt)
    /// bez tagów statystyk ma rozmiar ścieżki równy w przybliżeniu rozmiarowi pliku.
    /// </summary>
    private static ContainerTrack? ExternalTrack(ContainerInfo? file, int id)
    {
        ContainerTrack? track = file?.Tracks.FirstOrDefault(t => t.Id == id);
        if (track is null || track.SizeBytes is not null) return track;
        return file!.Tracks.Count == 1 ? track with { SizeBytes = file.FileSizeBytes } : track;
    }

    // ---------------------------------------------------------------------
    //  Zmiany z okna
    // ---------------------------------------------------------------------

    public void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        foreach (ContainerRow row in Rows) row.IsEditable = enabled;
        RaiseChanged();
    }

    /// <summary>Przesuwa ścieżkę o jedno miejsce wśród ścieżek audio i napisów.</summary>
    public void Move(ContainerRow row, int delta)
    {
        int from = Rows.IndexOf(row);
        int to = from + delta;
        if (from < 0 || !row.IsTrack || to < 0 || to >= Rows.Count || !Rows[to].IsTrack) return;
        Rows.Move(from, to);
    }

    /// <summary>
    /// Dodaje ścieżki audio i napisów z innego pliku na koniec listy ścieżek.
    /// Ścieżka bez języka dostaje język z nazwy pliku ("Film.pl.srt" -> pol).
    /// Zwraca liczbę dodanych ścieżek; ścieżki, które już są na liście, nie są powtarzane.
    /// </summary>
    public int AddExternal(string path, ContainerInfo file)
    {
        ContainerSource? source = FindSource(path);
        List<ContainerTrack> missing = [.. file.AudioAndSubtitles.Where(t => !Rows.Any(r => r.Source == source && r.IsTrack && r.Id == t.Id))];
        if (missing.Count == 0) return 0;
        if (source is null)
        {
            source = AddSource(path, file);
            AddOtherVideos(source, file);
        }

        string? guessed = TrackLanguages.GuessFromFileName(path);
        int insertAt = Rows.Count(r => r.Kind == ContainerRowKind.Video || r.IsTrack);
        int added = 0;

        foreach (ContainerTrack track in missing)
        {
            PlannedTrack planned = ContainerPlan.FromTrack(track, path);
            if (planned.Language == TrackLanguages.Undetermined && guessed is not null)
            {
                planned = planned with { Language = guessed };
            }

            ContainerRow row = ContainerRow.ForTrack(source, planned, ExternalTrack(file, track.Id), file.DurationSeconds);
            row.IsEditable = IsEnabled;

            // Domyślna jest jedna na rodzaj - flaga z dodanego pliku nie odbiera jej ścieżce, która już ją ma
            if (row.IsDefault && Rows.Any(r => r.Kind == row.Kind && r.IsDefault)) row.IsDefault = false;
            Insert(insertAt + added, row);
            added++;
        }
        UpdateShares();
        RaiseChanged();
        return added;
    }

    /// <summary>Usuwa z listy ścieżkę dodanego pliku; z ostatnią znika też sam plik.</summary>
    public void Remove(ContainerRow row)
    {
        if (!row.IsExternal) return;
        if (Rows.Count(r => r.Source == row.Source && r.IsTrack) <= 1)
        {
            RemoveSource(row.Source);
            return;
        }
        RemoveRow(row);
        RaiseChanged();
    }

    /// <summary>Usuwa dodany plik razem ze wszystkimi jego ścieżkami.</summary>
    public void RemoveSource(ContainerSource source)
    {
        if (source.IsFilm) return;
        foreach (ContainerRow row in Rows.Where(r => r.Source == source).ToList()) RemoveRow(row);
        Sources.Remove(source);
        RaiseChanged();
    }

    private void RemoveRow(ContainerRow row)
    {
        row.PropertyChanged -= Row_PropertyChanged;
        Rows.Remove(row);
    }

    /// <summary>Co stanie się z wideo filmu - według trybu i ustawień z zakładki USTAWIENIA.</summary>
    /// <param name="result">Opis nowego wideo; pusty = sam opis źródła.</param>
    public void SetVideoOutcome(ContainerOutcome outcome, string result)
    {
        if (Rows.FirstOrDefault(r => r.IsMainVideo) is not ContainerRow video) return;
        video.VideoOutcome = outcome;
        video.Details = result.Length > 0 ? $"{video.Dimensions} → {result}" : video.Dimensions;
    }

    /// <summary>Powrót do stanu źródła: wszystko zostaje, bez dodanych plików i zmian.</summary>
    public void Reset()
    {
        foreach (ContainerRow row in Rows) row.PropertyChanged -= Row_PropertyChanged;
        Title = Source.Title;
        Year = Source.Year;
        Fill(ContainerPlan.FromContainer(Source), new Dictionary<string, ContainerInfo>());
        foreach (ContainerRow row in Rows) row.IsEditable = IsEnabled;
        RaiseChanged();
    }

    /// <summary>Rozmiary zmierzone w tle - trafiają do wierszy ścieżek filmu.</summary>
    public void ApplyMeasuredSizes(ContainerInfo measured)
    {
        Source = measured;
        foreach (ContainerRow row in Rows)
        {
            row.IsMeasuring = false;
            if (row.IsExternal) continue;

            TrackKind? kind = row.Kind switch
            {
                ContainerRowKind.Video => TrackKind.Video,
                ContainerRowKind.Audio => TrackKind.Audio,
                ContainerRowKind.Subtitles => TrackKind.Subtitles,
                _ => null,
            };
            if (kind is null) continue;

            ContainerTrack? track = measured.Tracks.FirstOrDefault(t => t.Id == row.Id && t.Kind == kind);
            if (track?.SizeBytes is long size) row.SizeBytes = size;
        }
        UpdateShares();
        RaiseChanged();
    }

    /// <summary>Zaznacza wiersze, których rozmiar właśnie się mierzy (albo zdejmuje zaznaczenie).</summary>
    public void SetMeasuring(bool measuring)
    {
        foreach (ContainerRow row in Rows.Where(r => !r.IsExternal)) row.IsMeasuring = measuring;
    }

    // ---------------------------------------------------------------------
    //  Wynik
    // ---------------------------------------------------------------------

    /// <summary>Plan do zapisu w container.json - stan listy w kolejności wierszy.</summary>
    public ContainerPlan ToPlan()
    {
        ContainerRow? video = Rows.FirstOrDefault(r => r.IsMainVideo);
        ContainerRow? chapters = Rows.FirstOrDefault(r => r.Kind == ContainerRowKind.Chapters);

        return new ContainerPlan
        {
            Title = Title.Trim(),
            Year = Year.Trim(),
            KeepChapters = chapters?.Keep ?? true,
            VideoLanguage = video?.Language.Code ?? TrackLanguages.Undetermined,
            VideoName = video?.Name.Trim() ?? "",
            Tracks = [.. Rows.Where(r => r.IsTrack).Select(r => new PlannedTrack
            {
                File = r.File,
                Id = r.Id,
                Kind = r.Kind == ContainerRowKind.Audio ? TrackKind.Audio : TrackKind.Subtitles,
                Codec = r.Codec,
                Keep = r.Keep,
                Language = r.Language.Code,
                Name = r.Name.Trim(),
                IsDefault = r.IsDefault,
                IsForced = r.IsForced,
            })],
            Attachments = [.. Rows.Where(r => r.Kind == ContainerRowKind.Attachment).Select(r => new PlannedAttachment
            {
                Id = r.Id,
                FileName = r.Title,
                Keep = r.Keep,
            })],
        };
    }

    /// <summary>
    /// Podsumowanie rozmiarów. Przy wyłączonej edycji do wyniku trafia
    /// wszystko poza starym wideo - tak jak przy przepisaniu bez zmian.
    /// </summary>
    public ContainerSummary Summarize()
    {
        IEnumerable<ContainerRow> fromSource = Rows.Where(r => !r.IsExternal && r.Kind is not (ContainerRowKind.Video or ContainerRowKind.Chapters));
        IEnumerable<ContainerRow> external = Rows.Where(r => r.IsExternal);

        long? video = Rows.FirstOrDefault(r => r.IsMainVideo)?.SizeBytes;
        if (!IsEnabled)
        {
            return new ContainerSummary(Source.FileSizeBytes, video, Sum(fromSource), 0, 0);
        }
        return new ContainerSummary(Source.FileSizeBytes, video,
                                    Sum(fromSource.Where(r => r.Keep)),
                                    Sum(fromSource.Where(r => !r.Keep)),
                                    Sum(external.Where(r => r.Keep)));
    }

    /// <summary>Suma rozmiarów; null, gdy któryś jest nieznany.</summary>
    private static long? Sum(IEnumerable<ContainerRow> rows)
    {
        long total = 0;
        foreach (ContainerRow row in rows)
        {
            if (row.SizeBytes is not long size) return null;
            total += size;
        }
        return total;
    }

    // ---------------------------------------------------------------------
    //  Pomocnicze
    // ---------------------------------------------------------------------

    private void Add(ContainerRow row) => Insert(Rows.Count, row);

    private void Insert(int index, ContainerRow row)
    {
        row.PropertyChanged += Row_PropertyChanged;
        Rows.Insert(index, row);
    }

    /// <summary>Paski udziału liczone względem rozmiaru pliku źródłowego.</summary>
    private void UpdateShares()
    {
        double total = Source.FileSizeBytes;
        foreach (ContainerRow row in Rows)
        {
            row.SizeShare = total > 0 && row.SizeBytes is long size ? size / total : 0;
        }
    }

    /// <summary>
    /// Flaga "domyślna" działa jak przełącznik w obrębie rodzaju: zaznaczenie
    /// jej na jednej ścieżce audio zdejmuje ją z pozostałych ścieżek audio
    /// (odtwarzacz i tak wybierze tylko jedną). Można ją też zdjąć ze wszystkich.
    /// </summary>
    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ContainerRow row) return;

        if (e.PropertyName == nameof(ContainerRow.IsDefault) && row.IsDefault && !_syncingDefaults)
        {
            _syncingDefaults = true;
            foreach (ContainerRow other in Rows.Where(r => r != row && r.Kind == row.Kind)) other.IsDefault = false;
            _syncingDefaults = false;
        }

        if (e.PropertyName is nameof(ContainerRow.Keep) or nameof(ContainerRow.SizeBytes))
        {
            RaiseChanged();
        }
    }

    private void RaiseChanged()
    {
        UpdateSources();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
