using System.Diagnostics;
using System.Security.Cryptography;
using static MoaPlay.UpdatePlan;

namespace MoaPlay;

// All work is confined to the installation volume. Staged names are numbers,
// never paths supplied by the server. Only the confirmed set can be replaced.
internal sealed class UpdateStage(string root, Guid id, UpdatePlan plan)
{
    internal string Root => root;
    internal Guid Id => id;
    internal UpdatePlan Plan => plan;
    internal static string Folder(string root, Guid id) => Path.Combine(root, ".moaplay-update-" + id.ToString("N"));
    internal string Dir => Folder(root, id);
    internal string Helper => Path.Combine(Dir, "MoaPlay.exe");
    internal string Part => Path.Combine(Dir, "member.part");
    internal string New(int i) => Path.Combine(Dir, $"{i:D4}.new");
    internal string Old(int i) => Path.Combine(Dir, $"{i:D4}.old");
    internal bool KeepBackups { get; private set; }

    public static UpdateStage Create(string root, UpdatePlan plan)
    {
        CheckRoot(root);
        var stage = new UpdateStage(root, Guid.NewGuid(), plan);
        Require(plan.Changes.Length > 0 && !Directory.Exists(stage.Dir));
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        long extra = plan.Changes.Max(c => c.File.Method == 8 ? c.File.CompressedSize : 0L);
        long needed = plan.Changes.Sum(c => c.File.Size) + extra + new FileInfo(Target(root, "MoaPlay.exe")).Length;
        Require(drive.AvailableFreeSpace >= needed + 16 * 1024 * 1024, "설치 드라이브의 여유 공간이 부족합니다.");
        Directory.CreateDirectory(stage.Dir);
        CheckNode(stage.Dir, true, true);
        return stage;
    }

    public async Task Verify(int i, CancellationToken cancel)
    {
        var file = plan.Changes[i].File;
        string path = New(i);
        CheckNode(path, false, true);
        Require(new FileInfo(path).Length == file.Size && await Hash(path, cancel).ConfigureAwait(false) is { } hash &&
            Same(hash, file.Sha256), "받은 파일의 크기 또는 내용이 일치하지 않아 설치를 중단했습니다.");
        if (file.Path == "MoaPlay.exe")
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            Require(v.OriginalFilename == "MoaPlay.dll" && v.ProductName == "모아플레이" &&
                new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart) == plan.Release.Version,
                "새 실행 파일의 제품이나 버전이 예상과 달라 설치를 중단했습니다.");
        }
    }

    public async Task Preflight(CancellationToken cancel)
    {
        CheckRoot(Dir);
        Require(plan.Changes.Length is > 0 and <= 1024 &&
            plan.Changes.Select(c => c.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == plan.Changes.Length);
        for (int i = 0; i < plan.Changes.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var change = plan.Changes[i];
            ValidateFile(change.File, plan.Release);
            Require(change.Previous == null || IsHash(change.Previous));
            Require(!File.Exists(Old(i)) && !Directory.Exists(Old(i)));
            await Verify(i, cancel).ConfigureAwait(false);
            var target = Target(root, change.File.Path);
            var before = await Hash(target, cancel).ConfigureAwait(false);
            Require(string.Equals(before, change.Previous, StringComparison.OrdinalIgnoreCase),
                "확인 후 설치 파일이 변경됐습니다. 업데이트를 다시 확인해 주세요.");
        }
    }

    static string Digest(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    // Only the helper calls this after the original process has closed.
    // Leave a recovery copy if an external lock prevents a clean rollback.
    internal void Apply(Func<bool> launch)
    {
        var replaced = new Stack<int>();
        try
        {
            for (int i = 0; i < plan.Changes.Length; i++)
            {
                CheckRoot(Dir);
                var c = plan.Changes[i];
                string dest = Target(root, c.File.Path, true);
                CheckNode(New(i), false, true);
                Require(!File.Exists(Old(i)) && !Directory.Exists(Old(i)));
                Require(Same(Digest(New(i)), c.File.Sha256));
                if (c.Previous != null)
                {
                    Require(Same(Digest(dest), c.Previous));
                    try { File.Replace(New(i), dest, Old(i)); }
                    catch
                    {
                        // Windows can leave a backup behind on a partial ReplaceFile.
                        if (File.Exists(Old(i))) replaced.Push(i);
                        throw;
                    }
                }
                else File.Move(New(i), dest);
                replaced.Push(i);
                Require(Same(Digest(dest), c.File.Sha256));
            }
            KeepBackups = !launch(); // A slow, still running process may own the files.
        }
        catch
        {
            foreach (int i in replaced)
            {
                try
                {
                    CheckRoot(Dir);
                    var c = plan.Changes[i];
                    string dest = Target(root, c.File.Path);
                    if (File.Exists(dest))
                    {
                        if (c.Previous != null && Same(Digest(dest), c.Previous)) continue;
                        Require(Same(Digest(dest), c.File.Sha256));
                    }
                    if (c.Previous == null)
                    {
                        if (File.Exists(dest)) File.Move(dest, New(i));
                    }
                    else
                    {
                        CheckNode(Old(i), false, true);
                        Require(Same(Digest(Old(i)), c.Previous));
                        if (File.Exists(dest)) File.Replace(Old(i), dest, null);
                        else File.Move(Old(i), dest);
                        Require(Same(Digest(dest), c.Previous));
                    }
                }
                catch { KeepBackups = true; }
            }
            throw;
        }
    }

    internal void WriteRecoveryList()
    {
        try
        {
            CheckRoot(Dir);
            using var file = new FileStream(Path.Combine(Dir, "recovery.txt"), FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file);
            writer.WriteLine("모아플레이 업데이트 이전의 파일 이름과 위치");
            for (int i = 0; i < plan.Changes.Length; i++)
                if (File.Exists(Old(i))) writer.WriteLine($"{Path.GetFileName(Old(i))}    {plan.Changes[i].File.Path}");
        }
        catch { /* Preserve existing backups even when there is no space for the list. */ }
    }

    internal void Cleanup(bool worker = false)
    {
        if (KeepBackups) return;
        try
        {
            CheckRoot(Dir);
            void Remove(string path)
            {
                CheckNode(path, false);
                File.Delete(path);
            }
            Remove(Part);
            for (int i = 0; i < plan.Changes.Length; i++)
            {
                Remove(New(i));
                if (worker) Remove(Old(i));
            }
            if (!worker) Remove(Helper);
            if (!Directory.EnumerateFileSystemEntries(Dir).Any()) Directory.Delete(Dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }
}
