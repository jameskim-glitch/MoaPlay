using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MoaPlay;

internal interface IFilmSource
{
    Task<FilmPage> FilmPageFor(string actor, int offset, CancellationToken ct);
    Task<byte[]> GetFilmCover(string url, CancellationToken ct);
    Task<Dictionary<string, GenreTag[]>> FetchGenreSet(IReadOnlyList<string> ids, CancellationToken token);
}

// An entry is a read-only shop listing with an independently verified actor number.
// It never becomes a Movie, even when this library already has a copy of the work.
internal sealed record FilmEntry(string Id, string Actor, string Original, string Synopsis, string Studio, string Date, string Cover)
{
    public bool Valid(string id) => Actor == id && ActorKey.ValidId(Actor) && ProductIds.ValidId(Id) && Id == Id.ToLowerInvariant() &&
        Original is { Length: > 0 and <= 500 } && !string.IsNullOrWhiteSpace(Original) && Synopsis is { Length: <= 12000 } &&
        Studio is { Length: <= 200 } && (Date == "" || DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) &&
        (Cover == "" || CoverUri(Cover) != null);
    public static Uri? CoverUri(string? url)
    {
        if (url is not { Length: > 0 and <= 1500 })
            return null;
        if (url.StartsWith("//", StringComparison.Ordinal))
            url = "https:" + url;
        return Uri.TryCreate(url, UriKind.Absolute, out var parsed) && Artwork.Allowed(parsed) ? parsed : null;
    }
    [JsonIgnore] public string Link => "https://video.dmm.co.jp/av/content/?id=" + Uri.EscapeDataString(Id);
    public WorkInfo AsWork() => new()
    {
        ProductId = Id,
        SourceCode = "cid=" + Id,
        TitleJa = Original,
        PlotJa = Synopsis,
        Maker = Studio,
        Released = Date
    };
}
internal sealed record FilmPage(int Total, int Received, FilmEntry[] Works)
{
    internal const int Size = 48, MaxRows = 50000;
}

internal sealed partial class Fanza
{
    const string ListRequest = """
        query Product($actor:ID!, $offset:Int!, $take:Int!) {
          legacySearchPPV(limit:$take, offset:$offset, sort:DELIVERY_START_DATE, floor:AV,
            filter:{actressIds:{ids:[{id:$actor}]}}) {
            result {
              pageInfo { totalCount }
              contents { id title description deliveryStartAt maker { name } actresses { id } packageImage { largeUrl } }
            }
          }
        }
        """;
    public async Task<FilmPage> FilmPageFor(string actor, int offset, CancellationToken ct)
    {
        if (!ActorKey.ValidId(actor) || offset is < 0 or >= FilmPage.MaxRows)
            throw new LookupProblem("작품을 조회할 배우 번호와 시작 위치를 확인하세요.");
        try
        {
            ct.ThrowIfCancellationRequested();
            using var doc = await Query(ListRequest, new
            {
                actor,
                offset,
                take = FilmPage.Size
            }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var root = doc.RootElement;
            var result = Field(Field(Field(root, "data"), "legacySearchPPV"), "result");
            var contents = Field(result, "contents");
            var count = Field(Field(result, "pageInfo"), "totalCount");
            var errors = Field(root, "errors");
            if (errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() != 0 ||
                contents.ValueKind != JsonValueKind.Array || contents.GetArrayLength() > FilmPage.Size ||
                count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out int total) || total < 0 ||
                total == 0 && contents.GetArrayLength() > 0)
                throw new LookupProblem("FANZA에서 출연작 목록을 끝까지 확인하지 못했습니다. 잠시 후 새로고침하세요.", true);
            var rows = new List<FilmEntry>();
            foreach (var item in contents.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                string cid = Text(item, "id", 40).ToLowerInvariant();
                var credits = Field(item, "actresses");
                if (!ProductIds.ValidId(cid) || credits.ValueKind != JsonValueKind.Array ||
                    !credits.EnumerateArray().Any(a => Text(a, "id", 36) == actor) ||
                    Field(item, "title").ValueKind != JsonValueKind.String)
                    continue;
                string date = Text(item, "deliveryStartAt", 40);
                string released = date.Length >= 10 && DateOnly.TryParseExact(date[..10], "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? date[..10] : "";
                var plot = Field(item, "description");
                var url = FilmEntry.CoverUri(Text(Field(item, "packageImage"), "largeUrl", 1500));
                var entry = new FilmEntry(cid, actor, Text(item, "title", 500),
                    plot.ValueKind == JsonValueKind.String ? Clean(plot.GetString() ?? "", 12000, true) : "",
                    Text(Field(item, "maker"), "name"), released, url?.AbsoluteUri ?? "");
                if (entry.Valid(actor))
                    rows.Add(entry);
            }
            return new(total, contents.GetArrayLength(), rows.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LookupProblem("출연작 조회 시간이 초과됐습니다. 잠시 후 다시 시도하세요.", true); }
        catch (HttpRequestException) { throw new LookupProblem("FANZA에 연결할 수 없습니다. 인터넷 연결을 확인하세요.", true); }
        catch (Exception e) when (e is JsonException or FormatException or InvalidDataException)
        {
            throw new LookupProblem("FANZA 출연작을 읽을 수 없습니다. 응답 형식이나 크기를 확인하세요.", true);
        }
    }

    readonly SemaphoreSlim filmImages = new(2, 2);
    readonly SemaphoreSlim filmPace = new(1, 1);
    long priorFilmImage, pauseImagesUntil;
    public async Task<byte[]> GetFilmCover(string url, CancellationToken ct)
    {
        var uri = FilmEntry.CoverUri(url) ?? throw new InvalidDataException("FANZA 표지 주소를 확인하세요.");
        await filmImages.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await filmPace.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Environment.TickCount64 < Interlocked.Read(ref pauseImagesUntil))
                    throw new LookupProblem("표지 서버가 일시적으로 응답하지 않습니다.", true);
                long delay = 185 - (Environment.TickCount64 - priorFilmImage);
                if (delay > 0)
                    await Task.Delay((int)delay, ct).ConfigureAwait(false);
                priorFilmImage = Environment.TickCount64;
            }
            finally { filmPace.Release(); }
            var data = await Request(uri, null, Artwork.MaxBytes, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await Task.Run(() => Artwork.Save(data, validateOnly: true), ct).ConfigureAwait(false);
            return data;
        }
        catch (LookupProblem ex) when (ex.Stop)
        {
            Interlocked.Exchange(ref pauseImagesUntil, Environment.TickCount64 + 90000);
            throw;
        }
        finally { filmImages.Release(); }
    }
}

