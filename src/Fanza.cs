using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoaPlay;

internal interface IProductSource
{
    Task<WorkInfo> Fetch(ProductNumber number, CancellationToken token, bool portraits = true, bool genres = true);
    Task<Dictionary<string, GenreTag[]>> FetchGenreSet(IReadOnlyList<string> ids, CancellationToken token);
}
internal sealed class LookupProblem(string message, bool stop = false) : Exception(message)
{
    public bool Stop { get; } = stop;
    public WorkInfo[] Choices { get; init; } = [];
}
internal sealed partial class Fanza : IProductSource, IProfileSource, IFilmSource
{
    const string Endpoint = "https://api.video.dmm.co.jp/graphql";
    static readonly HttpClient Shared = MakeClient();
    readonly HttpClient http;
    readonly SemaphoreSlim throttle = new(1, 1);
    long previous;
    public Fanza(HttpClient? client = null)
    {
        http = client ?? Shared;
    }
    static HttpClient MakeClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 2
        };
        return new(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }
    async Task Pace(CancellationToken ct)
    {
        await throttle.WaitAsync(ct);
        try
        {
            long wait = 700 - (Environment.TickCount64 - previous);
            if (wait > 0)
                await Task.Delay((int)wait, ct);
            previous = Environment.TickCount64;
        }
        finally { throttle.Release(); }
    }
    async Task<byte[]> Request(Uri url, byte[]? payload, int max, CancellationToken cancel, bool exactImage = false)
    {
        if (payload != null)
            await Pace(cancel);
        for (int hop = 0; hop <= 2; hop++)
        {
            if (payload == null && !Artwork.Allowed(url))
                throw new InvalidDataException("공식 이미지 주소가 아닙니다.");
            using var request = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, url);
            request.Headers.UserAgent.ParseAdd("MoaPlay/" + UpdateFeed.Installed);
            request.Headers.AcceptLanguage.ParseAdd("ja-JP, ja;q=0.9");
            request.Headers.Accept.ParseAdd(payload == null ? "image/jpeg, image/png" : "application/json");
            if (payload != null)
                request.Content = new ByteArrayContent(payload) { Headers = { ContentType = new("application/json") } };
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timer.CancelAfter(TimeSpan.FromSeconds(payload == null ? 16 : 13));
            var ct = timer.Token;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status >= 300 && status < 400 && payload == null && response.Headers.Location is { } redirect)
            {
                if (exactImage)
                    throw new InvalidDataException("다른 이미지로 연결되어 표지를 건너뛰었습니다.");
                url = new Uri(url, redirect);
                continue;
            }
            if (status == 429)
                throw new LookupProblem("조회 요청이 많아 서버에서 잠시 제한했습니다. 나중에 다시 시도하세요.", true);
            if (status is 401 or 403 or 451 || status >= 300 && status < 400)
                throw new LookupProblem("FANZA에 접근할 수 없습니다. 접속 지역과 이용 조건을 확인하세요.", true);
            if (status is 400 or 422 && payload != null)
                throw new FormatException("작품 정보 요청 형식이 변경되었습니다.");
            if (status >= 500)
                throw new LookupProblem("FANZA 서버가 응답하지 않습니다. 잠시 후 다시 시도하세요.", true);
            if (!response.IsSuccessStatusCode)
                throw new LookupProblem($"서버 응답 오류 (HTTP {status})");
            if (response.Content.Headers.ContentLength > max)
                throw new InvalidDataException("받은 파일이 너무 큽니다.");
            using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var memory = new MemoryStream();
            byte[] b = new byte[64 * 1024];
            int n;
            while ((n = await input.ReadAsync(b.AsMemory(), ct).ConfigureAwait(false)) != 0)
            {
                if (memory.Length + n > max)
                    throw new InvalidDataException("받은 파일이 너무 큽니다.");
                memory.Write(b, 0, n);
            }
            return memory.ToArray();
        }
        throw new InvalidDataException("표지 주소가 반복해서 변경되었습니다.");
    }
    static string Text(JsonElement obj, string name, int max = 200) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number ?
            Clean(value.ToString(), max) : "";
    static JsonElement Field(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) ? v : default;
    internal static string Clean(string s, int max = 8000, bool plot = false)
    {
        if (string.IsNullOrWhiteSpace(s))
            return "";
        s = WebUtility.HtmlDecode(s[..Math.Min(s.Length, 30000)]);
        s = Regex.Replace(s, @"(?i)<(?:br\b[^>]{0,100}|/p|/div|/li)\s*>", "\n");
        s = Regex.Replace(s, @"</?[a-zA-Z][^<>]{0,768}>", " ");
        s = Regex.Replace(s, @"[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f\u200b-\u200f\u202a-\u202e\u2066-\u2069\ufeff]", "");
        var lines = s.ReplaceLineEndings("\n").Split('\n').Select(line => Regex.Replace(line, @"\s+", " ").Trim()).Where(line => line.Length > 0);
        if (plot)
            lines = lines.Where(l => !Regex.IsMatch(l, @"^(?:https?://|【?(?:期間限定セール|[0-9％%]+OFF|お得なセット|購入特典|キャンペーン情報|プレゼントキャンペーン|特典映像付き)|※(?:配信|こちらの商品は|本商品は|この作品は|販売|商品説明|サンプル|ダウンロード))", RegexOptions.IgnoreCase));
        var result = string.Join(plot ? "\n" : " ", lines).Trim();
        if (result.Length <= max)
            return result;
        return result[..(char.IsHighSurrogate(result[max - 1]) ? max - 1 : max)];
    }
    static GenreTag[] ReadGenres(JsonElement item)
    {
        var field = Field(item, "genres");
        if (field.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<GenreTag>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in field.EnumerateArray().Take(256))
        {
            if (Field(source, "name").ValueKind != JsonValueKind.String)
                continue;
            var genre = GenreTerms.FromSource(Text(source, "id", 40), Text(source, "name", 110));
            if (genre != null && seen.Add(genre.Key))
                result.Add(genre);
        }
        return result.ToArray();
    }
    // A backfill queries only the identifier already linked to this film.
    // Never download a poster, portrait or plot to repair a missing tag.
    public async Task<Dictionary<string, GenreTag[]>> FetchGenreSet(IReadOnlyList<string> ids, CancellationToken token)
    {
        if (ids.Count is < 1 or > 5 || ids.Any(id => !ProductIds.ValidId(id)))
            throw new LookupProblem("작품의 상품 번호를 확인하세요.");
        var variables = new Dictionary<string, string>();
        var fields = new List<string>();
        for (int i = 0; i < ids.Count; i++)
        {
            variables["v" + i] = ids[i];
            fields.Add($"p{i}: ppvContent(id:$v{i}) {{ id genres {{ id name }} }}");
        }
        string query = "query Product(" + string.Join(", ", variables.Keys.Select(k => "$" + k + ": ID!")) + ") { " + string.Join(" ", fields) + " }";
        try
        {
            using var doc = await Query(query, variables, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var data = Field(doc.RootElement, "data");
            if (data.ValueKind != JsonValueKind.Object)
                throw new LookupProblem("FANZA에서 장르를 읽지 못했습니다. 잠시 후 다시 조회하세요.", true);
            var result = new Dictionary<string, GenreTag[]>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ids.Count; i++)
            {
                var item = Field(data, "p" + i);
                if (!string.Equals(Text(item, "id", 40), ids[i], StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Field(item, "genres").ValueKind != JsonValueKind.Array)
                    continue;
                result[ids[i]] = ReadGenres(item);
            }
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new LookupProblem("장르 조회 시간이 초과됐습니다. 잠시 후 다시 시도하세요.", true); }
        catch (HttpRequestException) { throw new LookupProblem("FANZA에 연결할 수 없습니다. 인터넷 연결을 확인하세요.", true); }
        catch (Exception e) when (e is JsonException or FormatException) { throw new LookupProblem("장르 정보의 응답 형식이 변경되었습니다.", true); }
    }
    static (WorkInfo Info, string Image) Parse(JsonElement source, ProductNumber code)
    {
        var id = Text(source, "id", 40).ToLowerInvariant();
        if (!ProductIds.Matches(code, id))
            throw new LookupProblem("요청한 품번과 일치하는 상품이 없습니다.");
        var people = Field(source, "actresses");
        var credits = new List<Credit>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (people.ValueKind == JsonValueKind.Array)
            foreach (var a in people.EnumerateArray().Take(500))
            {
                var name = Text(a, "name", 140);
                var ident = Text(a, "id", 36);
                if (name is "" or "-" or "----" or "－" or "未公開" || !unique.Add(ident != "" ? ident : name))
                    continue;
                var person = ReadCredit(a, ident, name);
                credits.Add(person);
            }
        string date = Text(source, "deliveryStartDate", 36);
        if (date == "")
            date = Text(source, "deliveryStartAt", 36);
        string published = Regex.Match(date, @"^\d{4}-\d{2}-\d{2}").Value;
        string description = Field(source, "description").ValueKind == JsonValueKind.String ? Clean(Field(source, "description").GetString() ?? "", 12000, true) : "";
        var item = new WorkInfo
        {
            ProductId = id,
            SourceCode = ProductIds.ArchiveCode(code, id),
            TitleJa = Text(source, "title", 500),
            PlotJa = description,
            Maker = Text(Field(source, "maker"), "name"),
            Released = published,
            Genres = ReadGenres(source),
            Cast = credits.ToArray()
        };
        if (item.TitleJa.Length == 0 && item.Cast.Length == 0 && item.PlotJa.Length == 0)
            throw new LookupProblem("이 상품에는 공개된 작품 정보가 없습니다.");
        item.Validate();
        return (item, Text(Field(source, "packageImage"), "largeUrl", 1500));
    }
    async Task<JsonDocument> Query(string query, object variables, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            operationName = "Product",
            query,
            variables
        });
        var bytes = await Request(new Uri(Endpoint), payload, 2_500_000, ct).ConfigureAwait(false);
        return JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 30 });
    }
    async Task<(WorkInfo Info, string Image)?> Exact(ProductNumber code, string[] ids, bool extra, bool genres, bool profile, CancellationToken ct)
    {
        var variables = new Dictionary<string, string>();
        var selections = new List<string>();
        for (int i = 0; i < ids.Length; i++)
        {
            variables.Add("v" + i, ids[i]);
            string cast = profile ? FullCredit : extra ? BriefCredit : "id name";
            string labels = genres ? "genres { id name }" : "";
            selections.Add($"p{i}: ppvContent(id:$v{i}) {{ id title description deliveryStartDate {labels} maker {{ name }} actresses {{ {cast} }} packageImage {{ largeUrl }} }}");
        }
        string q = "query Product(" + string.Join(", ", variables.Keys.Select(k => "$" + k + ": ID!")) + ") { " + string.Join(" ", selections) + " }";
        using var doc = await Query(q, variables, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        var data = Field(root, "data");
        var results = new List<(WorkInfo Info, string Image)>();
        for (int i = 0; i < ids.Length; i++)
        {
            var item = Field(data, "p" + i);
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            string actual = Text(item, "id", 40);
            if (!string.Equals(actual, ids[i], StringComparison.OrdinalIgnoreCase) || !ProductIds.Matches(code, actual))
                continue;
            results.Add(Parse(item, code));
        }
        if (results.Count > 0)
        {
            // Never silently choose one title when two store identifiers map to unrelated works.
            if (results.Select(r => r.Info.ProductId).Distinct().Count() > 1)
                throw ChoiceRequired(results.Select(r => r.Info));
            return results[0];
        }
        if (Field(root, "errors").ValueKind == JsonValueKind.Array && Field(root, "errors").GetArrayLength() > 0)
        {
            if (extra || genres)
                throw new FormatException();
            if (data.ValueKind != JsonValueKind.Object)
                throw new LookupProblem("서버에서 작품 정보를 제공하지 못했습니다. 잠시 후 다시 조회하세요.", true);
        }
        return null;
    }
    static LookupProblem ChoiceRequired(IEnumerable<WorkInfo> rows) =>
        new("품번에 해당하는 상품이 여러 개입니다. 작품 정보에서 연결할 상품을 선택하세요.")
        {
            Choices = rows.DistinctBy(row => row.ProductId).Take(10).ToArray()
        };

    // The search index can still include items that the detail resolver omits.
    // Do not trust the result order, title similarity, or a partial numeric match.
    internal async Task<(WorkInfo Info, string Image)?> Search(ProductNumber code, CancellationToken ct)
    {
        const string query = """
            query Product($word: String!) {
              legacySearchPPV(limit: 10, offset: 0, sort: SALES_RANK_SCORE, floor: AV, queryWord: $word) {
                result { contents { id title description deliveryStartAt maker { name } actresses { id name } packageImage { largeUrl } } }
              }
            }
            """;
        using var doc = await Query(query, new
        {
            word = code.Candidates[0]
        }, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        var entries = Field(Field(Field(Field(root, "data"), "legacySearchPPV"), "result"), "contents");
        if (entries.ValueKind != JsonValueKind.Array)
        {
            if (Field(root, "errors").ValueKind == JsonValueKind.Array)
                throw new LookupProblem("보조 검색에서 응답을 받지 못했습니다. 잠시 후 다시 조회하세요.", true);
            return null;
        }
        var items = entries.EnumerateArray().Where(i => ProductIds.Matches(code, Text(i, "id", 40))).ToList();
        if (items.Count == 0)
            return null;
        // A literal match outranks a revision. Never pick the first from multiple revisions.
        var originals = items.Where(i => code.Candidates.Contains(Text(i, "id", 40), StringComparer.OrdinalIgnoreCase)).ToList();
        if (originals.Count > 0)
            items = originals;
        if (items.Select(i => Text(i, "id", 40)).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            throw ChoiceRequired(items.Select(i => Parse(i, code).Info));
        if (items.Select(i => Times.Normal(Text(i, "title", 500))).Distinct().Count() > 1)
            throw new LookupProblem("상품 번호가 같지만 작품 제목이 다릅니다. 상품 링크를 확인하세요.");
        return Parse(items[0], code);
    }
    async Task<(WorkInfo Info, string Image)?> Details(ProductNumber code, string[] ids, bool genres, CancellationToken ct)
    {
        if (ids.Length == 0)
            return null;
        // The fallback variations are for changes to optional fields, never for access failures.
        (bool castInfo, bool withGenres, bool profile)[] options = genres
            ? [(true, true, true), (true, true, false), (true, false, true), (true, false, false), (false, true, false), (false, false, false)]
            : [(true, false, true), (true, false, false), (false, false, false)];
        foreach (var (extra, labels, profile) in options)
        {
            try
            {
                var result = await Exact(code, ids, extra, labels, profile, ct).ConfigureAwait(false);
                if (result != null)
                    return result;
                break;
            }
            catch (FormatException) when (extra || labels) { }
        }
        return null;
    }
    async Task<(WorkInfo Info, string Image)?> Find(ProductNumber code, bool genres, CancellationToken ct)
    {
        var ids = code.Candidates;
        if (ids.Length == 0) return null;
        var exact = await Details(code, ids, genres, ct).ConfigureAwait(false);
        if (exact != null) return exact;
        var secondary = await Search(code, ct).ConfigureAwait(false);
        if (secondary == null) return null;
        var storeId = secondary.Value.Info.ProductId;
        if (!ids.Contains(storeId, StringComparer.OrdinalIgnoreCase))
        {
            // The index has fewer fields. Resolve just the verified revision for credits, synopsis and genres.
            var full = await Details(code, [storeId], genres, ct).ConfigureAwait(false);
            if (full != null)
                return (full.Value.Info.FillFrom(secondary.Value.Info), full.Value.Image != "" ? full.Value.Image : secondary.Value.Image);
        }
        if (!genres) return secondary;
        try
        {
            var entry = secondary.Value;
            var records = await FetchGenreSet([entry.Info.ProductId], ct).ConfigureAwait(false);
            return (entry.Info with
            {
                Genres = records.GetValueOrDefault(entry.Info.ProductId) ?? []
            }, entry.Image);
        }
        catch (LookupProblem e) when (!e.Stop) { return secondary; }

    }
    static IEnumerable<Uri> Images(string fromStore, string id)
    {
        if (fromStore.StartsWith("//"))
            fromStore = "https:" + fromStore;
        if (Uri.TryCreate(fromStore, UriKind.Absolute, out var direct) && Artwork.Allowed(direct))
            yield return direct;
        yield return new Uri($"https://pics.dmm.co.jp/digital/video/{id}/{id}pl.jpg");
        yield return new Uri($"https://pics.dmm.co.jp/mono/movie/adult/{id}/{id}pl.jpg");
    }
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> photos = new(StringComparer.Ordinal);
    readonly SemaphoreSlim portraitsGate = new(1, 1);
    long lastPhoto;
    async Task<Credit[]> AddPhotos(Credit[] actors, CancellationToken token, bool reload = false)
    {
        await portraitsGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var result = actors.ToArray();
            int consecutive = 0;
            for (int i = 0; i < result.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var person = result[i];
                string text = person.PhotoUrl.StartsWith("//") ? "https:" + person.PhotoUrl : person.PhotoUrl;
                if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || !Artwork.Allowed(url))
                    continue;
                if (!reload && photos.TryGetValue(text, out var existing) && File.Exists(Artwork.PathFor(existing)))
                {
                    result[i] = person with
                    {
                        PhotoKey = existing
                    };
                    continue;
                }
                if (consecutive >= 3)
                    break;
                long sleep = 170 - (Environment.TickCount64 - lastPhoto);
                if (sleep > 0)
                    await Task.Delay((int)sleep, token).ConfigureAwait(false);
                lastPhoto = Environment.TickCount64;
                try
                {
                    var bytes = await Request(url, null, 4 * 1024 * 1024, token).ConfigureAwait(false);
                    string key = await Task.Run(() => Artwork.Save(bytes, avatar: true), token).ConfigureAwait(false);
                    result[i] = person with
                    {
                        PhotoKey = key
                    };
                    photos[text] = key;
                    consecutive = 0;
                }
                catch (LookupProblem ex) when (ex.Stop) { break; }
                catch (Exception) when (!token.IsCancellationRequested) { consecutive++; }
            }
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally { portraitsGate.Release(); }
    }
    public async Task<WorkInfo> Fetch(ProductNumber code, CancellationToken cancel, bool portraits = true, bool genres = true)
    {
        try
        {
            var match = await Find(code, genres, cancel).ConfigureAwait(false);
            if (match == null)
                return await RecoverJacket(code, cancel).ConfigureAwait(false);
            var (info, source) = match.Value;
            if (!genres)
                info = info with
                {
                    Genres = []
                };
            foreach (var url in Images(source, info.ProductId).Distinct())
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    var bytes = await Request(url, null, Artwork.MaxBytes, cancel).ConfigureAwait(false);
                    cancel.ThrowIfCancellationRequested();
                    var key = await Task.Run(() => Artwork.Save(bytes), cancel).ConfigureAwait(false);
                    info = info with
                    {
                        ImageKey = key
                    };
                    break;
                }
                catch (LookupProblem e) when (e.Stop) { break; }
                catch (Exception ex) when (!cancel.IsCancellationRequested && ex is (IOException or HttpRequestException or InvalidDataException or LookupProblem or ArgumentException or NotSupportedException or FormatException or OperationCanceledException or System.Runtime.InteropServices.COMException)) { }
            }
            cancel.ThrowIfCancellationRequested();
            if (portraits && info.Cast.Length != 0)
                info = info with
                {
                    Cast = await AddPhotos(info.Cast, cancel).ConfigureAwait(false)
                };
            return info;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new LookupProblem("서버 응답 시간이 초과됐습니다. 나중에 다시 시도하세요.", true); }
        catch (HttpRequestException) { throw new LookupProblem("FANZA에 연결할 수 없습니다. 인터넷 연결을 확인하세요.", true); }
        catch (JsonException) { throw new LookupProblem("서버가 작품 정보 대신 다른 페이지를 반환했습니다.", true); }
        catch (FormatException) { throw new LookupProblem("작품 정보 요청 형식이 변경되었습니다.", true); }
    }
}
