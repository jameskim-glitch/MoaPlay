using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MoaPlay;

// Only data from the fixed public release is used. A manifest cannot supply a URL,
// executable argument, working directory, deletion list or installation root.
internal sealed record UpdateAsset(string Name, long Size, string Sha256);
internal sealed record UpdateRelease(Version Version, UpdateAsset[] Assets)
{
    // Display-only fields never cross the installer boundary.
    [JsonIgnore] public string Notes { get; init; } = "";
    [JsonIgnore] public DateTimeOffset? Published { get; init; }
    public string Url => $"{UpdateFeed.Site}/releases/tag/v{Version}";
    public string DownloadUrl(UpdateAsset asset) => $"{UpdateFeed.Site}/releases/download/v{Version}/{asset.Name}";
    public UpdateAsset Require(string name)
    {
        var matches = Assets.Where(a => a.Name == name).ToArray();
        if (matches.Length != 1 || matches[0].Size is <= 0 or >= 2147483648 || !UpdatePlan.IsHash(matches[0].Sha256))
            throw new InvalidDataException("이 릴리스에는 확인 가능한 업데이트 파일이 없습니다. GitHub에서 설치 안내를 확인해 주세요.");
        return matches[0];
    }
    public UpdateAsset Archive(string kind) => kind switch
    {
        "app" => Require($"MoaPlay-{Version}-win-x64-app.zip"),
        "translation" => Require($"MoaPlay-{Version}-translation.zip"),
        _ => throw new InvalidDataException("지원하지 않는 업데이트 묶음입니다.")
    };
}

internal sealed record UpdateEntry(string Path, string Archive, long Offset, long CompressedSize, int Method, long Size, string Sha256);
internal sealed record UpdateIndex(int Schema, string Product, string Platform, string Version, UpdateEntry[] Files);
internal sealed record UpdateChange(UpdateEntry File, string? Previous);
internal sealed record UpdateProgress(string Path, long Bytes, long Total, int Index, int Count);
internal sealed record UpdatePlan(UpdateRelease Release, UpdateChange[] Changes, int Unchanged, long Saved)
{
    public const string Manifest = "MoaPlay-update.json";
    public const string Model = "Engine/Tri-1.8B-Translation.Q6_K.gguf";
    public const int IndexMax = 512 * 1024;
    public long Transfer => Changes.Sum(c => c.File.CompressedSize);
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, IgnoreReadOnlyProperties = true,
        MaxDepth = 12, AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static bool IsHash(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);
    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static void Require(bool value, string reason = "업데이트 파일 목록이 올바르지 않습니다.")
    {
        if (!value) throw new InvalidDataException(reason);
    }
    public static bool Allowed(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 160 || path.Contains("..", StringComparison.Ordinal)) return false;
        if (path is "MoaPlay.exe" or "SHA256SUMS.txt" or "사용법.html" or "Source/MoaPlay-source.zip" or
            Model or "Engine/ffmpeg.exe" or "Engine/ffprobe.exe" or "Engine/ggml-large-v3-turbo-q5_0.bin" or
            "Engine/libmpv-2.dll" or "Engine/silero.bin") return true;
        // No sample media, subtitles, configuration, arbitrary DLL search paths,
        // UNC, device names, alternate streams, slashes from another platform, etc.
        if (Regex.IsMatch(path, @"/(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;
        return Regex.IsMatch(path, @"\A(?:Guide/[a-zA-Z0-9_-]+\.(?:png|ico)|Licenses/[a-zA-Z0-9][a-zA-Z0-9_.-]*\.(?:txt|md)|runtimes/(?:vulkan/)?win-x64/(?:native/(?:avx|avx2|avx512|noavx|vulkan)/)?(?:ggml(?:-[a-z0-9-]+)?|llama|mtmd|whisper)\.dll)\z", RegexOptions.CultureInvariant);
    }
    public static void ValidateFile(UpdateEntry file, UpdateRelease release)
    {
        Require(Allowed(file.Path) && IsHash(file.Sha256) && file.Archive == (file.Path == Model ? "translation" : "app"));
        long length = release.Archive(file.Archive).Size;
        Require(file.Size is > 0 and < 2147483648 && file.CompressedSize > 0 && file.Offset >= 30 &&
            file.CompressedSize <= length && file.Offset <= length - file.CompressedSize &&
            (file.Method == 8 || file.Method == 0 && file.Size == file.CompressedSize));
    }
    public static UpdateIndex Parse(byte[] bytes, UpdateRelease release)
    {
        var asset = release.Require(Manifest);
        Require(bytes.Length <= IndexMax && bytes.Length == asset.Size && Same(Convert.ToHexString(SHA256.HashData(bytes)), asset.Sha256),
            "GitHub에 등록된 파일 목록과 받은 내용이 다릅니다. 설치를 중단했습니다.");
        var index = JsonSerializer.Deserialize<UpdateIndex>(bytes, Json) ?? throw new InvalidDataException();
        Require(index is { Schema: 1, Product: "MoaPlay", Platform: "win-x64", Files.Length: > 0 and <= 1024 } &&
            index.Version == release.Version.ToString() && index.Files.All(f => f is not null) &&
            index.Files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == index.Files.Length &&
            index.Files.Any(f => f.Path == "MoaPlay.exe"));
        foreach (var f in index.Files) ValidateFile(f, release);
        Require(index.Files.Sum(f => f.Size) <= 8L * 1024 * 1024 * 1024);
        foreach (var archive in index.Files.GroupBy(f => f.Archive))
        {
            long end = 0;
            foreach (var f in archive.OrderBy(f => f.Offset))
            {
                Require(f.Offset >= end);
                end = f.Offset + f.CompressedSize;
            }
        }
        return index;
    }

    internal static void CheckNode(string path, bool directory, bool mustExist = false)
    {
        FileAttributes attrs;
        try { attrs = File.GetAttributes(path); }
        catch (FileNotFoundException) when (!mustExist) { return; }
        catch (DirectoryNotFoundException) when (!mustExist) { return; }
        Require(!attrs.HasFlag(FileAttributes.ReparsePoint) && attrs.HasFlag(FileAttributes.Directory) == directory,
            "설치 폴더에 연결된 경로나 파일 이름 충돌이 있습니다. 일반 폴더에서 다시 시도해 주세요.");
    }
    internal static void CheckRoot(string root)
    {
        var here = new DirectoryInfo(root);
        Require(here.Parent != null && !here.FullName.StartsWith(@"\\", StringComparison.Ordinal),
            "로컬 드라이브의 모아플레이 폴더에서 업데이트해 주세요.");
        for (var dir = here; dir != null; dir = dir.Parent) CheckNode(dir.FullName, true, true);
    }
    internal static string Target(string root, string relative, bool createParents = false)
    {
        Require(Allowed(relative));
        string current = root;
        string[] parts = relative.Split('/');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            current = Path.Combine(current, parts[i]);
            CheckNode(current, true);
            if (createParents)
            {
                Directory.CreateDirectory(current);
                CheckNode(current, true, true);
            }
        }
        string target = Path.Combine(current, parts[^1]);
        CheckNode(target, false);
        return target;
    }
    public static async Task<string?> Hash(string path, CancellationToken cancel)
    {
        try
        {
            await using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Convert.ToHexString(await SHA256.HashDataAsync(f, cancel).ConfigureAwait(false));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    // Compare actual files. A stale checksum list does not hide a missing file,
    // and a missing optional translation pack stays uninstalled.
    public static async Task<UpdatePlan> Compare(string root, UpdateRelease release, byte[] indexBytes,
        IProgress<UpdateProgress>? progress, CancellationToken cancel)
    {
        CheckRoot(root);
        var index = Parse(indexBytes, release);
        var changes = new List<UpdateChange>();
        int count = 0, unchanged = 0;
        long saved = 0;
        foreach (var file in index.Files)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new(file.Path, 0, 0, ++count, index.Files.Length));
            string? installed = await Hash(Target(root, file.Path), cancel).ConfigureAwait(false);
            if (installed == null && file.Path == Model) continue;
            if (installed != null && Same(installed, file.Sha256))
            {
                unchanged++;
                saved += file.CompressedSize;
            }
            else changes.Add(new(file, installed));
        }
        // Keep the running version intact if anything else cannot be replaced.
        return new(release, changes.OrderBy(c => c.File.Path == "MoaPlay.exe").ToArray(), unchanged, saved);
    }
}
