#if AUDIT
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;

namespace MoaPlay;

public static partial class UiAudit
{
    sealed class MockHttp(byte[] artwork, byte[] portrait) : HttpMessageHandler
    {
        public int Count;
        public int Photos;
        public int ImageRequests;
        public string LastImage = "";
        public int LabelOnly;
        public string Kind = "ok";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken token)
        {
            if (r.Method == HttpMethod.Get)
            {
                ImageRequests++;
                if (r.RequestUri!.AbsolutePath.Contains("/actjpgs/"))
                    Photos++;
                if (!Artwork.Allowed(r.RequestUri!))
                    throw new Exception("non DMM image request");
                LastImage = r.RequestUri.AbsolutePath;
                if (Kind == "dvd" && LastImage.StartsWith("/digital/"))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (Kind == "jacket_redirect")
                    return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://pics.dmm.co.jp/digital/video/moa00178/moa00178pl.jpg") } };
                if (Kind == "bad_redirect")
                    return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://example.invalid/test.jpg") } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri.AbsolutePath.Contains("/actjpgs/") ? portrait : artwork) };
            }
            if (r.RequestUri?.AbsoluteUri != "https://api.video.dmm.co.jp/graphql" || r.Headers.Contains("Cookie") || r.Headers.Authorization != null)
                throw new Exception("unexpected outbound");
            var body = await r.Content!.ReadAsStringAsync(token);
            if (body.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase) || body.Contains(".mp4") || body.Contains("Users"))
                throw new Exception("private text in request");
            using var parsed = JsonDocument.Parse(body);
            string document = parsed.RootElement.GetProperty("query").GetString()!;
            bool genres = document.Contains("genres"), labelOnly = genres && !document.Contains("title");
            if (labelOnly)
                LabelOnly++;
            if (Kind == "old_schema" && genres)
                return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity);
            var values = parsed.RootElement.GetProperty("variables");
            bool fallback = values.TryGetProperty("word", out var query);
            string cid = (fallback ? query : values.GetProperty("v0")).GetString()!;
            if (!ProductIds.ValidId(cid))
                throw new Exception("invalid ID");
            Interlocked.Increment(ref Count);
            await Task.Delay(55, token);
            if (Kind == "limit")
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            bool revision = Kind is "revision" or "several" or "original";
            if (Kind is "missing" or "dvd" or "jacket_redirect" || Kind == "fallback" && !fallback ||
                revision && !fallback && !labelOnly && !cid.EndsWith("re01") && !cid.EndsWith("re02"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":{\"p0\":null}}") };
            if (revision && fallback)
                cid += "re01";
            if (Kind == "wrong")
                cid = "none00510";
            var info = new
            {
                id = cid,
                genres = !genres || Kind == "no_genres" ? Array.Empty<object>() : new object[]{
                    new{id="2000",name="旅行"},new{id="4114",name="ドラマ"},new{id="2689",name="青春"},
                    new{id="1120",name="風景"},new{id="9912",name="鉄道"},new{id="79015",name="４Ｋ"},
                    new{id="2000",name="旅行"},new{id="9913",name="旅"},new{id="5555",name="---"},new{id="5556",name=""}
                },
                title = "海へ向かう列車",
                description = "【期間限定セール】<br>海辺の町を走る列車。<br/>二人は次の駅で降ります。",
                deliveryStartDate = "2026-08-02T05:30:00+09:00",
                maker = new
                {
                    name = "모아 스튜디오"
                },
                actresses = new object[] { new { id = "301", name = "森はな", nameRuby = "もりはな", imageUrl = Kind == "photo" ? "https://pics.dmm.co.jp/mono/actjpgs/mori_hana.jpg" : "" }, new { id = "302", name = "青井なな", nameRuby = "あおいなな", imageUrl = "" } },
                packageImage = new
                {
                    largeUrl = "https://pics.dmm.co.jp/digital/video/" + cid + "/" + cid + "pl.jpg"
                }
            };
            if (labelOnly && values.EnumerateObject().Count() > 1)
            {
                var data = new Dictionary<string, object>();
                int ix = 0;
                foreach (var pair in values.EnumerateObject())
                {
                    var key = pair.Value.GetString()!;
                    var idAt = ix == 1 && Kind == "mixed" ? "other00999" : key;
                    data["p" + ix] = new
                    {
                        id = idAt,
                        genres = new[] { new { id = (1000 + ix).ToString(), name = ix == 0 ? "旅行" : "音楽" } }
                    };
                    ix++;
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data })) };
            }
            var unrelated = new
            {
                id = "moa00178",
                title = "関係ない作品"
            };
            object[] list = Kind switch
            {
                "several" => [unrelated, info, new { id = cid[..^2] + "02", title = "다른 판본" }],
                "original" => [unrelated, info, new { id = ProductIds.BaseRelease(cid), title = "기본판" }],
                _ => [unrelated, info]
            };
            var result = fallback ? JsonSerializer.Serialize(new
            {
                data = new
                {
                    legacySearchPPV = new
                    {
                        result = new
                        {
                            contents = list
                        }
                    }
                }
            }) : JsonSerializer.Serialize(new
            {
                data = new
                {
                    p0 = info
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result) };
        }
    }
    static void RuleTests()
    {
        string expected = Path.Combine(baseline, "qa", "expected.json");
        if (File.Exists(expected))
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(expected))!;
            var errors = values.Where(pair => ProductIds.Input(pair.Key)?.Candidates.SequenceEqual(pair.Value) != true).ToList();
            Check(errors.Count == 0, $"legacy ids checked {values.Count}, failures {errors.Count} {string.Join(" ", errors.Take(15).Select(x => x.Key))}");
        }
        Check(ProductIds.Input("ＡＤＮ－４１４")?.Candidates[0] == "adn00414" && ProductIds.Input("start-001")?.Candidates[0] == "1start00001", "FANZA identifiers");
        Check(ProductIds.Input("https://video.dmm.co.jp/av/content/?id=adn00414")?.Candidates.Single() == "adn00414" &&
            ProductIds.Input("https://www.dmm.co.jp/digital/videoa/-/detail/=/cid=adn00414/")?.Candidates.Single() == "adn00414", "product links");
        Check(ProductIds.Input("https://www.dmm.co.jp.evil.invalid/?id=adn00414") == null && ProductIds.Input("https://www.dmm.co.jp@evil.invalid/?id=adn00414") == null, "URL host checks");
        foreach (string input in new[] { "[4K] SONE-458-C 1080p", "prefix_SONE-458_part1", "SONE458_1080p", "SONE_458", "sone 458", "sone00458", "SONE–458.HEVC" })
            Check(ProductIds.Scan(input).Number?.Candidates.Contains("sone00458") == true, "code " + input);
        Check(ProductIds.Scan("ADN-414 SONE-458").Ambiguous, "multiple codes blocked");
        foreach (string input in new[] { "IMG_20251210", "holiday 2025", "family day 2024", "X264 1080p", "FC2-PPV-1234567", "VID_20250520_2210", "part01 HEVC-265 HDR10", "여름 휴가" })
            Check(ProductIds.Scan(input).Number?.Auto != true, "skip " + input);
        var alias = NamesJP.Convert("123", "森はな（森なつ）", "もりはな（もりなつ）");
        Check(alias.Display == "모리 하나" && alias.OtherNames.Contains("Mori Hana") && alias.OtherNames.Contains("모리 나츠"), "Hangul, romanization, former names");
        Check(NamesJP.Convert("111", "未知", "").Display == "未知", "no fabricated pronunciation");
        Check(Fanza.Clean("【期間限定セール】<br>海辺の町を走る列車。<br/>旅の始まり。", 100, true) == "海辺の町を走る列車。\n旅の始まり。", "description cleanup");
    }
    static async Task NetworkTests(Fanza remote, MockHttp h)
    {
        var n = ProductIds.Input("MOA-017")!;
        foreach (string scenario in new[] { "missing", "limit", "wrong" })
        {
            h.Kind = scenario;
            try
            {
                await remote.Fetch(n, default);
                throw new Exception("missing rejection " + scenario);
            }
            catch (LookupProblem e) { Check(e.Stop == (scenario == "limit"), scenario + " protected"); }
        }
        h.Kind = "bad_redirect";
        var noPic = await remote.Fetch(n, default);
        Check(noPic.ImageKey == "" && noPic.Cast.Length == 2, "untrusted redirect blocked, metadata still usable");
        h.Kind = "fallback";
        var fallback = await remote.Fetch(n, default);
        Check(fallback.ProductId == n.Candidates[0] && fallback.HasImage && fallback.PlotJa != "" && fallback.Cast.Length == 2, "only matching search result accepted");
        h.Kind = "mixed";
        var batch = await remote.FetchGenreSet(["moa00017", "moa00018", "moa00019", "moa00020", "moa00021"], default);
        Check(batch.Count == 4 && !batch.ContainsKey("moa00018") && batch["moa00017"].Single().Korean == "여행" && batch["moa00021"].Single().Korean == "음악", "multi-product response validates each alias, mismatched id discarded");
        h.Kind = "old_schema";
        var legacy = await remote.Fetch(n, default);
        Check(legacy.Genres.Length == 0 && legacy.HasImage && legacy.PlotJa != "", "legacy schema fallback retains poster and plot");
        h.Kind = "ok";
        var off = await remote.Fetch(n, default, false, false);
        Check(off.Genres.Length == 0 && off.Cast.Length > 0, "genre opt out still loads credit information");
        h.Kind = "photo";
        var plain = await remote.Fetch(n, default, false);
        var row = new Movie { Online = plain };
        Check(h.Photos == 0 && plain.MissingPhotos && CatalogTasks.Incomplete(row, false, true) && !CatalogTasks.Incomplete(row, false, false), "portrait opt-out, missing photos selectable");
        var full = await remote.Fetch(n, default);
        Check(h.Photos == 1 && !full.MissingPhotos && File.Exists(full.Cast[0].Portrait), "portrait download and storage");
        await remote.Fetch(n, default);
        Check(h.Photos == 1, "portrait cache");
        h.Kind = "ok";
        h.Count = 0;
        h.ImageRequests = 0;
        h.LabelOnly = 0;
    }
}
#endif
