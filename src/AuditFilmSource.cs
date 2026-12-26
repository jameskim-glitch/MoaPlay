#if AUDIT
using System.Net;
using System.Net.Http;
using System.Text.Json;
namespace MoaPlay;

public static partial class UiAudit
{
    static readonly string[] FilmTitles = ["바다로 가는 기차", "여름의 마지막 편지", "호수의 아침", "아무도 모르는 별자리",
        "비가 그친 오후", "구름 사이로 걷는 길", "수평선 너머의 집", "밤의 끝에서 만난 우리"];
    static string FilmId(int index) => $"moa{17 + index:00000}";
    static string FilmUrl(int index) => $"https://pics.dmm.co.jp/digital/video/{FilmId(index)}/{FilmId(index)}pl.jpg";
    static string ReleaseDate(int index) => new DateOnly(2026, 11, 24).AddDays(-index * 23).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    static string Studio(int index) => index % 2 == 0 ? "모아 스튜디오" : "여름필름";
    static string FilmTitle(int index) => index < FilmTitles.Length ? FilmTitles[index] : index == 12 ? "海へ向かう列車" : index == 15 ? "催○術の歴史" : "우리가 기억하는 계절 " + (index + 1);
    static string FilmPlot(int index) => index switch
    {
        1 => "오래된 역에서 발견한 한 장의 편지. 오랜만에 고향으로 돌아온 두 친구는 편지 속 바닷가를 찾아 여름이 끝나기 전 마지막 기차에 오른다.",
        12 => "海辺の町を走る列車の物語です。",
        15 => "催○術の歴史を紹介します。",
        _ => "여행과 일상을 테마로 한 단편 영화입니다."
    };
    static FilmEntry ExampleListing(int index, string who = "301") => new(FilmId(index), who, FilmTitle(index), FilmPlot(index), Studio(index), ReleaseDate(index), FilmUrl(index));

    sealed class FilmHttp(byte[][] images) : HttpMessageHandler
    {
        public int Posts, Gets, Genres, Profiles;
        public string Kind = "";
        public readonly List<(string, int)> Pages = [];
        public int Slow = 30;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            static HttpResponseMessage Response(object obj) => new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(obj))
            };
            if (request.Headers.Contains("Cookie") || request.Headers.Authorization != null)
                throw new Exception("filmography must not use account details");
            if (request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref Gets);
                if (!Artwork.Allowed(request.RequestUri!))
                    throw new Exception("wrong photo host");
                int index = Enumerable.Range(0, 90).FirstOrDefault(i => FilmUrl(i) == request.RequestUri!.AbsoluteUri, -1);
                if (index < 0)
                    throw new Exception("wrong poster request");
                await Task.Delay(28, token);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Kind == "brokencover" ? [1, 2, 3] : images[index % images.Length]) };
            }
            if (request.RequestUri?.AbsoluteUri != "https://api.video.dmm.co.jp/graphql")
                throw new Exception("wrong filmography endpoint");
            var text = await request.Content!.ReadAsStringAsync(token);
            if (text.Contains("PRIVATE") || text.Contains(".mp4") || text.Contains("여름별") || text.Contains("queryWord"))
                throw new Exception("local query or private data in lookup");
            using var doc = JsonDocument.Parse(text);
            var q = doc.RootElement.GetProperty("query").GetString()!;
            var values = doc.RootElement.GetProperty("variables");
            if (q.Contains("ppvContent"))
            {
                Genres++;
                var id = values.GetProperty("v0").GetString()!;
                if (!ProductIds.ValidId(id) || !q.Contains("genres"))
                    throw new Exception("not a genre-only lookup");
                return Response(new
                {
                    data = new
                    {
                        p0 = new
                        {
                            id,
                            genres = new[] { new { id = "1", name = "ドラマ" }, new { id = "2", name = "旅" } }
                        }
                    }
                });
            }
            if (q.Contains("actress(id:"))
            {
                Profiles++;
                var id = values.GetProperty("v0").GetString()!;
                return Response(new
                {
                    data = new
                    {
                        p0 = new
                        {
                            id = Kind == "different" ? "888" : id,
                            name = "森はな",
                            nameRuby = "もりはな"
                        }
                    }
                });
            }
            Posts++;
            var who = values.GetProperty("actor").GetString()!;
            var take = values.GetProperty("take").GetInt32();
            var offset = values.GetProperty("offset").GetInt32();
            if (!q.Contains("actressIds") || !q.Contains("actresses") || values.EnumerateObject().Count() != 3 || !ActorKey.ValidId(who) || take != FilmPage.Size)
                throw new Exception("only exact actor number, take and offset expected");
            Pages.Add((who, offset));
            await Task.Delay(Slow, token);
            if (Kind == "limit" || (Kind == "broken" && offset > 0))
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            if (Kind == "schema")
                return Response(new
                {
                    errors = new[] { new { message = "format" } }
                });
            if (Kind == "errors")
                return Response(new
                {
                    errors = new[] { new { message = "partial" } },
                    data = new
                    {
                        legacySearchPPV = new
                        {
                            result = new
                            {
                                pageInfo = new
                                {
                                    totalCount = 0
                                },
                                contents = Array.Empty<object>()
                            }
                        }
                    }
                });
            int total = who switch
            {
                "301" => 50,
                "302" => 10,
                "303" => 0,
                _ => 4
            };
            var source = Enumerable.Range(who == "302" ? 48 : 0, total).Skip(Kind == "repeat" ? 0 : offset).Take(take);
            if (Kind == "short" && offset > 0)
                source = [];
            object Item(int i)
            {
                bool bad = Kind == "malformed";
                return new
                {
                    id = bad && i == 0 ? "bad.invalid" : FilmId(i),
                    title = bad && i == 2 ? "    " : FilmTitle(i),
                    description = FilmPlot(i),
                    deliveryStartAt = ReleaseDate(i) + "T09:45:00+09:00",
                    maker = new
                    {
                        name = Studio(i)
                    },
                    actresses = new[] { new { id = "404" }, new { id = bad && i == 1 ? "999" : who } },
                    packageImage = new
                    {
                        largeUrl = bad ? "https://example.invalid/file.jpg" : FilmUrl(i)
                    }
                };
            }
            var contents = source.Select(Item).ToArray();
            return Response(new
            {
                data = new
                {
                    legacySearchPPV = new
                    {
                        result = new
                        {
                            pageInfo = new
                            {
                                totalCount = total
                            },
                            contents
                        }
                    }
                }
            });
        }
    }

    static async Task MustFail(Func<Task> request, string note)
    {
        try
        {
            await request();
        }
        catch (Exception ex) when (ex is LookupProblem or InvalidDataException) { Check(true, note); return; }
        throw new Exception("expected failure " + note);
    }
}
#endif

