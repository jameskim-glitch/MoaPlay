#if AUDIT
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoaPlay;

// Deterministic offline release. The byte ranges include padding to make sure
// the client does not accidentally treat a complete ZIP as a single file.
internal sealed class AuditUpdateServer : HttpMessageHandler
{
    public Version Version = new(UpdateFeed.Installed.Major, UpdateFeed.Installed.Minor, UpdateFeed.Installed.Build + 1);
    public readonly List<UpdateEntry> Entries = [];
    public readonly List<(long Start, long End)> Ranges = [];
    readonly Dictionary<string, MemoryStream> streams = new() { ["app"] = new(), ["translation"] = new() };
    public bool Draft, Preview, WrongDigest, FailHost, Full, Truncate, BadRange, Corrupt, Offline, OmitManifest, BadLink;
    public int Requests;
    public string? OverrideTag;
    public string? Body = "## 변경 내역\n- **자막** 표시 개선\n- [재생 목록](https://example.invalid/) 정렬 개선\n## 설치\n- 앱에서 업데이트하세요.";
    public byte[] Index => JsonSerializer.SerializeToUtf8Bytes(
        new UpdateIndex(1, "MoaPlay", "win-x64", Version.ToString(), [.. Entries]), UpdatePlan.Json);
    public static string Digest(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
    public byte[] Pack(string path, string value, bool deflate = false)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var kind = path == UpdatePlan.Model ? "translation" : "app";
        var zip = streams[kind];
        zip.Write(new byte[64]);
        long start = zip.Length;
        if (!deflate) zip.Write(bytes);
        else
        {
            using var packed = new DeflateStream(zip, CompressionLevel.Fastest, true);
            packed.Write(bytes);
        }
        Entries.Add(new(path, kind, start, zip.Length - start, deflate ? 8 : 0, bytes.Length, Digest(bytes)));
        zip.Write(new byte[22]);
        return bytes;
    }
    public UpdateRelease Release()
    {
        var list = new List<UpdateAsset>();
        if (!OmitManifest) list.Add(new(UpdatePlan.Manifest, Index.Length, WrongDigest ? new string('F', 64) : Digest(Index)));
        foreach (var (name, data) in streams)
        {
            string file = name == "app" ? $"MoaPlay-{Version}-win-x64-app.zip" : $"MoaPlay-{Version}-translation.zip";
            if (data.Length > 0) list.Add(new(file, data.Length, Digest(data.ToArray())));
        }
        return new(Version, [.. list]);
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        token.ThrowIfCancellationRequested();
        if (Offline) throw new HttpRequestException("offline");
        if (request.Method != HttpMethod.Get || request.RequestUri == null || request.Headers.Authorization != null ||
            request.Headers.Referrer != null || request.Content != null) throw new Exception("Unexpected data in update request");
        var release = Release();
        var uri = request.RequestUri;
        var response = new HttpResponseMessage();
        if (uri.AbsoluteUri == UpdateFeed.Latest)
        {
            response.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new
            {
                tag_name = OverrideTag ?? "v" + Version, draft = Draft, prerelease = Preview, html_url = release.Url,
                body = Body, published_at = "2026-12-16T02:00:00Z",
                assets = release.Assets.Select(asset => new
                {
                    state = "uploaded", name = asset.Name, size = asset.Size, digest = "sha256:" + asset.Sha256,
                    browser_download_url = BadLink ? "https://example.invalid/other" : release.DownloadUrl(asset)
                })
            }));
        }
        else if (uri.Host == "github.com")
        {
            if (release.Assets.All(a => release.DownloadUrl(a) != uri.AbsoluteUri)) throw new Exception("unexpected URL");
            response.StatusCode = HttpStatusCode.Found;
            string host = FailHost ? "example.invalid" : "release-assets.githubusercontent.com";
            response.Headers.Location = new Uri($"https://{host}/{uri.Segments.Last()}");
        }
        else if (uri.Host != "release-assets.githubusercontent.com") throw new Exception("foreign request");
        else if (uri.Segments.Last() == UpdatePlan.Manifest) response.Content = new ByteArrayContent(Index);
        else
        {
            var data = streams[uri.Segments.Last().Contains("translation") ? "translation" : "app"].ToArray();
            var range = request.Headers.Range!.Ranges.Single();
            int from = (int)range.From!.Value, to = (int)range.To!.Value;
            Ranges.Add((from, to));
            response.StatusCode = Full ? HttpStatusCode.OK : HttpStatusCode.PartialContent;
            var slice = data[from..(to + 1)];
            if (Corrupt) slice[0] ^= 0x80;
            if (Truncate && Ranges.Count == 1) slice = slice[..(slice.Length / 2)];
            response.Content = new ByteArrayContent(slice);
            response.Content.Headers.ContentLength = to - from + 1;
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, data.Length + (BadRange ? 1 : 0));
        }
        return Task.FromResult(response);
    }
}
#endif
