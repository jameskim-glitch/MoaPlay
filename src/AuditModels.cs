#if AUDIT
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace MoaPlay;

public static partial class UiAudit
{
    sealed class ModelServer(byte[] bytes) : HttpMessageHandler
    {
        internal string Mode = "";
        internal int Hits;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Hits++;
            var uri = request.RequestUri!;
            if (!ModelDownload.Allowed(uri) || request.Method != HttpMethod.Get ||
                request.Headers.Authorization != null || request.Headers.Referrer != null || request.Content != null)
                throw new Exception("unexpected model request");
            if (uri.Host == "huggingface.co")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(Mode == "foreign" ? "https://example.invalid/model" : "https://us.aws.cdn.hf.co/fixture");
                return Task.FromResult(redirect);
            }
            var response = new HttpResponseMessage();
            if (Mode == "resume" && request.Headers.Range?.Ranges.Single().From is long offset)
            {
                response.StatusCode = HttpStatusCode.PartialContent;
                response.Content = new ByteArrayContent(bytes[(int)offset..]);
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.LongLength - 1, bytes.LongLength);
            }
            else
            {
                response.Content = new ByteArrayContent(Mode switch
                {
                    "long" => [.. bytes, 1],
                    "corrupt" => new byte[bytes.Length],
                    "resume" => bytes[..5],
                    _ => bytes
                });
                if (Mode == "resume") response.Content.Headers.ContentLength = bytes.Length;
            }
            return Task.FromResult(response);
        }
    }

    static async Task ModelChecks()
    {
        var dir = Directory.CreateDirectory(Path.Combine(outdir, "download-test")).FullName;
        var data = "MoaPlay model fixture"u8.ToArray();
        var model = new CaptionModel("QA", "", "voice.bin", data.Length, Convert.ToHexString(SHA256.HashData(data)), "fixture/resolve/id");
        var target = Path.Combine(dir, model.FileName);
        var server = new ModelServer(data);
        using var client = new HttpClient(server);
        var dl = new ModelDownload(client);
        var progress = new Progress<long>();
        var token = CancellationToken.None;
        Check(new[] { "http://huggingface.co/x", "https://x.huggingface.co/", "https://x@huggingface.co/file",
            "https://huggingface.co.attacker.invalid/x", "https://huggingface.co:77/", "file:///C:/x" }
            .All(x => !ModelDownload.Allowed(new Uri(x))), "fixed HTTPS model origins");
        Check(new[] { CaptionModels.Large, CaptionModels.Hy, CaptionModels.Tri }.All(m => m.Location.Split('/')[^1].Length == 40 &&
            UpdatePlan.IsHash(m.Sha256) && Path.GetFileName(m.FileName) == m.FileName), "pinned model revisions and hashes");
        foreach (string mode in new[] { "foreign", "long", "corrupt", "cancel" })
        {
            server.Mode = mode;
            try
            {
                await dl.Fetch(model, dir, progress, new CancellationToken(mode == "cancel"));
                Check(false, "unsafe download succeeded");
            }
            catch (Exception e) when (e is InvalidDataException or OperationCanceledException)
            {
                Check(!Directory.EnumerateFileSystemEntries(dir).Any(), "no partial model after " + mode);
            }
        }
        server.Mode = "resume";
        int before = server.Hits;
        await dl.Fetch(model, dir, progress, token);
        await ModelDownload.Verify(model, dir, token);
        Check(server.Hits == before + 4 && File.ReadAllBytes(target).SequenceEqual(data), "resume from last byte and verify");
        File.WriteAllText(target, "retain existing file");
        try { await dl.Fetch(model, dir, progress, token); Check(false, "overwrote existing file"); }
        catch (InvalidDataException) { Check(File.ReadAllText(target) == "retain existing file", "preserve existing models"); }
        try { await ModelDownload.Verify(model, dir, token); Check(false, "accepted modified file"); }
        catch (InvalidDataException) { Check(true, "existing model integrity check"); }
    }

    // Explicit online smoke check. Never runs in the offline suite or in a public build.
    public static async void ModelRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(1); return; }
        int code = 1;
        try
        {
            Paths.Init();
            string target = Directory.CreateDirectory(Path.Combine(outdir, "모델 확인 " + Guid.NewGuid().ToString("N"))).FullName;
            var download = new ModelDownload();
            using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(40));
            foreach (var m in new[] { CaptionModels.Large, CaptionModels.Hy, CaptionModels.Tri })
            {
                Log("Testing " + m.Name);
                long last = 0;
                await download.Fetch(m, target, new Progress<long>(n =>
                {
                    if (n - last >= 256000000) Log($"{m.Name} {last = n}/{m.Size}");
                }), stop.Token);
                await ModelDownload.Verify(m, target, stop.Token);
                Check(new FileInfo(Path.Combine(target, m.FileName)).Length == m.Size, "verified " + m.Name);
            }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex.GetType().Name + " " + (ex is InvalidDataException ? ex.Message : "")); }
        finally { app.Shutdown(code); }
    }
}
#endif
