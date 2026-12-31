using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;
namespace MoaPlay;

internal sealed record FolderMove(string Old, string Target, int Count, bool Scan, bool Pinned, string[] Lists);

public sealed partial class Preferences
{
    public bool IncludeSubfolders { get; set; } = true;
    public List<string> PinnedFolders { get; set; } = [];
}

public sealed partial class Library
{
    internal static string FolderName(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    internal static string Inside(string path) => FolderName(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

    // Reconcile a watched root only if every registered movie beneath it was
    // selected and every relative suffix maps to the very same destination.
    internal List<FolderMove> FolderChanges(IReadOnlyCollection<LinkMatch> selection)
    {
        var same = StringComparer.OrdinalIgnoreCase;
        var selected = selection.Where(m => m.Target != null && m.Confident).ToDictionary(m => m.Key);
        var watched = Settings.Folders.Select(FolderName).ToHashSet(same);
        var pins = Settings.PinnedFolders.Select(FolderName).ToHashSet(same);
        var rules = Settings.SmartLists.Where(s => s.Criteria.Folder.Length != 0).ToLookup(s => FolderName(s.Criteria.Folder), same);
        var result = new List<FolderMove>();
        var paths = watched.Concat(pins).Concat(rules.Select(g => g.Key)).Distinct(same);
        foreach (var old in paths)
        {
            if (Path.GetPathRoot(old) == old) continue;
            string prefix = Inside(old);
            string? target = null;
            int count = 0;
            bool ok = true;
            foreach (var film in Items)
            {
                if (!film.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!selected.TryGetValue(film.Key, out var m) || m.OldPath != film.FilePath)
                { ok = false; break; }
                var relative = film.FilePath[(prefix.Length - 1)..];
                string path = m.Target!.PathName;
                if (path.Length <= relative.Length || !path.EndsWith(relative, StringComparison.OrdinalIgnoreCase))
                { ok = false; break; }
                string current = FolderName(path[..(path.Length - relative.Length + 1)]);
                if (same.Equals(old, current) || Path.GetPathRoot(current) == current ||
                    target != null && !same.Equals(target, current))
                { ok = false; break; }
                target = current;
                count++;
            }
            if (ok && count > 0 && target != null)
                result.Add(new(old, target, count, watched.Contains(old), pins.Contains(old), rules[old].Select(s => s.Name).ToArray()));
        }
        return result;
    }
    internal Action<Preferences> RepointFolders(IReadOnlyList<LinkMatch> selection, IReadOnlyCollection<FolderMove> approved)
    {
        var proposals = FolderChanges(selection).ToDictionary(x => x.Old, StringComparer.OrdinalIgnoreCase);
        if (approved.Any(m => !proposals.TryGetValue(m.Old, out var t) || m.Target != t.Target || m.Count != t.Count ||
            m.Scan != t.Scan || m.Pinned != t.Pinned || !m.Lists.SequenceEqual(t.Lists)))
            throw new InvalidDataException("폴더나 재생목록이 달라졌습니다. 새 위치를 다시 확인하세요.");
        var map = approved.ToDictionary(x => x.Old, x => x.Target, StringComparer.OrdinalIgnoreCase);
        string Update(string name) => name == "" ? "" : map.GetValueOrDefault(FolderName(name)) ?? name;
        var folders = Settings.Folders.Select(Update).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var pinned = Settings.PinnedFolders.Select(Update).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var lists = Settings.SmartLists.Select(s => s with { Criteria = s.Criteria with { Folder = Update(s.Criteria.Folder) } }).ToList();
        return p => { p.Folders = folders; p.PinnedFolders = pinned; p.SmartLists = lists; };
    }
}
public partial class Shell
{
    internal FolderMove[]? ConfirmLinkChanges(Window owner, LinkMatch[] files)
    {
        var changes = Db.FolderChanges(files);
        if (changes.Count == 0)
            return Sheet.Confirm(owner, "영상 경로 변경", $"체크한 영상 {files.Length:N0}개의 경로와 함께 이동한 자막 연결을 변경합니다. 파일명과 미리 본 경로를 확인하세요.", "연결 복구")
                ? [] : null;
        var panel = new Sheet(owner, "폴더와 영상 연결 복구", 680);
        panel.Body.Put(Head($"영상 {files.Length:N0}개와 함께 옮긴 자막을 연결합니다.", 16));
        panel.Body.Put(Txt("경로를 함께 바꿀 폴더를 선택하세요. 체크를 해제하면 해당 폴더 설정은 유지됩니다. 원본 파일은 이동하지 않습니다.",
            13, Soft, false, true).Space(0, 9));
        var selected = new List<(FolderMove Move, CheckBox Check)>();
        foreach (var move in changes)
        {
            var kinds = new List<string>();
            if (move.Scan) kinds.Add("다시 스캔 대상");
            if (move.Pinned) kinds.Add("즐겨찾는 폴더");
            if (move.Lists.Length > 0) kinds.Add($"스마트 재생목록 {move.Lists.Length}개");
            var title = Check($"{move.Count:N0}편   ·   " + string.Join("   ·   ", kinds), !Directory.Exists(move.Old));
            selected.Add((move, title));
            var row = Col(title, Txt(move.Old, 12.5, Soft, false, true).Space(26, 6),
                Txt("→  " + move.Target, 13, Green, true, true).Space(26, 4));
            if (move.Lists.Length > 0) row.Put(Txt(string.Join("   ·   ", move.Lists), 12, Dim, false, true).Space(26, 5));
            panel.Body.Put(Box(row, Card, 9, Line, 14).Space(0, 13));
        }
        panel.Option("취소");
        panel.Option("연결 복구", panel.Finish, true);
        return panel.ShowForm() == true ? selected.Where(x => x.Check.IsChecked == true).Select(x => x.Move).ToArray() : null;
    }
}
