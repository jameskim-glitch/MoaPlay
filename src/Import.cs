using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace MoaPlay;

public record CollectionResult(List<Movie> Movies, int Skipped = 0, int Notes = 0);
public sealed class FolderIndex
{
    readonly Dictionary<string, Dictionary<string, List<string>>> cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly string[] suffixes = [".ko.srt", ".kr.srt", ".kor.srt", ".ko.vtt", ".kr.vtt", ".kor.vtt", ".ko.ass", ".ko.smi", ".srt", ".vtt", ".ass", ".ssa", ".smi", ".ja.srt", ".jpn.srt", ".ja.vtt", ".ja.ass", ".en.srt", ".en.vtt"];
    static readonly Regex language = new(@"\.(?:[a-z]{2,3}(?:-[a-z]{2,8})?|한국어|한글|일본어|日本語|english|korean|japanese|forced|sdh)(?:\.(?:sdh|forced))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public List<SubtitleTrack> FindTracks(string video)
    {
        var dir = Path.GetDirectoryName(video)!;
        if (!cache.TryGetValue(dir, out var files))
        {
            cache[dir] = files = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string p in Directory.EnumerateFiles(dir))
                {
                    if (!Regex.IsMatch(p, @"\.(srt|vtt|ass|ssa|smi)$", RegexOptions.IgnoreCase))
                        continue;
                    void Index(string key)
                    {
                        if (!files.TryGetValue(key, out var matches))
                            files[key] = matches = [];
                        matches.Add(p);
                    }
                    var name = Path.GetFileNameWithoutExtension(p);
                    Index(name);
                    var match = language.Match(name);
                    if (match.Success && match.Index > 0)
                        Index(name[..match.Index]);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var stem = Path.GetFileNameWithoutExtension(video);
        if (!files.TryGetValue(stem, out var found))
            return [];
        int Rank(string path)
        {
            string suffix = Path.GetFileName(path)[stem.Length..].ToLowerInvariant();
            int position = Array.IndexOf(suffixes, suffix);
            if (position >= 0)
                return position;
            if (Regex.IsMatch(suffix, @"^\.(?:ko|kor|kr|한국어|한글|korean)[.-]"))
                return 7;
            return suffixes.Length;
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Rank).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => new SubtitleTrack("외부 자막  ·  " + Path.GetFileName(p), p)).ToList();
    }
}

public static class Scanner
{
    static readonly HashSet<string> Formats = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".avi", ".mov", ".m4v", ".webm", ".wmv", ".ts", ".m2ts", ".mpeg", ".mpg", ".flv", ".3gp", ".mts", ".asf", ".ogv", ".rmvb", ".vob", ".mxf", ".divx", ".m2v", ".mpe", ".f4v", ".qt" };
    public static bool Video(string p) => Formats.Contains(Path.GetExtension(p));
    public static readonly string Pattern = string.Join(";", Formats.Select(s => "*" + s));
    public static string InferCode(string s)
    {
        var extracted = ProductIds.Scan(s);
        if (extracted.Number != null)
            return extracted.Number.Text;
        var m = Regex.Match(s, @"(?<![A-Za-z0-9])(FC2[-_ ]?PPV[-_ ]?\d{2,8})(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Replace('_', '-').ToUpperInvariant() : "";
    }
    public static CollectionResult Collect(IEnumerable<string> inputs, CancellationToken ct, IProgress<string>? progress = null, FolderIndex? index = null)
    {
        var found = new List<Movie>();
        int errors = 0, notes = 0;
        var idx = index ?? new FolderIndex();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>(inputs.Reverse());
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var p = Path.GetFullPath(stack.Pop());
                if (!visited.Add(p))
                    continue;
                if (Directory.Exists(p))
                {
                    foreach (var path in Directory.EnumerateFileSystemEntries(p, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System }))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (Video(path) || Directory.Exists(path))
                            stack.Push(path);
                    }
                }
                else if (Video(p))
                {
                    var file = new FileInfo(p);
                    if (!file.Exists || file.Length == 0)
                    {
                        errors++;
                        continue;
                    }
                    var tracks = idx.FindTracks(p);
                    var item = new Movie { FilePath = p, Size = file.Length, Stamp = file.LastWriteTimeUtc.Ticks, Tracks = tracks, Subtitle = tracks.FirstOrDefault()?.File ?? "", Code = InferCode(Path.GetFileNameWithoutExtension(p)) };
                    item.FileSample = MediaIdentity.Sample(p, item.Size, item.Stamp);
                    if (Sidecars.Read(item))
                        notes++;
                    found.Add(item);
                    if (found.Count % 20 == 1)
                        progress?.Report($"영상 파일 확인 중   ·   {found.Count:N0}개");
                }
                else if (!File.Exists(p))
                    errors++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { errors++; }
        }
        return new(found, errors, notes);
    }
}


public static class Sidecars
{
    // Only use files that match the selected video's base name. No scraping or remote requests.
    public static bool Read(Movie movie)
    {
        string prefix = Path.Combine(Path.GetDirectoryName(movie.FilePath)!, movie.Name);
        foreach (var ext in new[] { ".jpg", ".png", "-poster.jpg", "-poster.png", ".jpeg" })
        {
            if (File.Exists(prefix + ext))
            {
                movie.Cover = prefix + ext;
                movie.CoverStamp = File.GetLastWriteTimeUtc(movie.Cover).Ticks;
                break;
            }
        }
        string nfo = prefix + ".nfo";
        if (!File.Exists(nfo))
            return false;
        try
        {
            if (new FileInfo(nfo).Length > 2_000_000)
                return false;
            using var xml = XmlReader.Create(nfo, new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2000000 });
            var root = XDocument.Load(xml).Root;
            if (root == null)
                return false;
            movie.Title = root.Element("title")?.Value.Trim() ?? "";
            movie.Description = (root.Element("plot")?.Value ?? root.Element("outline")?.Value ?? "").Trim();
            movie.Studio = root.Element("studio")?.Value.Trim() ?? "";
            string? release = (root.Element("premiered") ?? root.Element("releasedate") ?? root.Element("year"))?.Value.Trim();
            if (release != null && AdvancedRules.ParseDate(release, false) != null) movie.ReleaseDate = release;
            movie.Actors = root.Elements("actor").Select(a => a.Element("name")?.Value.Trim() ?? "").Where(x => x != "").Distinct().ToArray();
            foreach (var actor in root.Elements("actor"))
            {
                var name = actor.Element("name")?.Value.Trim();
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var aliases = actor.Elements("alias").Select(a => a.Value.Trim()).Where(s => s.Length > 0).Distinct().ToArray();
                if (aliases.Length > 0)
                    movie.Aliases[name] = aliases;
            }
            movie.Tags = root.Elements("tag").Concat(root.Elements("genre")).Select(t => t.Value.Trim()).Where(t => t != "").Distinct().ToArray();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException) { return false; }
    }
}

