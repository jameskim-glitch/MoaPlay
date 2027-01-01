using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace MoaPlay;

public static class Paths
{
    static string DataRoot()
    {
        var location = Environment.GetEnvironmentVariable("MOAPLAY_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(location) && Path.IsPathFullyQualified(location))
            return Path.GetFullPath(location);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoaPlay");
    }
    public static string Root = DataRoot();
    public static string Tools = Path.Combine(AppContext.BaseDirectory, "Engine");
    public static string Db => Path.Combine(Root, "library.sqlite");
    internal static string ConnectionString(string path, int timeout = 30)
    {
        var options = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = timeout };
        // Leave room for SQLite's WAL and journal suffixes in a custom profile.
        if (Path.IsPathFullyQualified(path) && path.Length >= 240)
        {
            options.Vfs = "win32-longpath";
            if (char.IsAsciiLetter(path[0]) && path[1] == ':')
                options.DataSource = @"\\?\" + Path.GetFullPath(path);
        }
        return options.ToString();
    }
    public static string Cache => Path.Combine(Root, "Thumbnails");
    public static string Jackets => Path.Combine(Root, "Covers");
    public static string Captions => Path.Combine(Root, "Subtitles");
    public static string Ffmpeg => Path.Combine(Tools, "ffmpeg.exe");
    public static string Ffprobe => Path.Combine(Tools, "ffprobe.exe");
    public static string Whisper => Path.Combine(Tools, "ggml-large-v3-turbo-q5_0.bin");
    public static string Vad => Path.Combine(Tools, "silero.bin");
    public static void Init()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Cache);
        Directory.CreateDirectory(Captions);
        Directory.CreateDirectory(Jackets);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
    public static void Log(string name, Exception ex)
    {
        try
        {
            string file = Path.Combine(Root, "errors.log");
            if (new FileInfo(file) is { Exists: true, Length: > 1_000_000 })
                File.Move(file, file + ".old", true);
            File.AppendAllText(file, $"{DateTime.Now:s} {name} {ex.GetType().Name} 0x{ex.HResult:X}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}");
        }
        catch { }
    }
}

public sealed record SubtitleTrack(string Label, string File, string? SourceFile = null, string? GlossaryPair = null);
public sealed partial class Movie
{
    public string Key { get; set; } = Guid.NewGuid().ToString("N");
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public string Code { get; set; } = "";
    public string Studio { get; set; } = "";
    public string[] Actors { get; set; } = [];
    public string[] Tags { get; set; } = [];
    public Dictionary<string, string[]> Aliases { get; set; } = new();
    public int Rating
    {
        get; set;
    }
    public bool Edited
    {
        get; set;
    }
    public bool Rated
    {
        get; set;
    }
    public bool WatchedHere
    {
        get; set;
    }
    public bool Unavailable
    {
        get; set;
    }
    public bool Favorite
    {
        get; set;
    }
    public int Plays
    {
        get; set;
    }
    public double Resume
    {
        get; set;
    }
    public DateTime? LastPlayed
    {
        get; set;
    }
    public DateTime Added { get; set; } = DateTime.UtcNow;
    public double Duration
    {
        get; set;
    }
    public int Width
    {
        get; set;
    }
    public int Height
    {
        get; set;
    }
    public long Size
    {
        get; set;
    }
    public long Stamp
    {
        get; set;
    }
    public string Cover { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long CoverStamp
    {
        get; set;
    }
    public string Subtitle { get; set; } = "";
    public List<SubtitleTrack> Tracks { get; set; } = [];
    internal bool SameSubtitleTiming(string path, string? original)
    {
        if (Subtitle.Length == 0) return false;
        var current = Tracks.FirstOrDefault(t => t.File == Subtitle)?.SourceFile ?? Subtitle;
        return string.Equals(current, original ?? path, StringComparison.OrdinalIgnoreCase);
    }
    public void Attach(string label, string path, string? original = null)
    {
        double delay = original != null && SameSubtitleTiming(path, original) ? SubDelay : 0;
        if (Subtitle != "" && Tracks.All(t => t.File != Subtitle))
            Tracks.Add(new("기존 자막", Subtitle));
        Tracks.RemoveAll(t => t.File == path);
        Tracks.Add(new(label, path, original));
        Subtitle = path;
        SubHidden = false;
        SubDelay = delay;
    }
    public bool SubHidden
    {
        get; set;
    }
    public double SubDelay
    {
        get; set;
    }
    [JsonIgnore] public string Name => Path.GetFileNameWithoutExtension(LastPath);
    [JsonIgnore] public bool InProgress => ViewingState is WatchState.Watching or WatchState.Rewatching;
    [JsonIgnore] public string LengthLabel => Times.Clock(Duration);
    [JsonIgnore] public string Quality => Height switch { >= 2100 => "4K", >= 1400 => "QHD", >= 1000 => "FHD", >= 700 => "HD", > 0 => $"{Height}p", _ => Path.GetExtension(FilePath).TrimStart('.').ToUpperInvariant() };
    [JsonIgnore] public bool Captioned => Subtitle.Length > 0;
    [JsonIgnore] public string CacheFile => Path.Combine(Paths.Cache, Key + (UseJacket ? "." + Online!.ImageKey[..16] : "") + ".jpg");
    [JsonIgnore] public string Details => string.Join("   ·   ", new[] { Code, DisplayStudio, Width > 0 ? $"{Width} × {Height}" : "", Size > 0 ? Times.Bytes(Size) : "" }.Where(s => s.Length > 0));
    [JsonIgnore] public double Progress => Duration > 0 && InProgress ? Math.Clamp(Resume / Duration, 0, 1) : 0;
    public Movie Copy() => (Movie)MemberwiseClone();
    public void Combine(Movie incoming)
    {
        Unavailable = false;
        if (incoming.FileSample != null) FileSample = incoming.FileSample;
        if (incoming.Cover != Cover || incoming.CoverStamp != CoverStamp || Stamp != incoming.Stamp)
        {
            string oldCache = CacheFile;
            Cover = incoming.Cover;
            CoverStamp = incoming.CoverStamp;
            var currentCache = CacheFile;
            if (oldCache != currentCache)
                DeleteThumbnail(oldCache);
            DeleteThumbnail(currentCache);
            if (Stamp != incoming.Stamp)
            {
                if (Stamp > 0 && incoming.Stamp > 0 && Size > 0 && incoming.Size > 0 && Size != incoming.Size)
                    AutoChapters = null;
                Duration = 0;
                Width = 0;
                Height = 0;
            }
        }
        if (!Edited)
        {
            if (incoming.Title != "")
                Title = incoming.Title;
            if (incoming.Description != "")
                Description = incoming.Description;
            if (!string.IsNullOrEmpty(incoming.ReleaseDate)) ReleaseDate = incoming.ReleaseDate;
            if (incoming.Studio != "")
                Studio = incoming.Studio;
            if (incoming.Actors.Length > 0)
            {
                Actors = incoming.Actors;
                Aliases = incoming.Aliases;
            }
            if (incoming.Tags.Length > 0)
                Tags = incoming.Tags;
        }
        if (incoming.Duration > 0)
            Duration = incoming.Duration;
        if (incoming.Width > 0)
        {
            Width = incoming.Width;
            Height = incoming.Height;
        }
        if (incoming.Size > 0)
            Size = incoming.Size;
        if (incoming.Stamp > 0)
            Stamp = incoming.Stamp;
        if (string.IsNullOrEmpty(Subtitle) || incoming.Subtitle != "" && !File.Exists(Subtitle))
            Subtitle = incoming.Subtitle;
        if (incoming.Tracks.Count > 0)
        {
            var seen = Tracks.Select(t => t.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Tracks = [.. Tracks, .. incoming.Tracks.Where(t => seen.Add(t.File))];
        }
    }
    public void InvalidateCover() => DeleteThumbnail(CacheFile);
    static void DeleteThumbnail(string file)
    {
        try
        {
            CoverCache.Remove(file);
            File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public static class Times
{
    public static string Clock(double value)
    {
        if (!double.IsFinite(value) || value < 0)
            value = 0;
        long n = (long)value;
        return n >= 3600 ? $"{n / 3600}:{(n / 60) % 60:00}:{n % 60:00}" : $"{n / 60:00}:{n % 60:00}";
    }
    public static string Bytes(long size) => size >= 1073741824 ? $"{size / 1073741824d:0.##} GB" :
        size >= 1048576 ? $"{size / 1048576d:0.#} MB" : size >= 1024 ? $"{size / 1024d:0.#} KB" : $"{size} B";
    public static string[] Names(string input) => input.Split([',', '，', '、', ';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public static string Normal(string s) => s.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
}

public enum Section
{
    All, Watching, Unwatched, Favorites, Captioned, Rated, NoCaption, Offline, Bookmarks, Completed, Inbox
}
public enum Order
{
    Added, Recent, PlaysDesc, PlaysAsc, Stars, Title, Longest, Manual
}
public enum WorkState
{
    All, Stored, Pending, Failed, NoCover, NoCast, NoPlot, NoCode, NoGenres, SolidMark, RemainingSolidMark, JacketOnly
}
public record Filter(string Query = "", string Actor = "", string Tag = "", int? Min = null, int? Max = null, int Stars = 0, Section Scope = Section.All, Order Sort = Order.Added, string Folder = "", string ExactActor = "", string ExactTag = "", WorkState Work = WorkState.All, string PersonKey = "")
{
    public SceneCriteria Scene { get; init; } = new();
    public string[]? TagSources { get; init; }
    public SavedTag[]? BoundTerms { get; init; }
    internal IEnumerable<string> ExactWords() => QueryTerms(true)
        .Concat(Times.Names(More.TagsAny).Select(GenreTerms.Key))
        .Concat(Times.Names(More.TagsNot).Select(GenreTerms.Key))
        .Concat(More.ExactAllTags ? Times.Names(Tag).Select(GenreTerms.Key) : [])
        .Where(t => t.Length > 0).Distinct(StringComparer.Ordinal);
    internal string TagChanges() => string.Join(", ", (BoundTerms ?? [])
        .Where(t => t.Current != "" && GenreTerms.Key(t.Current) != t.Text).Select(t => t.Text + " → " + t.Current));
    public AdvancedRules More { get; init; } = new();
    public string ShelfId { get; init; } = "";
    ShelfItem[]? Shelf(IEnumerable<Movie> items) => ShelfId == "" ? null :
        items.FirstOrDefault()?.Options?.Shelves.Find(s => s.Id == ShelfId)?.Items ?? [];
    string[] QueryTerms(bool tags = false) => Query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(Times.Normal).Where(t => t.StartsWith('#') == tags && t.TrimStart('#').Length > 0)
        .Select(t => tags ? GenreTerms.Key(t) : t).ToArray();

    // Match film metadata once. Remaining terms must belong to one specific
    // bookmark, not to different bookmarks in the same movie.
    internal List<BookmarkEntry> ApplyBookmarks(IEnumerable<Movie> items, out List<Movie> movies, bool sort = true)
    {
        var tokens = QueryTerms();
        var requiredTags = QueryTerms(true);
        var bound = BoundTerms?.ToDictionary(t => t.Text, t => t.Sources.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var sorted = (this with { Query = "", Scope = Section.Bookmarks }).Apply(items, sort);
        var match = Scene.Compile();
        var entries = new List<BookmarkEntry>();
        var shelf = Shelf(sorted);
        // A movie collection narrows the films, while a scene collection
        // additionally narrows which of each film's marks can be selected.
        var selected = shelf is { Length: > 0 } && shelf[0].Start.HasValue
            ? shelf.Select((item, index) => (item, index)).ToDictionary(x => x.item, x => x.index) : null;
        movies = [];
        foreach (var m in sorted)
        {
            int before = entries.Count;
            var terms = tokens;
            if (tokens.Length > 0)
            {
                string text = m.SearchText(false);
                terms = tokens.Where(s => !text.Contains(s, StringComparison.Ordinal)).ToArray();
            }
            var remainingTags = requiredTags.Where(t => !m.ExactTags([t], false, bound)).ToArray();
            foreach (var mark in m.Scenes)
            {
                if (!match(mark) || remainingTags.Length > 0 && remainingTags.Except(Times.Names(mark.Tags).Select(GenreTerms.Key)).Any()) continue;
                if (selected != null && !selected.ContainsKey(ShelfItem.From(m, mark))) continue;
                if (terms.Length != 0)
                {
                    string label = Times.Normal(mark.SearchLabel);
                    if (!terms.All(label.Contains))
                        continue;
                }
                entries.Add(new(m, mark));
            }
            if (entries.Count != before)
                movies.Add(m);
        }
        if (sort && Scene.Order != SceneOrder.Movie)
            entries = Scene.Order switch
            {
                SceneOrder.Stars => entries.OrderByDescending(x => x.Mark.Stars).ToList(),
                SceneOrder.Plays => entries.OrderByDescending(x => x.Mark.Plays).ToList(),
                _ => entries.OrderByDescending(x => x.Mark.Saved).ToList()
            };
        else if (sort && selected != null && Sort == Order.Manual)
            entries = entries.OrderBy(x => selected[ShelfItem.From(x.Movie, x.Mark)]).ToList();
        return entries;
    }
    public List<Movie> Apply(IEnumerable<Movie> items, bool sort = true)
    {
        var tokens = QueryTerms();
        var requestedTags = QueryTerms(true);
        var bound = BoundTerms?.ToDictionary(t => t.Text, t => t.Sources.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var advanced = More == AdvancedRules.Empty ? null : More.Compile(bound);
        var order = Shelf(items)?.Select(x => x.Key).Distinct().Select((key, i) => (key, i)).ToDictionary(x => x.key, x => x.i);
        var actors = Times.Names(Actor).Select(Times.Normal).ToArray();
        var tags = Times.Names(Tag).Select(GenreTerms.Key).Where(t => t.Length > 0).ToArray();
        string folderPrefix = Folder.Length == 0 ? "" : Folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var sources = TagSources?.ToHashSet(StringComparer.Ordinal);
        string tagKey = ExactTag.Length == 0 ? "" : GenreTerms.Key(ExactTag);
        bool Match(Movie v)
        {
            if (order != null && !order.ContainsKey(v.Key)) return false;
            if (!InSection(v, Scope) || v.Plays < Min || v.Plays > Max || v.Rating < Stars)
                return false;
            bool workMatch = Work switch
            {
                WorkState.Stored => v.Online is { JacketOnly: false },
                WorkState.Pending => !v.HasMatch,
                WorkState.Failed => v.MatchNote.Length > 0,
                WorkState.JacketOnly => v.Online?.JacketOnly == true,
                WorkState.NoCover => v.Online != null && !v.Online.HasImage,
                WorkState.NoCast => v.Online?.Cast.Length == 0,
                WorkState.NoPlot => v.Online?.PlotJa == "",
                WorkState.NoGenres => v.NeedsGenres,
                WorkState.SolidMark => v.HasSolidMark,
                WorkState.RemainingSolidMark => v.RemainingSolidMark,
                WorkState.NoCode => !v.HasMatch && ProductIds.For(v) == null,
                _ => true
            };
            if (!workMatch)
                return false;
            if (folderPrefix.Length > 0 && !v.FilePath.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            if (folderPrefix.Length > 0 && More.DirectOnly && v.FilePath.AsSpan(folderPrefix.Length).IndexOf(Path.DirectorySeparatorChar) >= 0)
                return false;
            if (advanced != null && !advanced(v) || !v.ExactTags(requestedTags, false, bound))
                return false;
            if (PersonKey != "" && !v.IncludesPerson(PersonKey))
                return false;
            if (ExactActor != "" && !v.HasActorLabel(ExactActor))
                return false;
            if (ExactTag != "" && (sources == null ? !v.MatchesTagLabel(tagKey) : !v.LinkedTags().Any(g => g.Sources.Any(sources.Contains))))
                return false;
            if (actors.Length > 0 && !v.MatchesActors(actors))
                return false;
            if (tags.Length > 0 && !(More.ExactAllTags ? v.ExactTags(tags, false, bound) : v.MatchesTags(tags)))
                return false;
            if (tokens.Length == 0)
                return true;
            var all = v.SearchText();
            foreach (var token in tokens)
                if (!all.Contains(token, StringComparison.Ordinal))
                    return false;
            return true;
        }
        var filtered = items.Where(Match);
        if (!sort) return filtered.ToList();
        var result = Sort switch
        {
            Order.Manual when order != null => filtered.OrderBy(x => order[x.Key]),
            Order.Recent => filtered.OrderByDescending(x => x.LastPlayed),
            Order.PlaysDesc => filtered.OrderByDescending(x => x.Plays),
            Order.PlaysAsc => filtered.OrderBy(x => x.Plays),
            Order.Stars => filtered.OrderByDescending(x => x.Rating),
            Order.Title => filtered.OrderBy(x => x.DisplayTitle, StringComparer.CurrentCultureIgnoreCase),
            Order.Longest => filtered.OrderByDescending(x => x.Duration),
            _ => filtered.OrderByDescending(x => x.Added)
        };
        return result.ThenByDescending(x => x.Added).ThenBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
    }
    public static bool InSection(Movie v, Section s) => s switch
    {
        Section.Offline => v.Unavailable,
        Section.Inbox => !v.Unavailable && v.Added >= DateTime.UtcNow.AddDays(-30),
        Section.Bookmarks => v.Scenes.Length != 0,
        Section.Watching => v.OnWatchingList,
        Section.Unwatched => v.ViewingState == WatchState.Unseen,
        Section.Completed => v.ViewingState == WatchState.Completed,
        Section.Favorites => v.Favorite,
        Section.Captioned => v.Captioned,
        Section.Rated => v.Rating > 0,
        Section.NoCaption => !v.Captioned,
        _ => true
    };
}

public sealed partial class Preferences
{
    public double Volume { get; set; } = 65;
    public bool NormalizeVolume { get; set; }
    public int FinishPercent { get; set; } = 100;
    public bool RememberPlayer { get; set; }
    public List<SmartList> SmartLists { get; set; } = [];
    public bool Muted
    {
        get; set;
    }
    public bool Preview { get; set; } = true;
    public bool? TimelinePreview
    {
        get; set;
    }
    public bool List
    {
        get; set;
    }
    public bool Resume { get; set; } = true;
    public int Sort
    {
        get; set;
    }
    public int GridSize { get; set; } = 1;
    public bool Cpu
    {
        get; set;
    }
    public bool AutoCatalog { get; set; } = true;
    public bool AutoUpdates { get; set; } = true;
    public bool LocalizeCatalog { get; set; } = true;
    public Dictionary<string, string> WordRules { get; set; } = new(StringComparer.Ordinal);
    public List<TranslationTerm> TranslationTerms { get; set; } = [];
    public bool MakeGlossaryCopy { get; set; } = true;
    public bool AutoProfiles { get; set; } = true;
    public bool CatalogPhotos { get; set; } = true;
    public bool GenreTags { get; set; } = true;
    public Dictionary<string, string> GenreNames { get; set; } = new(StringComparer.Ordinal);
    public string Lang { get; set; } = "ja";
    public bool TranslateKorean { get; set; } = true;
    public RecognitionMode Recognition { get; set; }
    public TranslationMode Translation { get; set; }
    public int ContextRadius { get; set; } = 2;
    public bool Vad { get; set; } = true;
    public List<string> Folders { get; set; } = [];
    public bool FolderTag
    {
        get; set;
    }
    public int PageSize { get; set; } = 48;
}

public sealed partial class Library : IDisposable
{
    readonly SqliteConnection db;
    public List<Movie> Items { get; } = [];
    readonly Dictionary<string, Movie> byKey = new(StringComparer.Ordinal);
    internal Movie? FindMovie(string key) => byKey.GetValueOrDefault(key);
    public Preferences Settings { get; private set; } = new();
    public Library()
    {
        Paths.Init();
        bool existing = File.Exists(Paths.Db);
        db = new SqliteConnection(Paths.ConnectionString(Paths.Db));
        db.Open();
        Run("""
        PRAGMA journal_mode=WAL;
        PRAGMA synchronous=FULL;
        PRAGMA busy_timeout=5000;
        CREATE TABLE IF NOT EXISTS items (k TEXT PRIMARY KEY, path TEXT NOT NULL COLLATE NOCASE UNIQUE, doc TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS preferences (k TEXT PRIMARY KEY,doc TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS backup_exports (path TEXT PRIMARY KEY COLLATE NOCASE, bytes INTEGER NOT NULL, stamp INTEGER NOT NULL, digest TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS caption_copies (name TEXT PRIMARY KEY COLLATE NOCASE, digest TEXT NOT NULL);
        """);
        InitTranslationJournal();
        InitSpeechJournal();
        InitWorkspace();
        ReadQueueChoice();
        InitChanges();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT doc FROM preferences WHERE k='main'";
        if (cmd.ExecuteScalar() is string pref)
            Settings = JsonSerializer.Deserialize<Preferences>(pref) ?? new();
        CheckTerms(Settings.GenreNames);
        _ = new TranslationTerms(Settings.TranslationTerms);
        Settings.CheckLists();
        LocalFolders = (Local<FolderPolicy>("folder-detection") ?? FolderPolicy.Off).For(Settings.Folders);
        Words = new Wording(Settings.WordRules);
        ReadBook();
        cmd.CommandText = "SELECT doc FROM items";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var m = JsonSerializer.Deserialize<Movie>(reader.GetString(0))!;
            if (!Guid.TryParseExact(m.Key, "N", out _) || !Path.IsPathFullyQualified(m.FilePath))
                throw new InvalidDataException("라이브러리 항목의 경로나 번호가 올바르지 않습니다.");
            m.Online?.Validate();
            m.CheckTags();
            m.CheckScenes();
            m.GenreNames = Settings.GenreNames;
            BindPeople(m);
            Items.Add(m);
            byKey.Add(m.Key, m);
        }
        reader.Close();
        cmd.CommandText = "PRAGMA user_version";
        int version = Convert.ToInt32(cmd.ExecuteScalar());
        if (existing && version < 160)
            UpgradeCopies();
        if (version < 140 && Items.Count > 0)
        {
            string rescue = Path.Combine(Paths.Root, "업데이트전-1.4-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff") + ".zip");
            Archive.Save(this, rescue);
        }
        if (version < 160) Run("PRAGMA user_version=160;");
    }
    void Run(string sql, params (string, object)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args)
            cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }
    public void SaveSettings() => Run("INSERT OR REPLACE INTO preferences(k,doc) VALUES('main',$d)", ("$d", JsonSerializer.Serialize(Settings)));
    public void Save(Movie m, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO items(k,path,doc) VALUES($k,$p,$d) ON CONFLICT(k) DO UPDATE SET doc=excluded.doc, path=excluded.path";
        cmd.Parameters.AddWithValue("$k", m.Key);
        cmd.Parameters.AddWithValue("$p", m.FilePath);
        cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(m));
        cmd.ExecuteNonQuery();
        if (m.Tracks.Count != 0 && ExternalCopies(m).Any())
            ForgetCopies(ExternalCopies(m), tx);
        if (tx == null && (FindMovie(m.Key) is not { } current || !current.SameCreditSources(m) || current == m && current.SourceChanged))
            ActorsIndex.Invalidate();
    }
    public (int Added, int Existing) Import(IEnumerable<Movie> incoming)
    {
        var map = Items.ToDictionary(x => x.FilePath, StringComparer.OrdinalIgnoreCase);
        var updates = new Dictionary<string, Movie>(StringComparer.OrdinalIgnoreCase);
        var positions = Items.Select((m, i) => (m.Key, i)).ToDictionary(p => p.Key, p => p.i);
        int added = 0, exist = 0;
        var ignored = Exclusions;
        bool forgetExclusion = false;
        using var tx = db.BeginTransaction();
        foreach (var v in incoming)
        {
            if (updates.ContainsKey(v.FilePath))
                continue;
            if (map.TryGetValue(v.FilePath, out var old))
            {
                var copy = old.Copy();
                if (MediaIdentity.Changed(old, v)) { copy.NeedsFileCheck = true; copy.Unavailable = true; }
                else copy.Combine(v);
                updates[v.FilePath] = copy;
                exist++;
            }
            else
            {
                updates[v.FilePath] = v;
                added++;
            }
            if (ignored.Has(v.FilePath))
            {
                DeleteLocal(ExcludedArea, name: ScanExclusion.For(v.FilePath), tx: tx);
                forgetExclusion = true;
            }
            Save(updates[v.FilePath], tx);
        }
        tx.Commit();
        if (forgetExclusion) exclusions = null;
        foreach (var (key, v) in updates)
        {
            if (map.TryGetValue(key, out var old))
            {
                int index = positions[old.Key];
                if (index >= 0)
                    Items[index] = v;
            }
            else
                Items.Add(v);
            v.GenreNames = Settings.GenreNames;
            BindPeople(v);
            byKey[v.Key] = v;
        }
        ActorsIndex.Invalidate();
        if (added > 0) RunRules(Items.Skip(Items.Count - added));
        return (added, exist);
    }
    public int AddNames(IEnumerable<Movie> selected, string[] actors, string[] tags)
    {
        if (actors.Length == 0 && tags.Length == 0) return 0;
        var request = new NameRequest(NameMode.Add, actors, tags);
        return ApplyNames(PlanNames(selected, request), request.Caption);
    }
    public void Reconnect(Movie v, string file, string? confirmed = null)
    {
        if (!File.Exists(file) || !Scanner.Video(file))
            throw new IOException("재생할 수 있는 영상 파일을 선택하세요.");
        if (Items.Any(x => x.Key != v.Key && string.Equals(x.FilePath, file, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("이미 목록에 있는 영상입니다. 해당 항목을 확인하세요.");
        var copy = v.Copy();
        copy.FilePath = file;
        copy.Unavailable = false;
        var tracks = new FolderIndex().FindTracks(file);
        if (!File.Exists(copy.Subtitle))
            copy.Subtitle = tracks.FirstOrDefault()?.File ?? "";
        copy.Tracks = copy.Tracks.Concat(tracks).DistinctBy(t => t.File, StringComparer.OrdinalIgnoreCase).ToList();
        copy.Duration = 0;
        copy.Height = 0;
        copy.Width = 0;
        copy.Cover = "";
        copy.CoverStamp = 0;
        copy.Size = new FileInfo(file).Length;
        copy.Stamp = File.GetLastWriteTimeUtc(file).Ticks;
        copy.FileSample = MediaIdentity.Sample(file, copy.Size, copy.Stamp);
        if (confirmed != null && confirmed != copy.FileSample) throw new IOException("확인 후 파일이 변경되었습니다. 다시 확인하세요.");
        if (v.Size > 0 && copy.Size != v.Size || v.FileSample != null && v.FileSample != copy.FileSample) copy.AutoChapters = null;
        copy.DetachedFrom = null;
        copy.NeedsFileCheck = false;
        UpdateWorkspace(tx =>
        {
            RememberMove(Guid.NewGuid().ToString("N"), v, copy, [], tx);
            Save(copy, tx);
            MoveReviewReferences(v, copy, [], tx);
        });
        v.FilePath = file;
        v.Unavailable = false;
        v.Subtitle = copy.Subtitle;
        v.Tracks = copy.Tracks;
        v.AutoChapters = copy.AutoChapters;
        v.Cover = "";
        v.CoverStamp = 0;
        v.Duration = 0;
        v.Height = 0;
        v.Width = 0;
        v.Size = copy.Size;
        v.Stamp = copy.Stamp;
        v.FileSample = copy.FileSample;
        v.DetachedFrom = null;
        v.NeedsFileCheck = false;
        v.InvalidateCover();
    }
    public void Remove(Movie v)
    {
        if (!ReferenceEquals(FindMovie(v.Key), v)) return;
        bool clearQueue = QueueContains([v.Key]);
        var shelves = RemapShelves(v, null);
        var groups = GroupFor(v.Key) == null ? null : TitleGroup.Remap(Settings.TitleGroups, new() { [v.Key] = null });
        void RemoveReferences(Preferences p)
        {
            if (shelves != null) p.Shelves = shelves;
            if (groups != null) p.TitleGroups = groups;
        }
        UpdateWorkspace(tx =>
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM items WHERE k=$k; DELETE FROM workspace_data WHERE movie=$k";
            cmd.Parameters.AddWithValue("$k", v.Key);
            cmd.ExecuteNonQuery();
            if (clearQueue) ClearQueue(tx);
            ForgetChanges(v.Key, tx);
            if (shelves != null || groups != null) StageSettings(tx, RemoveReferences);
        });
        RemoveReferences(Settings);
        if (clearQueue) QueueForgotten();
        Items.Remove(v);
        byKey.Remove(v.Key);
        ActorsIndex.Invalidate();
        v.InvalidateCover();
    }
    public void Restore(CollectionArchive data) => Restore(data, false);

    void Restore(CollectionArchive data, bool preserveExclusions)
    {
        data.People.Check();
        _ = new TranslationTerms(data.Settings.TranslationTerms);
        data.Settings.CheckLists();
        var incomingKeys = data.Movies.Select(m => m.Key).ToHashSet();
        if (data.Settings.TitleGroups.Any(g => g.Keys.Any(k => !incomingKeys.Contains(k))))
            throw new InvalidDataException("작품 묶음에 누락된 파일이 있습니다.");
        var nextWords = new Wording(data.Settings.WordRules);
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM items; DELETE FROM preferences WHERE k GLOB 'batch:*'; INSERT OR REPLACE INTO preferences(k,doc) VALUES('main',$doc); INSERT OR REPLACE INTO preferences(k,doc) VALUES('actors',$actors)";
        cmd.Parameters.AddWithValue("$actors", JsonSerializer.Serialize(data.People));
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(data.Settings));
        cmd.ExecuteNonQuery();
        foreach (var movie in data.Movies)
            Save(movie, tx);
        cmd.CommandText = "DELETE FROM workspace_data WHERE movie<>'' AND movie NOT IN (SELECT k FROM items)";
        cmd.ExecuteNonQuery();
        ClearQueue(tx);
        if (!preserveExclusions) DeleteLocal(ExcludedArea, tx: tx);
        DeleteLocal("folder-status", tx: tx);
        DeleteLocal("release-interval", tx: tx);
        DeleteLocal("actor-releases", tx: tx);
        var policy = LocalFolders.For(data.Settings.Folders);
        PutLocal("folder-detection", policy, tx: tx);
        cmd.CommandText = "DELETE FROM library_edits";
        cmd.ExecuteNonQuery();
        tx.Commit();
        QueueForgotten();
        exclusions = null;
        fileIndex.Clear();
        CoverCache.Clear();
        Items.Clear();
        Items.AddRange(data.Movies);
        byKey.Clear();
        LocalFolders = policy;
        Settings = data.Settings;
        Book = data.People;
        Words = nextWords;
        ActorsIndex.Invalidate();
        foreach (var movie in Items)
        {
            movie.GenreNames = Settings.GenreNames;
            BindPeople(movie);
            byKey.Add(movie.Key, movie);
        }
    }
    public void Backup(string target)
    {
        if (File.Exists(target))
            throw new IOException("이미 사용 중인 파일 이름입니다. 새 이름을 선택하세요.");
        using var connection = new SqliteConnection(Paths.ConnectionString(target));
        connection.Open();
        db.BackupDatabase(connection);
    }
    public void Dispose()
    {
        db.Dispose();
        CoverCache.Clear();
    }
}

