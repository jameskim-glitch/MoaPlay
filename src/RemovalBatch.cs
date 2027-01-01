using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MoaPlay;

// One record always means one registered path. Never expand a group, folder,
// actor, bookmark or a filename stem into additional deletion targets.
internal enum RemovalMode { List, Missing, Recycle }
internal sealed record RemovalSource(string Key, string Title, string PathName, string LabelPath, long Bytes, long Stamp,
    string? Sample, bool Review, bool Detached, bool Lost, bool Pending, bool LinkedElsewhere, bool Favorite, int Marks, bool Grouped)
{
    internal bool Matches(Movie m) => Key == m.Key && PathName == m.FilePath && LabelPath == m.LastPath &&
        Bytes == m.Size && Stamp == m.Stamp && Sample == m.FileSample && Review == m.NeedsFileCheck &&
        Lost == m.Unavailable && Favorite == m.Favorite && Marks == m.Scenes.Length && Title == m.DisplayTitle;
}
internal sealed record VideoEntry(uint Volume, ulong Index, long Created, long Length, long Modified, string Fingerprint);
internal sealed record RemovalCandidate(RemovalSource Source, RemovalMode Mode, string Skip, VideoEntry? File = null)
{
    internal RecycleSpace? Space { get; init; }
    internal bool Allowed => Skip.Length == 0;
}
internal sealed record RemovalFailure(RemovalSource Source, string Reason);
internal sealed record RemovalResult(RemovalCandidate[] Completed, RemovalFailure[] Failed, bool Stopped);
internal readonly record struct RemovalProgress(int Done, int Total, string Name);

internal static class RemovalBatch
{
    internal static readonly string[] Titles = ["목록에서만 제거", "연결 끊긴 항목만 정리", "원본을 휴지통으로 이동"];
    internal static RemovalSource[] Capture(Library db, IEnumerable<Movie> selected)
    {
        var pending = db.PendingCaptions().Select(t => t.Key).ToHashSet();
        var linked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in db.Items)
        {
            if (m.Cover.Length > 0) linked.Add(m.Cover);
            if (m.Subtitle.Length > 0) linked.Add(m.Subtitle);
            foreach (var track in m.Tracks)
            {
                linked.Add(track.File);
                if (track.SourceFile is { } original) linked.Add(original);
            }
        }
        return selected.DistinctBy(m => m.Key).Select(m =>
        {
            if (!ReferenceEquals(db.FindMovie(m.Key), m)) throw new InvalidOperationException("목록이 바뀌었습니다. 영상을 다시 선택하세요.");
            return new RemovalSource(m.Key, m.DisplayTitle, m.FilePath, m.LastPath, m.Size, m.Stamp, m.FileSample, m.NeedsFileCheck,
                m.DetachedFrom != null, m.Unavailable, pending.Contains(m.Key), linked.Contains(m.FilePath), m.Favorite, m.Scenes.Length,
                db.GroupFor(m.Key) != null);
        }).ToArray();
    }

    static string CheckLocal(RemovalSource item)
    {
        string name = SafeRemoval.Normalize(item.PathName);
        if (!string.Equals(name, item.PathName, StringComparison.OrdinalIgnoreCase) || !Scanner.Video(name))
            throw new IOException("일반 영상 경로가 아닙니다.");
        var drive = new DriveInfo(Path.GetPathRoot(name)!);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady)
            throw new IOException("저장 장치나 네트워크 연결을 확인하세요.");
        return name;
    }

    // File.Exists also reports false for denied access and disconnected media.
    // Accept only a real not-found result beneath a reachable local volume.
    internal static bool ConfirmMissing(RemovalSource item)
    {
        if (item.Detached || item.Review || item.Pending) return false;
        string name = CheckLocal(item);
        try { _ = File.GetAttributes(name); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        bool reached = false;
        for (var parent = Directory.GetParent(name); parent != null; parent = parent.Parent)
        {
            try
            {
                var flags = File.GetAttributes(parent.FullName);
                if ((flags & FileAttributes.ReparsePoint) != 0 || (flags & FileAttributes.Directory) == 0) return false;
                reached = true;
            }
            catch (Exception ex) when (!reached && ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
        if (!reached) return false;
        try { _ = File.GetAttributes(name); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    internal static VideoEntry CheckVideo(RemovalSource item)
    {
        if (item.Detached || item.Review || item.Lost || item.Pending || item.LinkedElsewhere)
            throw new IOException("연결 상태를 확인해야 하는 영상입니다.");
        string name = CheckLocal(item);
        if (new DriveInfo(Path.GetPathRoot(name)!).DriveType != DriveType.Fixed ||
            FolderPolicy.Below(name, Paths.Root) || FolderPolicy.Below(name, Paths.Tools) ||
            FolderPolicy.Below(name, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ||
            name.Split(Path.DirectorySeparatorChar).Any(s => s.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("이 위치에서는 휴지통 이동을 지원하지 않습니다.");
        if (item.Bytes <= 0 || item.Stamp <= 0)
            throw new IOException("크기나 수정 시각이 없습니다. 다시 스캔하세요.");
        SafeRemoval.CheckParents(name);
        return SafeRemoval.InspectVideo(name, item);
    }
    internal static string Reason(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "접근 권한이 없습니다.",
        FileNotFoundException or DirectoryNotFoundException => "파일이나 폴더를 찾지 못했습니다.",
        OperationCanceledException => "작업을 취소했습니다.",
        IOException or InvalidDataException => ex.Message,
        _ => "파일 상태를 확인하지 못했습니다."
    };

    static RemovalCandidate InspectOne(RemovalSource item, RemovalMode mode, Dictionary<string, RecycleSpace> volumes)
    {
        RemovalCandidate Blocked(string reason) => new(item, mode, reason);
        if (item.Pending) return Blocked("자막 작업 대기 중");
        if (mode == RemovalMode.List) return new(item, mode, "");
        if (item.Detached || item.Review) return Blocked("교체 또는 분리된 경로 · 먼저 연결 확인");
        try
        {
            if (mode == RemovalMode.Missing)
                return ConfirmMissing(item) ? new(item, mode, "") : Blocked("파일이 있거나 연결 상태 확인 필요");
            if (mode != RemovalMode.Recycle) return Blocked("작업을 다시 선택하세요.");
            if (item.Lost) return Blocked("연결 끊김 · 다시 스캔하세요.");
            if (item.LinkedElsewhere) return Blocked("자막이나 표지로도 사용하는 파일");
            var file = CheckVideo(item);
            var drive = Path.GetPathRoot(item.PathName)!;
            if (!volumes.TryGetValue(drive, out var space)) volumes[drive] = space = RecycleSpace.Read(drive);
            if (space.Available is long free && file.Length > free) return Blocked("휴지통에 남은 용량 부족");
            return new(item, mode, "", file) { Space = space };
        }
        catch (Exception ex) { return Blocked(Reason(ex)); }
    }

    internal static RemovalCandidate[] Inspect(RemovalSource[] items, RemovalMode mode,
        IProgress<RemovalProgress>? progress = null, CancellationToken ct = default)
    {
        List<RemovalCandidate> result = new(items.Length);
        var observed = new HashSet<string>();
        var volumes = new Dictionary<string, RecycleSpace>(StringComparer.OrdinalIgnoreCase);
        long next = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!observed.Add(item.Key)) continue;
            result.Add(InspectOne(item, mode, volumes));
            if (Environment.TickCount64 >= next || result.Count == items.Length)
            {
                progress?.Report(new(result.Count, items.Length, item.Title));
                next = Environment.TickCount64 + 90;
            }
        }
        return [..result];
    }

    // Check again after the backup. Cancellation stops between files and still
    // returns a receipt for every item which has already reached the Recycle Bin.
    internal static RemovalResult Execute(RemovalCandidate[] rows, RemovalMode mode, IProgress<RemovalProgress>? progress,
        CancellationToken ct, Func<RemovalCandidate, CancellationToken, bool>? recycle = null)
    {
        if (!Enum.IsDefined(mode) || rows.Length == 0 || rows.Any(r => !r.Allowed || r.Mode != mode || r.Source.Pending) ||
            rows.Select(r => r.Source.Key).Distinct().Count() != rows.Length)
            throw new InvalidOperationException("대상과 작업이 일치하지 않습니다. 다시 확인하세요.");
        if (mode == RemovalMode.Recycle)
        {
            string problem;
            try { problem = RecycleSpace.Problem(rows, true); }
            catch (Exception ex) { problem = Reason(ex); }
            if (problem != "") return new([], rows.Select(r => new RemovalFailure(r.Source, problem)).ToArray(), false);
        }
        var done = new List<RemovalCandidate>();
        var failed = new List<RemovalFailure>();
        long next = 0;
        foreach (var row in rows)
        {
            if (ct.IsCancellationRequested) break;
            var item = row.Source;
            try
            {
                if (mode == RemovalMode.Missing && !ConfirmMissing(item))
                    throw new IOException("파일이 다시 연결됐거나 상태가 바뀌었습니다.");
                if (mode == RemovalMode.Recycle)
                {
                    if (row.File == null || CheckVideo(item) != row.File)
                        throw new IOException("검토 후에 파일이 변경됐습니다.");
                    ct.ThrowIfCancellationRequested();
                    if (!(recycle ?? WindowsRecycle.Move)(row, ct))
                        throw new IOException("Windows가 휴지통 이동을 확인하지 못했습니다. 목록에 남겼습니다.");
                }
                done.Add(row);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { failed.Add(new(item, Reason(ex))); }
            int completed = done.Count + failed.Count;
            if (Environment.TickCount64 >= next || completed == rows.Length)
            {
                progress?.Report(new(completed, rows.Length, item.Title));
                next = Environment.TickCount64 + 90;
            }
        }
        return new([..done], [..failed], done.Count + failed.Count != rows.Length);
    }
}

internal sealed partial class SafeRemoval
{
    // Read-only inspection. No delete handle or disposition call is used for a video.
    internal static VideoEntry InspectVideo(string name, RemovalSource movie)
    {
        using SafeFileHandle h = CreateFileW(@"\\?\" + name, Read, (uint)(FileShare.Read | FileShare.Delete),
            IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
        if (h.IsInvalid || !GetFileInformationByHandle(h, out var info)) throw SystemError(name);
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReadOnly | FileAttributes.ReparsePoint |
            FileAttributes.System | FileAttributes.Offline)) != 0 || info.Links != 1)
            throw new IOException("읽기 전용, 링크 또는 보호된 파일입니다.");
        if (info.Bytes != movie.Bytes || info.Stamp != movie.Stamp)
            throw new IOException("등록 뒤 파일 크기나 수정 시각이 바뀌었습니다.");
        var path = new StringBuilder(Math.Max(512, name.Length + 12));
        uint length = GetFinalPathNameByHandleW(h, path, (uint)path.Capacity, 0);
        if (length == 0 || length >= path.Capacity || !path.ToString().Equals(@"\\?\" + name, StringComparison.OrdinalIgnoreCase))
            throw new IOException("등록된 경로와 실제 파일 경로가 다릅니다.");
        string? sample = MediaIdentity.Sample(name, info.Bytes, info.Stamp);
        if (sample == null || movie.Sample != null && movie.Sample != sample)
            throw new IOException("등록한 영상과 내용이 다르거나 확인할 수 없습니다.");
        return new(info.Volume, ((ulong)info.IdHigh << 32) | info.IdLow,
            ((long)info.Creation.dwHighDateTime << 32) | (uint)info.Creation.dwLowDateTime,
            info.Bytes, info.Stamp, sample);
    }
}
