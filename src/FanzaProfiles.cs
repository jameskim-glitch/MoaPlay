using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoaPlay;

public sealed record ProfileFacts(string Height, string Bust, string Waist, string Hip)
{
    internal static string CleanNumber(string? raw, bool cup = false)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 20)
            return "";
        string value = raw.Normalize(NormalizationForm.FormKC).ToUpperInvariant().Replace(" ", "").Replace("CM", "");
        return Regex.IsMatch(value, cup ? @"\A[1-9][0-9]{1,2}(?:\([A-Z]{1,2}\)|[A-Z]{1,2})?\z" : @"\A[1-9][0-9]{1,2}\z") ? value : "";
    }
    internal bool Valid() => Height == CleanNumber(Height) && Bust == CleanNumber(Bust, true) &&
        Waist == CleanNumber(Waist) && Hip == CleanNumber(Hip);
    internal bool Empty => Height + Bust + Waist + Hip == "";
    internal string Sizes => string.Join("   ", new[] { ("B", Bust), ("W", Waist), ("H", Hip) }.Where(p => p.Item2 != "").Select(p => p.Item1 + " " + p.Item2));
    internal ProfileFacts Combine(ProfileFacts? old) => old == null ? this : new(
        Height != "" ? Height : old.Height, Bust != "" ? Bust : old.Bust,
        Waist != "" ? Waist : old.Waist, Hip != "" ? Hip : old.Hip);
}

public sealed partial record Credit
{
    public string Ruby { get; init; } = "";
    public ProfileFacts? Facts
    {
        get; init;
    }
    internal bool Valid() => Id != null && !string.IsNullOrWhiteSpace(Display) && !string.IsNullOrWhiteSpace(Original)
        && Ruby != null && (Facts == null || Facts.Valid()) && PhotoKey != null && (PhotoKey == "" || Artwork.IsKey(PhotoKey))
        && OtherNames != null && !OtherNames.Any(string.IsNullOrWhiteSpace);

    // Preserve earlier stage names on an ID-verified update, including a previous spelling from a single film.
    internal Credit Preserve(Credit? old)
    {
        if (old == null || old.Id != Id || !ActorKey.ValidId(Id))
            return this;
        bool richerName = Ruby == "" && old.Ruby != "" && Original == old.Original;
        return this with
        {
            Ruby = richerName ? old.Ruby : Ruby,
            Display = richerName ? old.Display : Display,
            OtherNames = OtherNames.Concat(old.Names()).Distinct(StringComparer.OrdinalIgnoreCase).Take(384).ToArray(),
            Facts = Facts?.Combine(old.Facts) ?? old.Facts,
            PhotoKey = PhotoKey != "" ? PhotoKey : old.PhotoKey,
            PhotoAvailable = PhotoAvailable || old.PhotoAvailable
        };
    }
}

internal interface IProfileSource
{
    Task<Dictionary<string, Credit>> FetchProfiles(IReadOnlyList<string> ids, bool photos, CancellationToken ct);
}

internal sealed partial class Fanza
{
    const string BriefCredit = "id name nameRuby imageUrl";
    const string FullCredit = BriefCredit + " height bust waist hip";
    static Credit ReadCredit(JsonElement obj, string id, string name)
    {
        var result = NamesJP.Convert(id, name, Text(obj, "nameRuby", 180), Text(obj, "imageUrl", 900));
        if (Field(obj, "height").ValueKind == JsonValueKind.Undefined && Field(obj, "bust").ValueKind == JsonValueKind.Undefined)
            return result;
        string Number(string key) => ProfileFacts.CleanNumber(Text(obj, key, 20), key == "bust");
        return result with
        {
            Facts = new(Number("height"), Number("bust"), Number("waist"), Number("hip"))
        };
    }
    public async Task<Dictionary<string, Credit>> FetchProfiles(IReadOnlyList<string> ids, bool photos, CancellationToken ct)
    {
        if (ids.Count is < 1 or > 5 || !ids.All(ActorKey.ValidId) || ids.Distinct().Count() != ids.Count)
            throw new LookupProblem("FANZA 배우 번호를 확인하세요.");
        var variables = ids.Select((id, i) => (id, i)).ToDictionary(v => "v" + v.i, v => v.id);
        async Task<Dictionary<string, Credit>> Read(bool rich)
        {
            var fields = ids.Select((_, i) => $"p{i}: actress(id:$v{i}) {{ {(rich ? FullCredit : BriefCredit)} }}");
            string query = "query Product(" + string.Join(", ", variables.Keys.Select(k => "$" + k + ": ID!")) + ") { " + string.Join(" ", fields) + " }";
            using var doc = await Query(query, variables, ct).ConfigureAwait(false);
            var data = Field(doc.RootElement, "data");
            if (data.ValueKind != JsonValueKind.Object)
            {
                if (Field(doc.RootElement, "errors").ValueKind == JsonValueKind.Array && rich)
                    throw new FormatException();
                throw new LookupProblem("배우 정보를 읽지 못했습니다. 잠시 후 다시 조회하세요.", true);
            }
            var result = new Dictionary<string, Credit>(StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                var actor = Field(data, "p" + i);
                string name = Text(actor, "name", 140);
                if (Text(actor, "id", 36) != ids[i] || Field(actor, "name").ValueKind != JsonValueKind.String || name is "" or "-" or "----" or "－" or "未公開")
                    continue;
                var row = ReadCredit(actor, ids[i], name);
                if (row.Valid())
                    result.Add(row.Id, row);
            }
            return result;
        }
        try
        {
            Dictionary<string, Credit> received;
            try
            {
                received = await Read(true).ConfigureAwait(false);
            }
            catch (FormatException) { received = await Read(false).ConfigureAwait(false); }
            ct.ThrowIfCancellationRequested();
            if (photos && received.Count > 0)
            {
                var withPhoto = await AddPhotos(received.Values.ToArray(), ct, reload: true).ConfigureAwait(false);
                foreach (var credit in withPhoto)
                    received[credit.Id] = credit;
            }
            ct.ThrowIfCancellationRequested();
            return received;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LookupProblem("배우 조회 시간이 초과됐습니다. 잠시 후 다시 시도하세요.", true); }
        catch (HttpRequestException) { throw new LookupProblem("FANZA에 연결할 수 없습니다. 저장한 프로필은 유지됩니다.", true); }
        catch (Exception e) when (e is JsonException or FormatException) { throw new LookupProblem("FANZA 배우 정보의 응답 형식이 변경되었습니다.", true); }
    }
}

