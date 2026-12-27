using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace MoaPlay;

internal sealed class ModelDownload
{
    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxResponseDrainSize = 0
    }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly HttpClient http;
    internal ModelDownload(HttpClient? client = null) => http = client ?? Client;

    // Only pinned public files. No release note, preference, media, or subtitle
    // can select a remote URL. Keep redirect credentials out of diagnostics.
    internal static bool Allowed(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.IdnHost is
            "huggingface.co" or "cdn-lfs.huggingface.co" or "cdn-lfs.hf.co" or "cdn-lfs-us-1.hf.co" or
            "cdn-lfs-eu-1.hf.co" or "cas-bridge.xethub.hf.co" or "us.aws.cdn.hf.co" or "eu.aws.cdn.hf.co";

    async Task<HttpResponseMessage> Open(CaptionModel model, long offset, CancellationToken token)
    {
        Uri url = new($"https://huggingface.co/{model.Location}/{model.FileName}");
        for (int hop = 0; hop < 5; hop++)
        {
            if (!Allowed(url)) throw new InvalidDataException("허용되지 않은 다운로드 주소입니다.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd($"MoaPlay/{UpdateFeed.Installed}");
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            try
            {
                if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    var redirect = response.Headers.Location ?? throw new InvalidDataException("모델의 다운로드 주소를 확인할 수 없습니다.");
                    url = new Uri(url, redirect);
                    response.Dispose();
                    continue;
                }
                response.EnsureSuccessStatusCode();
                var headers = response.Content.Headers;
                var range = headers.ContentRange;
                bool valid = offset == 0 ? response.StatusCode == HttpStatusCode.OK :
                    response.StatusCode == HttpStatusCode.PartialContent && range is { Unit: "bytes" } &&
                    range.From == offset && range.To == model.Size - 1 && range.Length == model.Size;
                if (!valid || headers.ContentLength is long length && length != model.Size - offset ||
                    headers.ContentEncoding.Any(e => e != "identity"))
                    throw new InvalidDataException("서버가 잘못된 파일 구간을 보냈습니다. 다시 시도해 주세요.");
                return response;
            }
            catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("모델의 다운로드 주소를 확인할 수 없습니다.");
    }

    internal async Task Fetch(CaptionModel model, string folder, IProgress<long> progress, CancellationToken token)
    {
        UpdatePlan.CheckRoot(folder);
        if (Path.GetFileName(model.FileName) != model.FileName || !UpdatePlan.IsHash(model.Sha256) || model.Size <= 0)
            throw new InvalidDataException("모델 정보가 올바르지 않습니다.");
        string target = Path.Combine(folder, model.FileName);
        UpdatePlan.CheckNode(target, false);
        if (File.Exists(target))
            throw new InvalidDataException("같은 이름의 파일이 있습니다. 기존 파일을 확인해 주세요.");
        string temp = Path.Combine(folder, $".moaplay-model-{Guid.NewGuid():N}.part");
        bool created = false;
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                byte[] buffer = new byte[131072];
                long total = 0, notified = 0;
                for (int attempt = 0; total < model.Size; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                        deadline.CancelAfter(TimeSpan.FromSeconds(45));
                        using var response = await Open(model, total, deadline.Token).ConfigureAwait(false);
                        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                        while (true)
                        {
                            deadline.CancelAfter(TimeSpan.FromSeconds(45));
                            int n = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                            if (n == 0) break;
                            if (total + n > model.Size) throw new InvalidDataException("파일 크기가 올바르지 않습니다.");
                            await output.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                            digest.AppendData(buffer, 0, n);
                            total += n;
                            if (total - notified >= 2097152 || total == model.Size) progress.Report(notified = total);
                        }
                        if (total < model.Size) throw new EndOfStreamException();
                    }
                    catch (Exception e) when (attempt < 2 && total < model.Size && !token.IsCancellationRequested &&
                        e is HttpRequestException or OperationCanceledException or EndOfStreamException or HttpIOException)
                    {
                        await Task.Delay(600 * (attempt + 1), token).ConfigureAwait(false);
                    }
                }
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            if (!UpdatePlan.Same(Convert.ToHexString(digest.GetHashAndReset()), model.Sha256))
                throw new InvalidDataException("파일 검증에 실패해 모델을 설치하지 않았습니다.");
            token.ThrowIfCancellationRequested();
            UpdatePlan.CheckRoot(folder);
            UpdatePlan.CheckNode(temp, false, true);
            File.Move(temp, target, false);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { UpdatePlan.CheckRoot(folder); File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
            }
        }
    }

    internal static async Task Verify(CaptionModel model, string folder, CancellationToken token)
    {
        UpdatePlan.CheckRoot(folder);
        string file = Path.Combine(folder, model.FileName);
        UpdatePlan.CheckNode(file, false, true);
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != model.Size ||
            !UpdatePlan.Same(Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)), model.Sha256))
            throw new InvalidDataException("파일이 배포본과 다릅니다. Engine 폴더의 기존 파일은 유지했습니다.");
    }
}
