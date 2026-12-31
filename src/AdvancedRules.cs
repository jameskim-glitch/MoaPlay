using System.Text.Json.Serialization;

namespace MoaPlay;

public sealed partial class Movie
{
    public string ReleaseDate { get; set; } = "";
    [JsonIgnore] internal string CatalogDate => string.IsNullOrWhiteSpace(ReleaseDate) ? Online?.Released ?? "" : ReleaseDate;
    [JsonIgnore] internal string Year => CatalogDate.Length >= 4 && int.TryParse(CatalogDate.AsSpan(0, 4), out int year) && year is >= 1000 and <= 9999 ? CatalogDate[..4] : "";
    [JsonIgnore] internal string Tier => Height switch { >= 2100 => "4K", >= 1400 => "QHD", >= 1000 => "FHD", >= 700 => "HD", > 0 => "SD", _ => "" };
    [JsonIgnore] internal string Maker => DisplayStudio.Trim();

    internal bool AnyActor(string[] terms)
    {
        if (terms.Length == 0) return false;
        MatchesActors([]);
        return actorKeys.Any(key => terms.Any(t => key.Contains(t, StringComparison.Ordinal)));
    }
    internal bool ExactTags(string[] terms, bool any, Dictionary<string, HashSet<string>>? bound = null)
    {
        if (terms.Length == 0) return !any;
        MatchesTags([]);
        foreach (var t in terms)
        {
            bool hit = bound != null && bound.TryGetValue(t, out var keys)
                ? LinkedTags().Any(tag => tag.Sources.Any(keys.Contains))
                : tagKeys.Contains(t, StringComparer.Ordinal);
            if (hit == any) return any;
        }
        return !any;
    }
}

public sealed record AdvancedRules
{
    public string ActorsAny { get; init; } = "";
    public string ActorsNot { get; init; } = "";
    public string TagsAny { get; init; } = "";
    public string TagsNot { get; init; } = "";
    public string Studios { get; init; } = "";
    public bool ExactAllTags { get; init; }
    public bool ExactStudio { get; init; }
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public string Quality { get; init; } = "";
    public int? MinutesMin { get; init; }
    public int? MinutesMax { get; init; }
    public int? SizeMin { get; init; }
    public int? SizeMax { get; init; }
    public int? MarksMin { get; init; }
    public int? MarksMax { get; init; }
    public WatchState? State { get; init; }
    public int Recency { get; init; }
    public bool DirectOnly { get; init; }
    internal static readonly string[] Qualities = ["모든 화질", "4K", "QHD", "FHD", "HD", "SD"];
    internal static readonly string[] States = ["모든 시청 상태", "안 본 영상", "보는 중", "시청 완료", "다시 보는 중"];
    internal static readonly string[] Dates = ["재생일 전체", "최근 7일", "최근 30일", "최근 90일", "1년 이상 미재생", "재생일 없음"];
    internal static readonly AdvancedRules Empty = new();
    internal static DateOnly? ParseDate(string value, bool until)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length == 4 && int.TryParse(value, out int year) && year is >= 1000 and <= 9999)
            return until ? new DateOnly(year, 12, 31) : new DateOnly(year, 1, 1);
        if (DateOnly.TryParseExact(value, ["yyyy-MM-dd", "yyyyMMdd", "yyyy/MM/dd", "yyyy.MM.dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
        return null;
    }
    internal void Validate()
    {
        if (new[] { ActorsAny, ActorsNot, TagsAny, TagsNot, Studios, From, To, Quality }.Any(x => x == null || x.Length > 2000) ||
            (Quality != "" && !Qualities.Skip(1).Contains(Quality)) || Recency is < 0 or > 5 || State.HasValue && !Enum.IsDefined(State.Value))
            throw new InvalidDataException("고급 검색 조건을 확인하세요.");
        var from = ParseDate(From, false);
        var to = ParseDate(To, true);
        if (From != "" && from == null || To != "" && to == null || from > to)
            throw new InvalidDataException("출시일은 연도 또는 연-월-일로, 시작일이 종료일보다 늦지 않게 입력하세요.");
        if (MinutesMin < 0 || MinutesMax < 0 || MinutesMin > MinutesMax || SizeMin < 0 || SizeMax < 0 || SizeMin > SizeMax ||
            MarksMin < 0 || MarksMax < 0 || MarksMin > MarksMax)
            throw new InvalidDataException("최소·최대 값은 0 이상의 정수로, 최솟값이 더 크지 않게 입력하세요.");
    }
    internal string Describe()
    {
        var parts = new List<string>();
        void Add(string title, string value) { if (value != "") parts.Add(title + " " + value); }
        void Range(string title, object? low, object? high, string unit)
        {
            if (low == null && high == null) return;
            parts.Add(title + " " + (Equals(low, high) ? $"{low}{unit}" : low == null ? $"{high}{unit} 이하" :
                high == null ? $"{low}{unit} 이상" : $"{low}~{high}{unit}"));
        }
        Add("배우 중 하나", ActorsAny); Add("배우 제외", ActorsNot);
        if (ExactAllTags) parts.Add("포함 태그 정확히 일치");
        Add("태그 중 하나", TagsAny); Add("태그 제외", TagsNot);
        Add("제작사", Studios);
        Range("출시", From == "" ? null : From, To == "" ? null : To, "");
        Add("화질", Quality);
        Range("길이", MinutesMin, MinutesMax, "분"); Range("용량", SizeMin, SizeMax, "MB"); Range("북마크", MarksMin, MarksMax, "개");
        if (State is { } s) parts.Add(States[(int)s + 1]);
        if (Recency != 0) parts.Add(Dates[Recency]);
        if (DirectOnly) parts.Add("하위 폴더 제외");
        return string.Join("   ·   ", parts);
    }
    internal Func<Movie, bool> Compile(Dictionary<string, HashSet<string>>? bound = null)
    {
        var any = Times.Names(ActorsAny).Select(Times.Normal).ToArray();
        var not = Times.Names(ActorsNot).Select(Times.Normal).ToArray();
        var either = Times.Names(TagsAny).Select(GenreTerms.Key).ToArray();
        var exclude = Times.Names(TagsNot).Select(GenreTerms.Key).ToArray();
        var studios = ExactStudio ? new[] { Times.Normal(Studios) } : Times.Names(Studios).Select(Times.Normal).ToArray();
        var from = ParseDate(From, false);
        var to = ParseDate(To, true);
        var now = DateTime.UtcNow;
        var limit = Recency switch { 1 => now.AddDays(-7), 2 => now.AddDays(-30), 3 => now.AddDays(-90), 4 => now.AddYears(-1), _ => now };
        return m =>
        {
            if (State != null && m.ViewingState != State || m.Scenes.Length < MarksMin || m.Scenes.Length > MarksMax ||
                Quality != "" && m.Tier != Quality) return false;
            if (MinutesMin != null || MinutesMax != null)
                if (m.Duration <= 0 || m.Duration < MinutesMin * 60d || m.Duration > MinutesMax * 60d) return false;
            if (SizeMin != null || SizeMax != null)
                if (m.Size <= 0 || m.Size < SizeMin * 1048576L || m.Size > SizeMax * 1048576L) return false;
            if (Recency is 1 or 2 or 3 && (m.LastPlayed == null || m.LastPlayed < limit) ||
                Recency == 4 && (m.LastPlayed == null || m.LastPlayed > limit) ||
                Recency == 5 && m.LastPlayed != null) return false;
            if (from != null || to != null)
            {
                var low = ParseDate(m.CatalogDate, false);
                var high = ParseDate(m.CatalogDate, true);
                if (low == null || high < from || low > to) return false;
            }
            if (studios.Length > 0)
            {
                var maker = Times.Normal(m.Maker);
                if (!studios.Any(s => ExactStudio ? maker == s : maker.Contains(s))) return false;
            }
            if (any.Length > 0 && !m.AnyActor(any) || m.AnyActor(not)) return false;
            return !(either.Length > 0 && !m.ExactTags(either, true, bound) || m.ExactTags(exclude, true, bound));
        };
    }
}
