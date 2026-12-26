using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace MoaPlay;

// Personal entries match literal words only. Never accept a user regular expression or a bare placeholder.
internal sealed class Wording
{
    const string Signs = CircleTerms.Signs;
    const string Edge = "a-zA-Z0-9Ａ-Ｚａ-ｚ０-９" + CircleTerms.Round + "□■◇◆";
    public static readonly Wording Default = new(new Dictionary<string, string>());
    readonly Dictionary<string, string> map = new(StringComparer.Ordinal);
    readonly Regex? pattern;
    readonly ConditionalWeakTable<string, string> cache = new();
    public static string Key(string word) => string.Concat(CircleTerms.DropSelector(word).Normalize(NormalizationForm.FormKC).Trim().Select(c => Signs.Contains(c) ? '○' : c));
    static bool Valid(string? input, bool mask)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 64 || input != input.Trim() || input.Any(char.IsControl) ||
            !input.Any(ch => ch is >= '가' and <= '힣' or >= 'ぁ' and <= 'ヿ' or >= '㐀' and <= '鿿') || input.Contains('='))
            return false;
        if (!mask)
            return !input.Any(ch => (CircleTerms.Round + "□■◇◆").Contains(ch));
        string source = Key(input);
        return source.Length <= 64 && source.Count(ch => ch == '○') is > 0 and <= 6 &&
            source.All(ch => ch is '○' or ' ' or 'ー' or >= '가' and <= '힣' or >= 'ぁ' and <= 'ヿ' or >= '㐀' and <= '鿿');
    }
    public Wording(IReadOnlyDictionary<string, string> terms)
    {
        if (terms == null || terms.Count > 256)
            throw new InvalidDataException("가림말 사전은 최대 256개까지 등록할 수 있습니다.");
        foreach (var (left, right) in terms)
        {
            if (!Valid(left, true) || !Valid(right, false))
                throw new InvalidDataException("가림말에는 한글이나 일본어와 ○를 함께 넣고, 바꿀 말도 적어 주세요. 한 표현은 최대 64자입니다.");
            if (WorkInfo.Japanese(left) != WorkInfo.Japanese(right))
                throw new InvalidDataException("일본어는 일본어로, 한국어는 한국어로 바꿔 주세요.");
            if (!map.TryAdd(Key(left), right))
                throw new InvalidDataException("같은 가림말을 중복해서 등록할 수 없습니다.");
        }
        if (map.Count > 0)
        {
            string MatchKey(string k) => (k.StartsWith('○') ? "(?<![" + Edge + "])" : "") +
                string.Join("[" + Signs + "]" + CircleTerms.Selector, k.Split('○').Select(Regex.Escape)) + (k.EndsWith('○') ? "(?![" + Edge + "])" : "");
            pattern = new(string.Join("|", map.Keys.OrderByDescending(s => s.Length).Select(MatchKey)),
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        }
    }
    string Custom(string raw)
    {
        if (pattern == null || raw.AsSpan().IndexOfAny(Signs.AsSpan()) < 0)
            return raw;
        try
        {
            return pattern.Replace(raw, m => map.GetValueOrDefault(Key(m.Value)) ?? m.Value);
        }
        catch (RegexMatchTimeoutException) { return raw; }
    }
    public string Clean(string raw) => pattern == null ? MaskedText.Clean(raw) : cache.GetValue(raw, s => MaskedText.Clean(Custom(s)));
    public string Korean(string raw, string original = "") => MaskedText.Korean(Custom(raw), original);
    public string Title(WorkInfo work) => work.TitleKo != "" ? Korean(work.TitleKo, work.TitleJa) : Clean(work.TitleJa);
    public string Plot(WorkInfo work) => work.PlotKo != "" ? Korean(work.PlotKo, work.PlotJa) : Clean(work.PlotJa);
    public bool Repair(string raw, string translated = "") => (raw != Clean(raw) || CircleTerms.PossibleWord(translated)) && WorkInfo.Japanese(Clean(raw));
    public bool HasSource(WorkInfo work) => work.TitleJa != Clean(work.TitleJa) || work.PlotJa != Clean(work.PlotJa);
}
public sealed partial class Movie
{
    internal Wording Words = Wording.Default;
    [JsonIgnore]
    public bool HasSolidMark => CircleTerms.FilledIn(RawDisplayTitle) || CircleTerms.FilledIn(RawDisplayPlot) ||
        Online is { } valid && (CircleTerms.FilledIn(valid.TitleJa) || CircleTerms.FilledIn(valid.TitleKo) || CircleTerms.FilledIn(valid.PlotJa) || CircleTerms.FilledIn(valid.PlotKo));
    [JsonIgnore] public bool RemainingSolidMark => HasSolidMark && (CircleTerms.FilledIn(DisplayTitle) || CircleTerms.FilledIn(DisplayPlot));
    [JsonIgnore] public bool CanRepair => !KeepWording && Online is { } w && (Words.Repair(w.TitleJa, w.TitleKo) || Words.Repair(w.PlotJa, w.PlotKo));
}
public sealed partial class Library
{
    internal Wording Words { get; private set; } = Wording.Default;
    internal void SetWording(Dictionary<string, string> replacements)
    {
        var updated = new Wording(replacements);
        var prior = Settings.WordRules;
        Settings.WordRules = new Dictionary<string, string>(replacements);
        try
        {
            SaveSettings();
        }
        catch { Settings.WordRules = prior; throw; }
        Words = updated;
        foreach (var m in Items)
            m.Words = updated;
    }
}
