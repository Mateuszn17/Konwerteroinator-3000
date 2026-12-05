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

    private static readonly Brush VideoBrush = Anim.ToBrush("#A1A1AA");
    private static readonly Brush AudioBrush = Anim.ToBrush("#F87171");
    private static readonly Brush SubtitlesBrush = Anim.ToBrush("#EAEAEA");
    private static readonly Brush OtherBrush = Anim.ToBrush("#8A8A8A");

    private bool _keep = true;
    private TrackLanguage _language = TrackLanguages.Find(TrackLanguages.Undetermined);
    private string _name = "";
    private bool _isDefault;
    private bool _isForced;
    private long? _sizeBytes;
    private double _sizeShare;
    private bool _isEditable;
    private bool _isMeasuring;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ContainerRowKind Kind { get; init; }

    /// <summary>Numer ścieżki albo załącznika w jego pliku (numeracja mkvmerge).</summary>
    public int Id { get; init; }

    /// <summary>Dodany plik, z którego pochodzi ścieżka; pusty = film.</summary>
    public string File { get; init; } = "";

    /// <summary>Kodek ścieżki albo nazwa pliku załącznika.</summary>
    public string Title { get; init; } = "";

    /// <summary>Szczegóły pod tytułem: kanały, próbkowanie, bitrate, wymiary...</summary>
    public string Details { get; init; } = "";

    /// <summary>Kodek w nazewnictwie mkvmerge - trafia do planu.</summary>
    public string Codec { get; init; } = "";

    /// <summary>Lista języków do wyboru - wspólna lista plus język ścieżki, jeśli go na niej nie ma.</summary>
    public IReadOnlyList<TrackLanguage> LanguageChoices { get; private init; } = TrackLanguages.Common;

    public bool IsTrack => Kind is ContainerRowKind.Audio or ContainerRowKind.Subtitles;
    public bool IsExternal => File.Length > 0;
    public bool HasLanguage => Kind is ContainerRowKind.Video or ContainerRowKind.Audio or ContainerRowKind.Subtitles;

    public string KindLabel => Kind switch
    {
        ContainerRowKind.Video => Strings.Container_BadgeVideo,
        ContainerRowKind.Audio => Strings.Container_BadgeAudio,
        ContainerRowKind.Subtitles => Strings.Container_BadgeSubtitles,
        ContainerRowKind.Attachment => Strings.Container_BadgeAttachment,
        _ => Strings.Container_BadgeChapters,
    };

    public Brush KindBrush => Kind switch
    {
        ContainerRowKind.Video => VideoBrush,
        ContainerRowKind.Audio => AudioBrush,
        ContainerRowKind.Subtitles => SubtitlesBrush,
        _ => OtherBrush,
    };

    // ----- Wartości edytowane przez użytkownika -----

    /// <summary>false = element nie trafi do wyniku. Wideo zostaje zawsze.</summary>
    public bool Keep
    {
        get => _keep;
        set => Set(ref _keep, value);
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
        }
    }

    public bool CanToggleKeep => IsEditable && Kind != ContainerRowKind.Video;
    public bool CanEditLanguage => IsEditable && HasLanguage;
    public bool CanEditFlags => IsEditable && IsTrack;
    public bool CanMove => IsEditable && IsTrack;

    public Visibility LanguageVisibility => HasLanguage ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FlagsVisibility => IsTrack ? Visibility.Visible : Visibility.Hidden;
    public Visibility MoveVisibility => IsTrack ? Visibility.Visible : Visibility.Hidden;
    public Visibility RemoveVisibility => IsExternal ? Visibility.Visible : Visibility.Collapsed;

    // ---------------------------------------------------------------------
    //  Tworzenie wierszy
    // ---------------------------------------------------------------------

    /// <summary>Wiersz ścieżki z właściwościami z planu i opisem ze ścieżki pliku (o ile jest znana).</summary>
    public static ContainerRow ForTrack(PlannedTrack planned, ContainerTrack? track, double? durationSeconds) => new()
    {
        Kind = planned.Kind == TrackKind.Audio ? ContainerRowKind.Audio : ContainerRowKind.Subtitles,
        Id = planned.Id,
        File = planned.File,
        Title = planned.Codec,
        Codec = planned.Codec,
        Details = DescribeTrack(track, planned.File, durationSeconds),
        LanguageChoices = ChoicesWith(planned.Language),
        _keep = planned.Keep,
        _language = TrackLanguages.Find(planned.Language),
        _name = planned.Name,
        _isDefault = planned.IsDefault,
        _isForced = planned.IsForced,
        _sizeBytes = track?.SizeBytes,
    };

    /// <summary>Wiersz nowej ścieżki wideo - opis i rozmiar dotyczą wideo w źródle.</summary>
    public static ContainerRow ForVideo(ContainerTrack? source, string language, string name) => new()
    {
        Kind = ContainerRowKind.Video,
        Id = source?.Id ?? 0,
        Title = source?.Codec ?? "",
        Details = string.Format(Strings.Container_VideoReplaced, source?.Dimensions ?? DisplayFormat.Unknown),
        LanguageChoices = ChoicesWith(language),
        _language = TrackLanguages.Find(language),
        _name = name,
        _sizeBytes = source?.SizeBytes,
    };

    public static ContainerRow ForAttachment(ContainerAttachment attachment, bool keep) => new()
    {
        Kind = ContainerRowKind.Attachment,
        Id = attachment.Id,
        Title = attachment.FileName,
        Details = attachment.MimeType,
        _keep = keep,
        _sizeBytes = attachment.SizeBytes,
    };

    public static ContainerRow ForChapters(int count, bool keep) => new()
    {
        Kind = ContainerRowKind.Chapters,
        Title = string.Format(Strings.Container_ChaptersTitle, count),
        Details = Strings.Container_ChaptersDetails,
        _keep = keep,
    };

    /// <summary>Wspólna lista języków; kod spoza niej (np. "baq") dopisywany na końcu, żeby dało się go zachować.</summary>
    private static IReadOnlyList<TrackLanguage> ChoicesWith(string code) =>
        TrackLanguages.Common.Any(l => l.Code == code) ? TrackLanguages.Common : [.. TrackLanguages.Common, new(code, "")];

    /// <summary>Opis ścieżki: "2 kan. · 48 kHz · 448 kb/s", "tekstowe" + nazwa dodanego pliku.</summary>
    private static string DescribeTrack(ContainerTrack? track, string file, double? durationSeconds)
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
        if (file.Length > 0) parts.Add(string.Format(Strings.Container_FromFile, Path.GetFileName(file)));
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

    /// <summary>Edycja włączona; false = przepisanie bez zmian (domyślnie).</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>Tytuł pliku wynikowego.</summary>
    public string Title { get; set; }

    /// <summary>Zmiana, która wpływa na podsumowanie rozmiarów (zaznaczenie, rozmiar, nowy wiersz...).</summary>
    public event EventHandler? Changed;

    private ContainerEditor(ContainerInfo source, string title)
    {
        Source = source;
        Title = title;
    }

    /// <summary>Edytor ze stanem źródła - wszystko zostaje, edycja wyłączona.</summary>
    public static ContainerEditor FromSource(ContainerInfo source)
    {
        var editor = new ContainerEditor(source, source.Title);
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
        var editor = new ContainerEditor(source, plan.Title);
        editor.Fill(plan, externals);
        editor.SetEnabled(true);
        return editor;
    }

    private void Fill(ContainerPlan plan, IReadOnlyDictionary<string, ContainerInfo> externals)
    {
        Rows.Clear();
        double? duration = Source.DurationSeconds;

        Add(ContainerRow.ForVideo(Source.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video),
                                  plan.VideoLanguage, plan.VideoName));

        foreach (PlannedTrack planned in plan.Tracks)
        {
            ContainerTrack? track = planned.IsExternal
                ? ExternalTrack(externals.GetValueOrDefault(planned.File), planned.Id)
                : Source.Tracks.FirstOrDefault(t => t.Id == planned.Id);
            Add(ContainerRow.ForTrack(planned, track, duration));
        }

        foreach (ContainerAttachment attachment in Source.Attachments)
        {
            bool keep = plan.Attachments.FirstOrDefault(a => a.Id == attachment.Id)?.Keep ?? true;
            Add(ContainerRow.ForAttachment(attachment, keep));
        }

        if (Source.ChapterCount > 0) Add(ContainerRow.ForChapters(Source.ChapterCount, plan.KeepChapters));
        UpdateShares();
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
    /// Zwraca liczbę dodanych ścieżek.
    /// </summary>
    public int AddExternal(string path, ContainerInfo file)
    {
        string? guessed = TrackLanguages.GuessFromFileName(path);
        int insertAt = Rows.Count(r => r.Kind == ContainerRowKind.Video || r.IsTrack);
        int added = 0;

        foreach (ContainerTrack track in file.AudioAndSubtitles)
        {
            PlannedTrack planned = ContainerPlan.FromTrack(track, path);
            if (planned.Language == TrackLanguages.Undetermined && guessed is not null)
            {
                planned = planned with { Language = guessed };
            }

            ContainerRow row = ContainerRow.ForTrack(planned, ExternalTrack(file, track.Id), file.DurationSeconds);
            row.IsEditable = IsEnabled;
            Insert(insertAt + added, row);
            added++;
        }
        UpdateShares();
        RaiseChanged();
        return added;
    }

    /// <summary>Usuwa z listy ścieżkę dodanego pliku.</summary>
    public void Remove(ContainerRow row)
    {
        if (!row.IsExternal) return;
        row.PropertyChanged -= Row_PropertyChanged;
        Rows.Remove(row);
        RaiseChanged();
    }

    /// <summary>Powrót do stanu źródła: wszystko zostaje, bez dodanych plików i zmian.</summary>
    public void Reset()
    {
        foreach (ContainerRow row in Rows) row.PropertyChanged -= Row_PropertyChanged;
        Title = Source.Title;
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
        ContainerRow? video = Rows.FirstOrDefault(r => r.Kind == ContainerRowKind.Video);
        ContainerRow? chapters = Rows.FirstOrDefault(r => r.Kind == ContainerRowKind.Chapters);

        return new ContainerPlan
        {
            Title = Title.Trim(),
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

        long? video = Rows.FirstOrDefault(r => r.Kind == ContainerRowKind.Video)?.SizeBytes;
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

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
