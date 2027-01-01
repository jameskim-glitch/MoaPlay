using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoaPlay;

internal enum Cleanup { History, Images, Unused, Catalog, Backups, Library, Everything }
internal enum DataKind { Library, FilmCache, Thumb, Cover, Caption, Job, ImageTemp, CaptionTemp, Backup, Log }
internal sealed record ManagedFile(string PathName, DataKind Kind, long Bytes, long Modified, bool Used = false,
    bool Personal = false, bool Outside = false, string Digest = "")
{
    internal bool Included(Cleanup mode) => mode switch
    {
        Cleanup.Everything => true,
        Cleanup.History => false,
        Cleanup.Images => Kind is DataKind.Thumb or DataKind.ImageTemp || Kind == DataKind.Cover && !Personal,
        Cleanup.Unused => !Used && Kind is DataKind.Thumb or DataKind.Cover or DataKind.Caption or
            DataKind.Job or DataKind.ImageTemp or DataKind.CaptionTemp,
        Cleanup.Catalog => Kind is DataKind.FilmCache or DataKind.ImageTemp ||
            Kind == DataKind.Cover && !Personal || Kind == DataKind.Thumb && Path.GetFileName(PathName).Length > 36,
        Cleanup.Library => Kind is DataKind.FilmCache or DataKind.Thumb or DataKind.Cover or DataKind.ImageTemp or DataKind.Job or DataKind.CaptionTemp,
        Cleanup.Backups => Kind == DataKind.Backup,
        _ => false
    };
}

// Scan only the app's own namespaces. Neither imported folders nor paths from a
// restored archive are walked. Unknown items and external tracks are preserved.
internal sealed class DataInventory
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static Regex Pattern(string expr) => new(@"\A(?:" + expr + @")\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex Main = Pattern(@"library\.sqlite(?:-shm|-wal|-journal)?");
    static readonly Regex Film = Pattern(@"filmography\.sqlite(?:-shm|-wal|-journal)?");
    static readonly Regex Thumbnail = Pattern(@"[0-9a-f]{32}(?:\.[0-9a-f]{16})?\.jpg");
    static readonly Regex ThumbTemp = Pattern(@"[0-9a-f]{32}(?:\.[0-9a-f]{16})?\.jpg\.[0-9a-f]{32}\.tmp");
    static readonly Regex Image = Pattern(@"[0-9a-f]{64}\.jpg");
    static readonly Regex ImageTemp = Pattern(@"[0-9a-f]{32}\.partial");
    internal static readonly Regex Copy = Pattern(@"[0-9a-f]{32}\.(?:[0-9]{8}-[0-9]{9}\.[0-9a-f]{32}\.(?:[a-z]{2}|original|auto|edit)|[0-9a-f]{32}\.restored)\.srt");
    static readonly Regex SubTemp = Pattern(@"\.moaplay-[0-9a-f]{32}\.tmp");
    static readonly Regex Job = Pattern(@"(?:job|status)\.json(?:\.new)?|result\.srt");
    static readonly Regex BackupTemp = Pattern(@"(?:(?:(?:업데이트전-[0-9.]+|복원전)-[0-9]{8}-[0-9]{9}|MoaPlay-[0-9]{8}-[0-9]{6})\.zip\.|\.moaplay-backup-)[0-9a-f]{32}\.tmp");
    static readonly string[] Areas = ["Thumbnails", "Covers", "Subtitles", "Jobs", "Backups"];

    internal string Root { get; }
    internal List<ManagedFile> Files { get; } = [];
    internal List<string> Issues { get; } = [];
    internal List<string> Missing { get; } = [];
    internal int OtherFiles { get; private set; }
    internal int Movies { get; }
    internal int History { get; }
    internal bool QueueSaved { get; }
    internal int Markers { get; }
    internal int Online { get; }
    internal int Profiles { get; }
    internal int Watches { get; }
    internal int Folders { get; }
    internal int Playlists { get; }
    internal int People { get; }
    internal IReadOnlyList<BackupFile> Extra { get; }
    internal int Backups => Files.Count(x => x.Kind == DataKind.Backup);
    internal int Outside => Files.Count(x => x.Outside);
    internal long Bytes => Files.Sum(x => x.Bytes);
    internal ManagedFile[] For(Cleanup mode) => Files.Where(f => f.Included(mode)).ToArray();

    internal static string Size(long size) => size switch
    {
        < 1024 => $"{size:N0} B",
        < 1048576 => $"{size / 1024d:0.#} KB",
        < 1073741824 => $"{size / 1048576d:0.#} MB",
        _ => $"{size / 1073741824d:0.##} GB"
    };

    internal bool Available(Cleanup mode) => mode switch
    {
        Cleanup.History => History != 0 || QueueSaved,
        Cleanup.Catalog => Online + Profiles + Watches != 0 || Files.Any(x => x.Included(mode)),
        Cleanup.Library => Movies + Folders + People + Playlists + Watches != 0 || Files.Any(x => x.Included(mode)),
        Cleanup.Everything => true,
        _ => Files.Any(x => x.Included(mode))
    };

    internal DataInventory(Library db, IReadOnlyList<BackupFile>? extra = null, bool verifyEmpty = false,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        Root = SafeRemoval.ValidateRoot();
        Extra = extra?.ToArray() ?? [];
        var covers = new HashSet<string>(db.Book.Photos(), Names);
        var personal = db.Book.Edits.Values.Select(e => e.Photo).Where(Artwork.IsKey).ToHashSet(Names);
        var protectedFiles = new HashSet<string>(Names);
        var captions = new HashSet<string>(Names);
        var thumbs = new HashSet<string>(Names);
        Movies = db.Items.Count;
        QueueSaved = db.HasQueue;
        Folders = db.Settings.Folders.Count;
        Playlists = db.Settings.SmartLists.Count + db.Settings.Shelves.Count + db.Settings.TitleGroups.Count + db.Settings.FilingRules.Count;
        Profiles = db.Book.Profiles.Count;
        Watches = db.Settings.Wishes.Count + db.Settings.Followed.Count;
        People = db.Book.Links.Count + db.Book.Edits.Count + Profiles;
        foreach (var movie in db.Items)
        {
            cancel.ThrowIfCancellationRequested();
            if (movie.HasHistory) History++;
            Markers += movie.Scenes.Length;
            if (movie.Online != null || movie.MatchNote.Length > 0 || movie.HiddenCredits.Length + movie.HiddenGenres.Length > 0)
                Online++;
            Protect(movie.FilePath);
            Protect(movie.Cover);
            if (movie.Online != null)
                covers.UnionWith(movie.Online.ArtworkKeys());
            // A missing cover changes CacheFile; retain the live version only.
            thumbs.Add(Path.GetFileName(movie.CacheFile));
            Remember(movie.Subtitle);
            foreach (var line in movie.Tracks)
            {
                Remember(line.File);
                Remember(line.SourceFile);
                if (line.Label.StartsWith("외부 자막", StringComparison.Ordinal))
                    Protect(line.File);
            }
        }
        void Protect(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                protectedFiles.Add(Path.GetFullPath(path));
        }
        void Remember(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                captions.Add(Path.GetFullPath(path));
        }

        var known = verifyEmpty ? [] : db.KnownBackups();
        var ownedCopies = verifyEmpty ? null : db.CaptionCopies();
        var listed = new Dictionary<string, BackupFile>(Names);
        foreach (var file in known.Concat(Extra))
            listed[file.PathName] = file;
        var done = new HashSet<string>(Names);
        void Add(FileInfo file, DataKind kind, bool active = false, bool custom = false,
            bool outside = false, string digest = "")
        {
            if (protectedFiles.Contains(file.FullName)) { OtherFiles++; return; }
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                Issues.Add("연결 파일을 보호했습니다. " + file.Name);
                return;
            }
            if (done.Add(file.FullName))
                Files.Add(new(file.FullName, kind, file.Length, file.LastWriteTimeUtc.Ticks, active, custom, outside, digest));
        }

        void Backup(FileInfo file, bool outside)
        {
            if (done.Contains(file.FullName))
                return;
            listed.TryGetValue(file.FullName, out var saved);
            bool automatic = BackupFile.Automatic.IsMatch(file.Name);
            try
            {
                if (saved != null && (saved.Bytes != file.Length || saved.Modified != file.LastWriteTimeUtc.Ticks ||
                    !Artwork.IsKey(saved.Digest)))
                    throw new InvalidDataException("백업이 바뀌었습니다.");
                var backup = BackupFile.Inspect(file.FullName, cancel);
                if (saved != null && saved.Digest != backup.Digest)
                    throw new InvalidDataException("저장한 백업과 내용이 다릅니다.");
                Add(file, DataKind.Backup, outside: outside, digest: backup.Digest);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                if (saved != null || automatic)
                    Issues.Add("확인할 수 없는 백업을 보호했습니다. " + file.FullName);
                else
                    OtherFiles++;
            }
        }

        // No recursive wildcard enumeration. A link in a managed directory must
        // never cause enumeration or deletion of content outside that folder.
        void Visit(DirectoryInfo folder, string area)
        {
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                Issues.Add("연결 폴더는 건너뛰었습니다. " + folder.Name);
                return;
            }
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                cancel.ThrowIfCancellationRequested();
                string name = entry.Name;
                if (entry is DirectoryInfo child)
                {
                    if (area == "" && Areas.FirstOrDefault(candidate => Names.Equals(candidate, name)) is { } group)
                        Visit(child, group);
                    else if (area == "Jobs" && Guid.TryParseExact(name, "N", out _))
                        Visit(child, "task");
                    else
                        OtherFiles++;
                    continue;
                }
                if (entry is not FileInfo file) continue;
                if (area == "" && Main.IsMatch(name)) Add(file, DataKind.Library);
                else if (area == "" && Film.IsMatch(name)) Add(file, DataKind.FilmCache);
                else if (area == "" && (Names.Equals(name, "errors.log") || Names.Equals(name, "errors.log.old"))) Add(file, DataKind.Log);
                else if (area is "" or "Backups" && BackupTemp.IsMatch(name)) Add(file, DataKind.Backup);
                else if (area is "" or "Backups" && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    Backup(file, false);
                else if (area == "Thumbnails" && Thumbnail.IsMatch(name)) Add(file, DataKind.Thumb, thumbs.Contains(name));
                else if (area == "Thumbnails" && ThumbTemp.IsMatch(name)) Add(file, DataKind.ImageTemp);
                else if (area == "Covers" && Image.IsMatch(name))
                    Add(file, DataKind.Cover, covers.Contains(name[..64]), personal.Contains(name[..64]));
                else if (area == "Covers" && ImageTemp.IsMatch(name)) Add(file, DataKind.ImageTemp);
                else if (area == "Subtitles" && Copy.IsMatch(name) && ownedCopies != null &&
                    ownedCopies.TryGetValue(name, out var digest))
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || protectedFiles.Contains(file.FullName))
                        OtherFiles++;
                    else if (Library.CaptionDigest(file.FullName, cancel) != digest)
                        Issues.Add("저장한 후 내용이 바뀐 자막을 보호했습니다. " + name);
                    else
                        Add(file, DataKind.Caption, captions.Contains(file.FullName), digest: digest);
                }
                else if (area is "Subtitles" or "task" && SubTemp.IsMatch(name)) Add(file, DataKind.CaptionTemp);
                else if (area == "task" && Job.IsMatch(name)) Add(file, DataKind.Job);
                else OtherFiles++;
            }
        }
        Visit(new DirectoryInfo(Root), "");
        foreach (var saved in listed.Values)
        {
            cancel.ThrowIfCancellationRequested();
            if (done.Contains(saved.PathName)) continue;
            try
            {
                string path = SafeRemoval.Normalize(saved.PathName);
                if (!Names.Equals(path, saved.PathName) || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    throw new IOException();
                SafeRemoval.CheckParents(path);
                var attrs = File.GetAttributes(path);
                if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException();
                if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !Names.Equals(Path.GetDirectoryName(path), Root) && !Names.Equals(Path.GetDirectoryName(path), Path.Combine(Root, "Backups")))
                    Backup(new FileInfo(path), true);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Missing.Add(saved.PathName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Issues.Add("백업 위치를 확인할 수 없습니다. " + saved.PathName);
            }
        }
    }
}
