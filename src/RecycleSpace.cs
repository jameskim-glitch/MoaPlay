using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;

namespace MoaPlay;

// Windows can set a smaller bin on each drive. Treat known settings as an
// additional veto only. Never infer that a move is safe from these values.
internal sealed record RecycleSpace(string Root, long? Available)
{
    [StructLayout(LayoutKind.Sequential)]
    struct Usage
    {
        public uint Size;
        public long Bytes, Items;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool GetVolumeNameForVolumeMountPointW(string path, StringBuilder name, uint length);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHQueryRecycleBinW(string root, ref Usage info);

    internal static long Used(string root)
    {
        // The aggregate byte count is sufficient. No access to individual
        // recycle bin entries, filenames or other users' folders is needed.
        var info = new Usage { Size = (uint)Marshal.SizeOf<Usage>() };
        if (SHQueryRecycleBinW(root, ref info) != 0 || info.Bytes < 0)
            throw new IOException("휴지통 사용량을 확인하지 못했습니다.");
        return info.Bytes;
    }

    internal static RecycleSpace Read(string root)
    {
        const string explorer = @"Software\Microsoft\Windows\CurrentVersion\";
        using var policy = Registry.CurrentUser.OpenSubKey(explorer + @"Policies\Explorer");
        if (policy?.GetValue("NoRecycleFiles") is int deny && deny != 0)
            throw new IOException("Windows 정책에서 휴지통 사용을 금지했습니다.");
        long? limit = policy?.GetValue("RecycleBinSize") is int pct && pct is >= 0 and <= 100 ?
            new DriveInfo(root).TotalSize / 100 * pct : null;
        var name = new StringBuilder(128);
        if (!GetVolumeNameForVolumeMountPointW(root, name, (uint)name.Capacity) ||
            !Guid.TryParse(name.ToString().TrimEnd('\\').Split('\\').Last().Replace("Volume", ""), out var id))
            throw new IOException("드라이브의 휴지통 설정을 확인하지 못했습니다.");
        using var volume = Registry.CurrentUser.OpenSubKey(explorer + @"Explorer\BitBucket\Volume\" + id.ToString("B"));
        if (volume?.GetValue("NukeOnDelete") is int permanent && permanent != 0)
            throw new IOException("휴지통을 거치지 않도록 설정된 드라이브입니다.");
        if (volume?.GetValue("MaxCapacity") is int mb && mb >= 0)
            limit = Math.Min(limit ?? long.MaxValue, (long)mb * 1024 * 1024);
        return new(root, limit is long bytes ? Math.Max(0, bytes - Used(root)) : null);
    }

    // Check the sum on each volume, and repeat after confirmation and backup.
    internal static string Problem(IEnumerable<RemovalCandidate> rows, bool refresh = false)
    {
        foreach (var drive in rows.Where(x => x.Mode == RemovalMode.Recycle && x.Allowed)
            .GroupBy(r => r.Space?.Root, StringComparer.OrdinalIgnoreCase))
        {
            if (drive.Key == null) return "휴지통 위치를 다시 확인하세요.";
            var space = refresh ? Read(drive.Key) : drive.First().Space!;
            if (space.Available is long free && drive.Sum(r => (decimal)r.Source.Bytes) > free)
                return $"{space.Root} 휴지통에 남은 용량은 {Times.Bytes(free)}입니다. 선택한 영상을 줄이거나 목록에서만 제거하세요.";
        }
        return "";
    }
}
