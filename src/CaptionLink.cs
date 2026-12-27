using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoaPlay;

// External weights are read in place. Neither the downloader, installer nor the
// library archive owns them. Only this machine's database keeps the paths.
internal sealed record CaptionLink(string FileName, string Variant, long[] Sizes, long[] Modified)
{
    const string First = "-00001-of-00003.gguf";
    internal static string Guide(TranslationMode mode) => mode switch
    {
        TranslationMode.Anis => "https://krmod.anis.co.kr/ai-lab/getrans/download",
        TranslationMode.Hy7 => "https://huggingface.co/tencent/Hy-MT3-7B-GGUF/tree/main",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
    internal static string Instructions(TranslationMode mode) => mode == TranslationMode.Anis ?
        "공식 안내에서 이용 조건을 확인하고 0.2.0 Q4_K_M 파일을 받으세요. 세 조각은 한 폴더에 두고 00001 파일을 선택하세요." :
        "공식 파일 목록에서 Q4_K_M(5.15GB, 권장), Q8_0 또는 IQ2 중 하나를 받아 선택하세요.";
    internal static string Missing(TranslationMode mode) =>
        $"{CaptionModels.Name(mode)} 파일을 찾을 수 없거나 변경됐습니다. 자막 모델 관리에서 다시 연결하세요.";

    static (string Name, long Size, string? Hash)[] Parts(TranslationMode mode, string path)
    {
        if (!CaptionModels.Linked(mode) || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("직접 받은 GGUF 파일을 선택하세요.");
        if (!File.Exists(path)) throw new InvalidDataException(Missing(mode));
        long size = new FileInfo(path).Length;
        if (mode == TranslationMode.Hy7)
        {
            return size switch
            {
                3868365664 => [("IQ2", size, "78a1aea29301d7aab917ce9fe29ed22f37713ea4c2a61bd0459d307930977e50")],
                5145531232 => [("Q4_K_M", size, "e08a5098918c6615e1a84fbe714637237bfdc832e17761bdde4bb65878eb17c9")],
                8725748608 => [("Q8_0", size, "f116ef733c802630375183ba5f6c8f92506f2d354ed708f5b2b9efb7cf621849")],
                _ => throw new InvalidDataException("텐센트 공식 Hy-MT3 7B GGUF 파일을 선택하세요. 다운로드가 끝났는지도 확인하세요.")
            };
        }
        if (path.EndsWith(First, StringComparison.OrdinalIgnoreCase))
            return [
                ("Q4_K_M", 43308864, "f8d3dd738609a4818911d076f76a313e59aab70b319676d84fa4adaccf0cb7d6"),
                ("Q4_K_M", 1926758592, "431b10cc853b4be07c62aed1e296967c827777ce7af6cfd88213b7cf3bacb0c1"),
                ("Q4_K_M", 1446046080, "40bffaf11a843049a12c39f4a1eb3b05c29c2ddb22f9bb17eb8663826750cd00")
            ];
        if (path.EndsWith("-of-00003.gguf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("세 조각 중 이름이 00001-of-00003.gguf로 끝나는 첫 파일을 선택하세요.");
        // A locally merged split file may have slightly different header padding.
        if (size is < 3416000000 or > 3416200000)
            throw new InvalidDataException("ANIS GeTrans 0.2.0 Q4_K_M 파일을 선택하세요. 분할판은 00001부터 연결합니다.");
        return [("Q4_K_M", size, null)];
    }

    static string PartFile(string path, int i) => i == 0 ? path : path[..^First.Length] + $"-{i + 1:D5}-of-00003.gguf";

    internal static void CheckHeader(ReadOnlySpan<byte> header, TranslationMode mode)
    {
        if (header.Length < 24 || !header[..4].SequenceEqual("GGUF"u8) || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != 3)
            throw new InvalidDataException("GGUF 파일 형식이 올바르지 않습니다.");
        if (mode == TranslationMode.Anis)
        {
            string prefix = Encoding.UTF8.GetString(header);
            if (!prefix.Contains("gemma4") || !prefix.Contains("anis", StringComparison.OrdinalIgnoreCase) ||
                !prefix.Contains("getrans", StringComparison.OrdinalIgnoreCase) || !prefix.Contains("0.2.0"))
                throw new InvalidDataException("ANIS GeTrans 0.2.0 모델 정보가 없습니다.");
        }
    }

    internal static CaptionLink Inspect(TranslationMode mode, string path)
    {
        var parts = Parts(mode, path);
        var stamps = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string file = PartFile(path, i);
            var info = new FileInfo(file);
            if (!info.Exists || parts[i].Size != info.Length)
                throw new InvalidDataException(parts.Length > 1 ?
                    $"ANIS {i + 1}번째 조각이 없거나 크기가 다릅니다. 세 파일을 원래 이름으로 같은 폴더에 두세요." : Missing(mode));
            stamps[i] = info.LastWriteTimeUtc.Ticks;
        }
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[8192];
        input.ReadExactly(header);
        CheckHeader(header, mode);
        return new(path, parts[0].Name, parts.Select(part => part.Size).ToArray(), stamps);
    }

    internal bool Available(TranslationMode mode)
    {
        try
        {
            if (Sizes == null || Modified == null) return false;
            var known = Parts(mode, FileName);
            if (known.Length != Sizes.Length || Modified.Length != Sizes.Length || known[0].Name != Variant) return false;
            for (int i = 0; i < known.Length; i++)
            {
                var file = new FileInfo(PartFile(FileName, i));
                if (!file.Exists || file.Length != known[i].Size || file.Length != Sizes[i] ||
                    file.LastWriteTimeUtc.Ticks != Modified[i]) return false;
            }
            return true;
        }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    internal static async Task<CaptionLink> Verify(TranslationMode mode, string file, IProgress<double> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(file);
        var link = Inspect(mode, path);
        var parts = Parts(mode, path);
        long done = 0, total = link.Sizes.Sum();
        byte[] buffer = new byte[1024 * 1024];
        for (int i = 0; i < parts.Length; i++)
        {
            // Official checksums are available for all Tencent files and the
            // GitHub splits. The gated single-file ANIS has no public digest.
            if (parts[i].Hash == null) continue;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var input = new FileStream(PartFile(path, i), FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            int n;
            while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, n);
                done += n;
                if (done % (16 * 1024 * 1024) < n) progress.Report((double)done / total);
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(parts[i].Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{CaptionModels.Name(mode)} 파일이 공식 배포본과 일치하지 않습니다. 다시 받아 주세요.");
        }
        ct.ThrowIfCancellationRequested();
        if (!link.Available(mode)) throw new InvalidDataException(Missing(mode));
        progress.Report(1);
        return link;
    }
}

public sealed partial class Library
{
    static string LinkKey(TranslationMode mode) => mode switch
    {
        TranslationMode.Anis => "model-link:anis-0.2",
        TranslationMode.Hy7 => "model-link:hy-mt3-7b",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
    internal CaptionLink? LinkedModel(TranslationMode mode)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT doc FROM preferences WHERE k=$k";
        cmd.Parameters.AddWithValue("$k", LinkKey(mode));
        if (cmd.ExecuteScalar() is not string json) return null;
        try { return JsonSerializer.Deserialize<CaptionLink>(json); }
        catch (JsonException) { return null; }
    }
    internal void SetLinkedModel(TranslationMode mode, CaptionLink? link)
    {
        if (link == null) Run("DELETE FROM preferences WHERE k=$k", ("$k", LinkKey(mode)));
        else
        {
            if (!link.Available(mode)) throw new InvalidDataException(CaptionLink.Missing(mode));
            Run("INSERT OR REPLACE INTO preferences(k,doc) VALUES($k,$d)",
                ("$k", LinkKey(mode)), ("$d", JsonSerializer.Serialize(link)));
        }
    }
    internal string? ResolveTranslation(TranslationMode mode)
    {
        if (!CaptionModels.Linked(mode)) return null;
        if (LinkedModel(mode) is not { } link || !link.Available(mode))
            throw new InvalidDataException(CaptionLink.Missing(mode));
        return link.FileName;
    }
}
