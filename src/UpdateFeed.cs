using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using static MoaPlay.UpdatePlan;

namespace MoaPlay;

internal sealed class UpdateFeed
{
    const string Repository = "jameskim-glitch/MoaPlay";
    internal const string Site = "https://github.com/" + Repository;
    internal const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    internal static readonly Version Installed = Version.Parse(typeof(App).Assembly.GetName().Version!.ToString(3));
    static readonly HttpClient Public = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(12), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxResponseDrainSize = 0
    }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly HttpClient http;
    internal UpdateFeed(HttpClient? client = null) => http = client ?? Public;

    internal static bool AllowedHost(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        uri.IdnHost is "github.com" or "release-assets.githubusercontent.com" or
            "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    async Task<HttpResponseMessage> Get(string address, RangeHeaderValue? range, CancellationToken cancel)
    {
        var uri = new Uri(address);
        for (int hop = 0; hop < 5; hop++)
        {
            Require(hop == 0 && address == Latest || AllowedHost(uri), "GitHub의 공식 다운로드 주소를 확인할 수 없습니다.");
            using var message = new HttpRequestMessage(HttpMethod.Get, uri);
            message.Headers.UserAgent.ParseAdd("MoaPlay/" + Installed);
            message.Headers.AcceptEncoding.ParseAdd("identity");
            message.Headers.Accept.ParseAdd(address == Latest ? "application/vnd.github+json" : "*/*");
            message.Headers.Range = range;
            var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                var redirect = response.Headers.Location ?? throw new InvalidDataException();
                Require(address != Latest, "GitHub 저장소 주소가 달라져 확인을 중단했습니다.");
                uri = new Uri(uri, redirect);
            }
        }
        throw new InvalidDataException("GitHub 다운로드 주소가 너무 많이 변경되었습니다.");
    }

    async Task<byte[]> Small(string url, long limit, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await Get(url, null, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        Require(response.StatusCode == HttpStatusCode.OK && limit is > 0 and <= 1024 * 1024 &&
            !(response.Content.Headers.ContentLength > limit));
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var data = new MemoryStream();
        byte[] block = new byte[16384];
        int n;
        while ((n = await stream.ReadAsync(block, timeout.Token).ConfigureAwait(false)) > 0)
        {
            Require(n + data.Length <= limit);
            data.Write(block, 0, n);
        }
        return data.ToArray();
    }

    public async Task<UpdateRelease> Check(CancellationToken cancel)
    {
        using var doc = JsonDocument.Parse(await Small(Latest, 1024 * 1024, cancel).ConfigureAwait(false),
            new JsonDocumentOptions { MaxDepth = 24, AllowDuplicateProperties = false });
        var info = doc.RootElement;
        var tag = info.GetProperty("tag_name").GetString() ?? "";
        if (info.GetProperty("draft").ValueKind != JsonValueKind.False || info.GetProperty("prerelease").ValueKind != JsonValueKind.False ||
            tag.Length is < 6 or > 20 || tag[0] != 'v' || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != "v" + version ||
            info.GetProperty("html_url").GetString() != $"{Site}/releases/tag/{tag}")
            throw new InvalidDataException("GitHub에서 정식 버전을 확인할 수 없습니다.");
        var assets = new List<UpdateAsset>();
        foreach (var entry in info.GetProperty("assets").EnumerateArray())
        {
            string? name = entry.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name) || entry.GetProperty("state").GetString() != "uploaded" ||
                entry.GetProperty("browser_download_url").GetString() != $"{Site}/releases/download/{tag}/{name}" ||
                !entry.TryGetProperty("digest", out var field) || field.GetString() is not { } digest ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsHash(digest[7..])) continue;
            assets.Add(new(name, entry.GetProperty("size").GetInt64(), digest[7..]));
        }
        return new(version, [.. assets])
        {
            Notes = info.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String
                ? body.GetString() ?? "" : "",
            Published = info.TryGetProperty("published_at", out var date) && date.ValueKind == JsonValueKind.String &&
                date.TryGetDateTimeOffset(out var published) ? published : null
        };
    }

    public async Task<UpdatePlan> Plan(string root, UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancel)
    {
        var asset = release.Require(Manifest);
        Require(asset.Size <= IndexMax);
        var bytes = await Small(release.DownloadUrl(asset), asset.Size, cancel).ConfigureAwait(false);
        return await Compare(root, release, bytes, progress, cancel).ConfigureAwait(false);
    }

    static void CheckRange(HttpResponseMessage response, long first, long last, long size)
    {
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        var r = headers.ContentRange;
        Require(response.StatusCode == HttpStatusCode.PartialContent && r is { Unit: "bytes" } &&
            r.From == first && r.To == last && r.Length == size && headers.ContentLength == last - first + 1 &&
            headers.ContentEncoding.All(x => x == "identity"),
            "서버가 요청한 파일 구간을 보내지 않아 다운로드를 중단했습니다. 전체 ZIP은 받지 않았습니다.");
    }

    // Resume a dropped connection at the last byte written within this ZIP member.
    // Automatic redirects are disabled so each hop gets exactly the same Range.
    async Task Receive(UpdateRelease release, UpdateEntry file, string part, Action<long> report, CancellationToken cancel)
    {
        var asset = release.Archive(file.Archive);
        await using var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
        var block = new byte[131072];
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int attempt = 0; output.Position < file.CompressedSize; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            long first = file.Offset + output.Position, last = file.Offset + file.CompressedSize - 1;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            try
            {
                idle.CancelAfter(TimeSpan.FromSeconds(35));
                using var response = await Get(release.DownloadUrl(asset), new(first, last), idle.Token).ConfigureAwait(false);
                CheckRange(response, first, last, asset.Size);
                await using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                while (output.Position < file.CompressedSize)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(35));
                    var buffer = block.AsMemory(0, (int)Math.Min(block.Length, file.CompressedSize - output.Position));
                    int n = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                    if (n == 0) throw new EndOfStreamException("파일 전송이 중간에 끊겼습니다.");
                    await output.WriteAsync(buffer[..n], cancel).ConfigureAwait(false);
                    if (timer.ElapsedMilliseconds >= 100 || output.Position == file.CompressedSize)
                    {
                        timer.Restart();
                        report(output.Position);
                    }
                }
            }
            catch (Exception ex) when (attempt < 2 && !cancel.IsCancellationRequested &&
                (ex is OperationCanceledException or EndOfStreamException or HttpIOException ||
                 ex is HttpRequestException h && (h.StatusCode == null || (int)h.StatusCode >= 500)))
            {
                await Task.Delay(500 * (attempt + 1), cancel).ConfigureAwait(false);
            }
        }
    }

    // This is the stored GGUF member of the fixed v1.13.0 archive. The
    // server must honour the exact range. Verify the payload, not ZIP headers.
    internal async Task SharedTri(string folder, IProgress<long> progress, CancellationToken cancel)
    {
        var model = CaptionModels.Tri;
        var release = new UpdateRelease(new(1, 13, 0), [new("MoaPlay-1.13.0-translation.zip", 1489888842,
            "ff61e38e63aa07acc7b0377334f4d9541f5bbbabb0bfdbe27bf052786db282a7")]);
        var member = new UpdateEntry(Model, "translation", 82, model.Size, 0, model.Size, model.Sha256);
        ValidateFile(member, release);
        CheckRoot(folder);
        string target = Path.Combine(folder, model.FileName);
        CheckNode(target, false);
        Require(!File.Exists(target), "기존 모델을 먼저 확인해 주세요.");
        string part = Path.Combine(folder, $".moaplay-model-{Guid.NewGuid():N}.part");
        try
        {
            await Receive(release, member, part, progress.Report, cancel).ConfigureAwait(false);
            CheckRoot(folder);
            CheckNode(part, false, true);
            Require(await Hash(part, cancel).ConfigureAwait(false) is { } hash && Same(hash, model.Sha256),
                "기본 번역 모델의 검증에 실패했습니다.");
            cancel.ThrowIfCancellationRequested();
            CheckRoot(folder);
            CheckNode(part, false, true);
            File.Move(part, target, false);
        }
        finally
        {
            try { CheckRoot(folder); CheckNode(part, false); File.Delete(part); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
    }

    static async Task Inflate(string from, string to, long size, CancellationToken cancel)
    {
        await using var input = File.OpenRead(from);
        await using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        await using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
        var buffer = new byte[131072];
        int n;
        while ((n = await deflate.ReadAsync(buffer, cancel).ConfigureAwait(false)) != 0)
        {
            Require(output.Position + n <= size, "파일 크기가 목록과 달라 설치를 중단했습니다.");
            await output.WriteAsync(buffer.AsMemory(0, n), cancel).ConfigureAwait(false);
        }
    }

    public async Task Download(UpdateStage stage, IProgress<UpdateProgress>? progress, CancellationToken cancel)
    {
        var plan = stage.Plan;
        long done = 0, total = plan.Transfer;
        for (int i = 0; i < plan.Changes.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var file = plan.Changes[i].File;
            string target = stage.New(i);
            void Report(long received) => progress?.Report(new(file.Path, done + received, total, i + 1, plan.Changes.Length));
            Report(0);
            await Receive(plan.Release, file, stage.Part, Report, cancel).ConfigureAwait(false);
            if (file.Method == 0) File.Move(stage.Part, target);
            else
            {
                await Inflate(stage.Part, target, file.Size, cancel).ConfigureAwait(false);
                File.Delete(stage.Part);
            }
            await stage.Verify(i, cancel).ConfigureAwait(false);
            done += file.CompressedSize;
        }
    }
}
