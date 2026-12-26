#if AUDIT
using System.Net;
using System.Net.Http;
using System.Text.Json;
namespace MoaPlay;

public static partial class UiAudit
{
    sealed class ProfileHttp(byte[] avatar, byte[] other) : HttpMessageHandler
    {
        public int Posts, Gets;
        public string Kind = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            static HttpResponseMessage Json(object obj) => new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(obj))
            };
            if (request.Headers.Contains("Cookie") || request.Headers.Authorization != null)
                throw new Exception("profile cookies");
            if (request.Method == HttpMethod.Get)
            {
                Gets++;
                if (!Artwork.Allowed(request.RequestUri!) || !request.RequestUri!.AbsolutePath.Contains("/actjpgs/"))
                    throw new Exception("unexpected profile image host");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(request.RequestUri.AbsolutePath.EndsWith("_302.jpg") ? other : avatar) };
            }
            Posts++;
            if (request.RequestUri?.AbsoluteUri != "https://api.video.dmm.co.jp/graphql")
                throw new Exception("unexpected profile API");
            var text = await request.Content!.ReadAsStringAsync(token);
            using var doc = JsonDocument.Parse(text);
            var q = doc.RootElement.GetProperty("query").GetString()!;
            var vars = doc.RootElement.GetProperty("variables").EnumerateObject().ToArray();
            if (!q.Contains("actress(id:") || q.Contains("ppvContent") || q.Contains("title") || vars.Length is < 1 or > 5 ||
                vars.Any(x => !ActorKey.ValidId(x.Value.GetString())) || text.Contains("PRIVATE") || text.Contains(".mp4"))
                throw new Exception("profile request must only use actor IDs");
            await Task.Delay(45, token);
            if (Kind == "limit")
                return new(HttpStatusCode.TooManyRequests);
            if (Kind == "legacy" && q.Contains("height"))
                return new(HttpStatusCode.UnprocessableEntity);
            var data = new Dictionary<string, object?>();
            for (int i = 0; i < vars.Length; i++)
            {
                string id = vars[i].Value.GetString()!;
                var person = new Dictionary<string, object?>
                {
                    ["id"] = Kind == "wrong" || Kind == "mixed" && i == 1 ? "900" : id,
                    ["name"] = id == "301" ? "森はな（森なつ）" : "青井なな",
                    ["nameRuby"] = id == "301" ? "もりはな（もりなつ）" : "あおいなな",
                    ["imageUrl"] = Kind == "foreign" ? "https://example.invalid/actjpgs/test.jpg" : "https://pics.dmm.co.jp/mono/actjpgs/mori_hana_" + id + ".jpg"
                };
                if (q.Contains("height"))
                {
                    person["height"] = Kind == "bad" ? "?" : "１６５cm";
                    person["bust"] = Kind == "bad" ? "***" : "82(B)";
                    person["waist"] = "60";
                    person["hip"] = "88";
                }
                data["p" + i] = Kind == "none" ? null : person;
            }
            return Json(new
            {
                data
            });
        }
    }

    static async Task ValidateProfiles(Fanza api, ProfileHttp handler)
    {
        foreach (var invalid in new[] { new string[] { "301", "301" }, new[] { "301.bin" }, new[] { "0" }, new string[] { "1", "2", "3", "4", "5", "6" } })
        {
            try
            {
                await api.FetchProfiles(invalid, false, default);
                throw new Exception("bad actor id accepted");
            }
            catch (LookupProblem) { }
        }
        Check(handler.Posts == 0, "invalid, duplicate and oversized profile queries never leave the app");
        handler.Kind = "mixed";
        var a = await api.FetchProfiles(["301", "302", "303"], false, default);
        Check(a.Count == 2 && !a.ContainsKey("302") && a["301"].Facts is { Height: "165", Bust: "82(B)", Waist: "60", Hip: "88" } && handler.Gets == 0, "each exact actor ID verified independently, opt-out and normalized fields");
        handler.Kind = "wrong";
        var b = await api.FetchProfiles(["301"], true, default);
        Check(b.Count == 0 && handler.Gets == 0, "mismatched profile never downloads a photo");
        handler.Kind = "legacy";
        var c = await api.FetchProfiles(["301"], false, default);
        Check(c["301"].Facts == null && c["301"].Display == "모리 하나", "optional profile fields fallback");
        handler.Kind = "foreign";
        var d = await api.FetchProfiles(["301"], true, default);
        Check(d["301"].PhotoKey == "" && handler.Gets == 0, "profile image host validation");
        handler.Kind = "limit";
        int calls = handler.Posts;
        try
        {
            await api.FetchProfiles(["301"], true, default);
            throw new Exception("429 accepted");
        }
        catch (LookupProblem p) { Check(p.Stop && handler.Posts == calls + 1, "rate limit stops retry"); }
        handler.Kind = "bad";
        var f = await api.FetchProfiles(["301"], false, default);
        Check(f["301"].Facts is { Height: "", Bust: "", Waist: "60" }, "malformed profile values ignored");
        handler.Kind = "";
    }
}
#endif
