using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using System.Windows;
using static MoaPlay.Ui;

namespace MoaPlay;

public sealed record CollectionArchive(int Version, List<Movie> Movies, Preferences Settings, string CaptionsRoot)
{
    public ActorBook People { get; init; } = new();
}
public static class Archive
{
    static bool Portable(string name) => Regex.IsMatch(name, @"\A[0-9a-f]{32}\.[A-Za-z0-9_.-]{1,150}\.srt\z", RegexOptions.IgnoreCase);
    public static void Save(Library db, string target) => SaveContents(
        new CollectionArchive(1, db.Items, db.Settings, Paths.Captions) { People = db.Book }, db.CaptionCopies(), target, default);

    internal static void SaveContents(CollectionArchive data, Dictionary<string, string> owned, string target, CancellationToken ct)
    {
        if (File.Exists(target))
            throw new IOException("이미 존재하는 이름입니다. 새 파일 이름을 지정하세요.");
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!,
            ".moaplay-backup-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var stream = zip.CreateEntry("MoaPlay.json").Open())
                    JsonSerializer.Serialize(stream, data);
                foreach (var key in data.Movies.SelectMany(m => m.Online?.ArtworkKeys() ?? []).Concat(data.People.Photos()).Distinct())
                {
                    ct.ThrowIfCancellationRequested();
                    string art = Artwork.PathFor(key);
                    if (File.Exists(art))
                        zip.CreateEntryFromFile(art, "covers/" + key + ".jpg", CompressionLevel.NoCompression);
                }
                foreach (string file in data.Movies.SelectMany(m => m.Tracks.SelectMany(t => new[] { t.File, t.SourceFile ?? "" }).Append(m.Subtitle))
                    .Where(Library.CopyPath).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    if (owned.TryGetValue(Path.GetFileName(file), out var digest) && File.Exists(file) &&
                        (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0 && Library.CaptionDigest(file) == digest)
                        zip.CreateEntryFromFile(file, "titles/" + Path.GetFileName(file));
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, target, false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static CollectionArchive Load(string file, Library? destination = null)
    {
        bool importCaptions = destination != null;
        using var zip = ZipFile.OpenRead(file);
        var entry = zip.GetEntry("MoaPlay.json");
        if (entry == null || entry.Length > 256L * 1024 * 1024)
            throw new InvalidDataException("모아플레이 백업 파일을 선택하세요.");
        using var stream = entry.Open();
        var backup = JsonSerializer.Deserialize<CollectionArchive>(stream) ?? throw new InvalidDataException("빈 백업입니다.");
        if (backup.Version != 1 || backup.Movies == null || backup.Settings?.Folders == null || string.IsNullOrWhiteSpace(backup.CaptionsRoot))
            throw new InvalidDataException("지원하는 형식의 백업이 아닙니다.");
        Library.CheckTerms(backup.Settings.GenreNames);
        _ = new TranslationTerms(backup.Settings.TranslationTerms);
        backup.Settings.CheckLists();
        if (backup.People == null)
            throw new InvalidDataException("배우 정보가 올바르지 않습니다.");
        backup.People.Check();
        var words = new Wording(backup.Settings.WordRules);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var covers = new HashSet<string>();
        long coverBytes = 0;
        string LoadTrack(string p)
        {
            if (string.IsNullOrEmpty(p))
                return "";
            if (!Path.IsPathFullyQualified(p) || !Regex.IsMatch(p, @"\.(srt|vtt|ass|ssa|smi)$", RegexOptions.IgnoreCase))
                throw new InvalidDataException("자막 경로를 확인하세요.");
            if (map.TryGetValue(p, out string? copy))
                return copy;
            if (!importCaptions || !string.Equals(Path.GetDirectoryName(p), backup.CaptionsRoot, StringComparison.OrdinalIgnoreCase))
                return p;
            var name = Path.GetFileName(p);
            if (!Portable(name))
                return p;
            var data = zip.GetEntry("titles/" + name);
            if (data == null)
                return p;
            if (data.Length > 32L * 1024 * 1024 || (total += data.Length) > 2048L * 1024 * 1024)
                throw new InvalidDataException("자막 압축 파일이 너무 큽니다.");
            string dest = Path.Combine(Paths.Captions, name);
            if (!Library.CopyPath(dest) || File.Exists(dest))
                dest = Path.Combine(Paths.Captions, name[..32] + "." + Guid.NewGuid().ToString("N") + ".restored.srt");
            data.ExtractToFile(dest, false);
            destination!.RegisterCopy(dest);
            map[p] = dest;
            return dest;
        }
        void LoadArtwork(IEnumerable<string> keysToLoad, string jacket = "")
        {
            foreach (var artKey in keysToLoad)
            {
                if (!covers.Add(artKey))
                    continue;
                var image = zip.GetEntry("covers/" + artKey + ".jpg");
                if (image == null)
                    continue;
                if (image.Length > Artwork.MaxBytes || (coverBytes += image.Length) > 24L * 1024 * 1024 * 1024)
                    throw new InvalidDataException("이미지 백업이 너무 큽니다.");
                if (importCaptions)
                {
                    using var input = image.Open();
                    byte[] raw = new byte[checked((int)image.Length)];
                    input.ReadExactly(raw);
                    if (input.ReadByte() != -1)
                        throw new InvalidDataException("이미지 크기가 올바르지 않습니다.");
                    Artwork.Save(raw, artKey, artKey != jacket);
                }
            }
        }
        foreach (var m in backup.Movies)
        {
            if (!Guid.TryParseExact(m.Key, "N", out _) || !Scanner.Video(m.FilePath) || !Path.IsPathFullyQualified(m.FilePath) ||
                !seen.Add(m.FilePath) || !keys.Add(m.Key) || m.Rating < 0 || m.Rating > 5 || m.Plays < 0 || m.Tags == null || m.Actors == null ||
                m.Tracks == null || m.Tracks.Any(t => t == null || t.Label == null || t.File == null) ||
                m.Aliases == null || m.Code == null || m.Title == null || m.Studio == null || m.Cover == null || m.Resume < 0 || m.Duration < 0 ||
                m.Tags.Any(string.IsNullOrWhiteSpace) || m.Actors.Any(string.IsNullOrWhiteSpace) || m.Aliases.Any(a => a.Value == null || a.Value.Any(s => s == null)))
                throw new InvalidDataException("백업의 영상 정보를 검증하지 못했습니다.");
            if (m.Description == null || m.MatchNote == null || m.HiddenCredits == null || m.HiddenCredits.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("백업의 작품 정보를 확인하세요.");
            m.Online?.Validate();
            m.CheckTags();
            m.CheckScenes();
            m.GenreNames = backup.Settings.GenreNames;
            m.Words = words;
            LoadArtwork(m.Online?.ArtworkKeys() ?? [], m.Online?.ImageKey ?? "");
            if (m.Cover != "" && (!string.Equals(Path.GetDirectoryName(m.Cover), Path.GetDirectoryName(m.FilePath), StringComparison.OrdinalIgnoreCase)
                || !Regex.IsMatch(m.Cover, @"\.(jpg|jpeg|png)$", RegexOptions.IgnoreCase)))
                m.Cover = "";
            m.Subtitle = LoadTrack(m.Subtitle);
            m.Tracks = m.Tracks.Select(t => t with
            {
                File = LoadTrack(t.File),
                SourceFile = t.SourceFile == null ? null : LoadTrack(t.SourceFile),
                GlossaryPair = Guid.TryParseExact(t.GlossaryPair, "N", out _) ? t.GlossaryPair : null
            }).ToList();
        }
        if (backup.Settings.TitleGroups.Any(g => g.Keys.Any(k => !keys.Contains(k))))
            throw new InvalidDataException("작품 묶음에 누락된 파일이 있습니다.");
        LoadArtwork(backup.People.Photos());
        if (backup.Settings.Folders.Any(f => !Path.IsPathFullyQualified(f)))
            throw new InvalidDataException("폴더 경로가 잘못되었습니다.");
        backup.Settings.GridSize = Math.Clamp(backup.Settings.GridSize, 0, 2);
        backup.Settings.Volume = Math.Clamp(backup.Settings.Volume, 0, 100);
        return backup;
    }
}
public partial class Shell
{
    void SaveBackup(Window parent)
    {
        var dlg = new SaveFileDialog { FileName = "MoaPlay-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip", Filter = "모아플레이 백업|*.zip", DefaultExt = ".zip", AddExtension = true, AddToRecent = false };
        if (dlg.ShowDialog(parent) != true)
            return;
        try
        {
            if (!Path.GetExtension(dlg.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                throw new IOException("백업 파일 이름은 .zip으로 끝나야 합니다.");
            Archive.Save(Db, dlg.FileName);
            string note;
            try
            {
                Db.RememberBackup(dlg.FileName);
                note = "데이터 관리에서 이 백업을 확인할 수 있습니다.";
            }
            catch
            {
                note = "백업 위치를 기록하지 못했습니다. 삭제할 때 데이터 관리에서 이 ZIP을 직접 선택해 주세요.";
            }
            Sheet.Info(parent, "백업 완료", $"영상 정보 {Db.Items.Count:N0}개, 북마크와 반복 구간, 배우 프로필과 활동명 연결, 작품 묶음과 관심 배우·찜, 이미지, 앱에서 만든 자막을 저장했습니다.\n\n{dlg.FileName}\n\n{note}");
        }
        catch (Exception ex) { Sheet.Info(parent, "백업을 저장하지 못했습니다", ex.Message); }
    }
    void RestoreBackup(Sheet parent)
    {
        if (!CanMaintain)
        {
            Sheet.Info(parent, "진행 중인 작업", MaintenanceHint);
            return;
        }
        var dlg = new OpenFileDialog { Title = "모아플레이 백업 복원", Filter = "모아플레이 백업|*.zip" };
        if (dlg.ShowDialog(parent) != true)
            return;
        try
        {
            var contents = Archive.Load(dlg.FileName);
            if (!Sheet.Confirm(parent, "백업에서 복원", $"현재 라이브러리와 설정을 백업에 있는 영상 {contents.Movies.Count:N0}개의 정보와 설정으로 교체합니다. 현재 정보는 데이터 폴더에 먼저 백업합니다. 원본 영상 파일은 변경하지 않습니다.\n\n직접 만든 백업 파일만 여세요.", "백업 후 복원"))
                return;
            string rescue = Path.Combine(Paths.Root, "복원전-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff") + ".zip");
            Archive.Save(Db, rescue);
            var restored = Archive.Load(dlg.FileName, Db);
            Db.Restore(restored);
            previousScan = null;
            ResetCaptionSelection();
            ClearVisits();
            Jobs.Clear();
            parent.Close();
            suppress = true;
            Sort.SelectedIndex = Math.Clamp(Pref.Sort, 0, 6);
            suppress = false;
            Navigate(Section.All);
            Toast("복원했습니다. 기존 목록은 데이터 폴더에 보관했습니다.");
        }
        catch (Exception ex) { Sheet.Info(parent, "복원하지 못했습니다", ex.Message); }
    }
}

