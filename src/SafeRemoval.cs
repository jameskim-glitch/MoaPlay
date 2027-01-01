using Microsoft.Win32.SafeHandles;
using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace MoaPlay;

// A cleanup plan contains individual files, never a directory to remove recursively.
// Pin the exact NTFS entry while checking and deleting it. A reparse point, hard
// link, busy file, changed export or redirected parent must not become a target.
internal sealed partial class SafeRemoval : IDisposable
{
    const uint Read = 0x80000000, Delete = 0x10000, OpenExisting = 3, OpenReparsePoint = 0x00200000;
    const int Disposition = 4;
    readonly SafeFileHandle handle;

    [StructLayout(LayoutKind.Sequential)]
    struct Details
    {
        public FileAttributes Attributes;
        public FileTime Creation, Access, Modified;
        public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
        public readonly long Bytes => ((long)SizeHigh << 32) | SizeLow;
        public readonly long Stamp => DateTime.FromFileTimeUtc(((long)Modified.dwHighDateTime << 32) | (uint)Modified.dwLowDateTime).Ticks;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out Details info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref int value, uint size);

    internal static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path.AsSpan(2).Contains(':') || path.Contains('\0'))
            throw new IOException("로컬 드라이브의 일반 파일만 정리할 수 있습니다.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static void CheckParents(string file)
    {
        for (var dir = Directory.GetParent(file); dir != null; dir = dir.Parent)
            if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("연결된 폴더는 정리 대상에서 제외됩니다. " + dir.Name);
    }

    internal static string ValidateRoot()
    {
        var root = Normalize(Paths.Root);
        if (Path.GetDirectoryName(root) == null ||
            new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.MyDocuments,
                    Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Windows,
                    Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.CommonApplicationData }
                .Any(f => root.Equals(Environment.GetFolderPath(f), StringComparison.OrdinalIgnoreCase)) ||
            root.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
            throw new IOException("앱 전용 데이터 폴더에서만 정리할 수 있습니다. 데이터 경로를 확인하세요.");
        CheckParents(Path.Combine(root, "library.sqlite"));
        return root;
    }

    internal SafeRemoval(ManagedFile entry, string root)
    {
        string name = Normalize(entry.PathName);
        if (!name.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            (entry.Kind != DataKind.Backup || entry.Digest.Length != 64 || !Path.GetExtension(name).Equals(".zip", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("데이터 폴더 밖의 파일은 지울 수 없습니다.");
        CheckParents(name);
        // The absolute path of a copied SRT can exceed MAX_PATH on Windows.
        // Normalize and validate the drive path before applying the long-path prefix.
        handle = CreateFileW(@"\\?\" + name, Read | Delete, 0, IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
                throw SystemError(name);
            if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.ReadOnly)) != 0 ||
                info.Links != 1 || entry.Bytes != info.Bytes || entry.Modified != info.Stamp)
                throw new IOException("파일이 변경되었거나 보호되어 있습니다. " + Path.GetFileName(name));
            var real = new StringBuilder(Math.Max(512, name.Length + 12));
            uint size = GetFinalPathNameByHandleW(handle, real, (uint)real.Capacity, 0);
            if (size == 0 || size >= real.Capacity ||
                !real.ToString().Equals(@"\\?\" + name, StringComparison.OrdinalIgnoreCase))
                throw new IOException("파일의 실제 경로를 확인할 수 없습니다. " + Path.GetFileName(name));
            if (entry.Digest.Length > 0 && Digest(handle) != entry.Digest)
                throw new IOException("저장한 후 내용이 바뀐 파일입니다. " + Path.GetFileName(name));
        }
        catch { handle.Dispose(); throw; }
    }

    internal static string Digest(SafeFileHandle file, CancellationToken cancel = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int size = (int)Math.Clamp(RandomAccess.GetLength(file), 4096, 256 * 1024);
        var buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            long at = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                int read = RandomAccess.Read(file, buffer, at);
                if (read == 0) break;
                hash.AppendData(buffer, 0, read);
                at += read;
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    static IOException SystemError(string path) =>
        new("정리할 파일을 열 수 없습니다. 다른 프로그램에서 사용 중인지, 쓰기 권한이 있는지 확인해 주세요. " +
            Path.GetFileName(path), new Win32Exception(Marshal.GetLastWin32Error()));

    internal void DeleteNow()
    {
        int value = 1;
        if (!SetFileInformationByHandle(handle, Disposition, ref value, 4))
            throw new IOException("파일을 지우지 못했습니다.", new Win32Exception(Marshal.GetLastWin32Error()));
        handle.Dispose();
    }
    public void Dispose() => handle.Dispose();
}
