#if AUDIT
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
namespace MoaPlay;

public static partial class UiAudit
{
    // Serve the installed reference file as the uncompressed member of the
    // archived ZIP. The audit must never contact GitHub or modify Engine.
    sealed class ArchivedTri : HttpMessageHandler
    {
        internal int Attempts;
        internal bool BadLength;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get ||
                request.RequestUri?.AbsoluteUri != UpdateFeed.Site + "/releases/download/v1.13.0/MoaPlay-1.13.0-translation.zip")
                throw new Exception("Unexpected shared model URL");
            var range = request.Headers.Range!.Ranges.Single();
            long size = CaptionModels.Tri.Size;
            long from = range.From!.Value;
            Attempts++;
            if (range.To != 81 + size || from != (Attempts == 2 && !BadLength ? 82 + 1024 : 82))
                throw new Exception("Incorrect ZIP member range");
            Stream data;
            if (!BadLength && Attempts != 1)
            {
                data = File.OpenRead(CaptionModels.Tri.Local);
                data.Position = from - 82;
            }
            else
            {
                byte[] head = new byte[1024];
                using var f = File.OpenRead(CaptionModels.Tri.Local);
                f.ReadExactly(head);
                data = new MemoryStream(head);
            }
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StreamContent(data) };
            response.Content.Headers.ContentLength = size - (from - 82);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, 81 + size, 1489888842 + (BadLength ? 1 : 0));
            return Task.FromResult(response);
        }
    }

    static async Task SharedModelCheck()
    {
        var root = Directory.CreateDirectory(Path.Combine(outdir, "분리한 모델 폴더")).FullName;
        var source = new ArchivedTri { BadLength = true };
        using var client = new HttpClient(source);
        var feed = new UpdateFeed(client);
        bool refused = false;
        try { await feed.SharedTri(root, new Progress<long>(), default); }
        catch (InvalidDataException) { refused = true; }
        Check(refused && !Directory.EnumerateFiles(root).Any(), "refuse wrong shared ZIP length and clean temporary file");
        source.Attempts = 0;
        source.BadLength = false;
        await feed.SharedTri(root, new Progress<long>(), default);
        string model = Path.Combine(root, CaptionModels.Tri.FileName);
        Check(source.Attempts == 2 && File.Exists(model) &&
            string.Equals(await UpdatePlan.Hash(model, default), CaptionModels.Tri.Sha256, StringComparison.OrdinalIgnoreCase),
            "shared Tri resumes at exact offset and verifies the entire GGUF");
        refused = false;
        try { await feed.SharedTri(root, new Progress<long>(), default); }
        catch (InvalidDataException) { refused = true; }
        Check(refused && source.Attempts == 2 && Directory.EnumerateFiles(root).Count() == 1,
            "shared install never overwrites any existing model");
        File.Delete(model);
    }
}
#endif
