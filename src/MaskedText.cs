using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Text;

namespace MoaPlay;

// Only library titles and synopses use this view. Filenames, IDs, cast, tags and subtitle text are never rewritten.
internal static partial class MaskedText
{
#if AUDIT
    public static IEnumerable<(string Key, string Value)> Baseline() => Phrases();
#endif
    const string Shapes = CircleTerms.Round + "□■◇◆×✕✖❌";
    const string All = CircleTerms.Signs;
    const string Asian = "ぁ-ヿ㐀-鿿가-힣";
    static readonly string[] Extra =
    [
        "強○魔=強姦魔","強○罪=強姦罪","痴○師=痴漢師","痴○魔=痴漢魔","痴○電車=痴漢電車",
        "媚薬を○ませ=媚薬を飲ませ","強引に○す=強引に犯す",
        "催○術=催眠術","○眠術=催眠術","○眠をかけ=催眠をかけ","○眠状態=催眠状態",
        "さい○ん=さいみん","サイ○ン術=サイミン術","サ○ミン=サイミン","催○状態=催眠状態",
        "Y○uT○be=YouTube","Y○ut○be=YouTube",
        "최○술=최면술","최면○사=최면술사","○면술=최면술","○면에 걸=최면에 걸","○면을 걸=최면을 걸",
        "○면 상태=최면 상태","최○ 상태=최면 상태","최○=최면","최○을=최면을","최○에=최면에",
        "세○술=세뇌술","세○ 교육=세뇌 교육","세○당=세뇌당","세○시키=세뇌시키",
        "수○제=수면제","수○ 부족=수면 부족",
        "洗○術=洗脳術","洗○され=洗脳され","洗○する=洗脳する","洗○=洗脳","○脳され=洗脳され",
        "睡○薬=睡眠薬","睡眠○を飲=睡眠薬を飲","의○을 잃=의식을 잃"
    ];
    static readonly Dictionary<string, string> replacements = Build();
    static Dictionary<string, string> Build()
    {
        var data = Phrases().ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
        foreach (var s in Extra)
        {
            var parts = s.Split('=');
            data[parts[0]] = parts[1];
            data[parts[0].Replace("○ ", "○").Replace(" ○", "○")] = parts[1];
        }
        return data;
    }
    static readonly Regex rules = new(string.Join("|", replacements.Keys.OrderByDescending(k => k.Length)
        .Select(k => string.Join(CircleTerms.Spacing + "[" + (k == "J○" ? Shapes : All) + "]" + CircleTerms.Selector + CircleTerms.Spacing, k.Split('○').Select(Regex.Escape)))),
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(350));
    static readonly Regex leftOver = new("(?<![최치])(?<=[" + Asian + "])(?:[○◯□■◇◆" + CircleTerms.Filled + "]" + CircleTerms.Selector + "){1,4}(?=[" + Asian + "])", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    static readonly Regex blank = new(CircleTerms.Spacing + "[" + All + "]" + CircleTerms.Selector + CircleTerms.Spacing, RegexOptions.CultureInvariant);
    static readonly Regex numeric = new(@"[一二三四五六七八九十百千万円\d０-９]", RegexOptions.CultureInvariant);
    sealed record Projection(string Cleaned, bool Known);
    static readonly ConditionalWeakTable<string, Projection> memory = new();
    static bool Protected(char c) => char.IsAsciiLetterOrDigit(c) || c is >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ' or >= '０' and <= '９' || All.Contains(c);
    static Projection Project(string source)
    {
        if (source.Length == 0 || source.AsSpan().IndexOfAny(All.AsSpan()) < 0)
            return new(source, false);
        string supplied = source;
        source = CircleTerms.Restore(source);
        bool changed = supplied != source;
        try
        {
            string text = rules.Replace(source, m =>
            {
                string raw = m.Value;
                string match = raw.Trim();
                int start = m.Index + (m.Length - raw.TrimStart().Length);
                int end = start + match.Length;
                string word = blank.Replace(match, "○");
                if (!replacements.TryGetValue(word, out var next))
                    return raw;
                if (word.StartsWith('○') && start > 0 && Protected(source[start - 1]))
                    return raw;
                if (word.EndsWith('○') && end < source.Length && Protected(source[end]))
                {
                    // A filled sign in a Japanese noun may directly precede a sequel number or Latin letters.
                    bool trailingCode = CircleTerms.FilledIn(match) && word[0] is >= '㐀' and <= '鿿' &&
                        (char.IsAsciiLetterOrDigit(source[end]) || source[end] is >= '０' and <= '９' or >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ');
                    if (!trailingCode)
                        return raw;
                }
                if (word == "J○" && start > 0 && Protected(source[start - 1]))
                    return raw;
                if (word == "최○" && end < source.Length && source[end] is >= '가' and <= '힣' && !"술에을은의가이과와도만로으중사상효걸최된하치법".Contains(source[end]))
                    return raw;
                if (match.Any(c => c is '0' or '０' or '〇') &&
                   (start > 0 && word.StartsWith('○') && numeric.IsMatch(source[start - 1].ToString()) ||
                   end < source.Length && word.EndsWith('○') && numeric.IsMatch(source[end].ToString())))
                    return raw;
                changed = true;
                return raw[..(start - m.Index)] + next + raw[(end - m.Index)..];
            });
            // Remove unresolved graphic blanks inside a word. Never strip a Latin letter, digit, year or multiplication sign globally.
            return new(leftOver.Replace(text, ""), changed);
        }
        catch (RegexMatchTimeoutException) { return new(supplied, false); }
    }
    public static string Clean(string source) => memory.GetValue(source, Project).Cleaned;
    public static bool Known(string source) => memory.GetValue(source, Project).Known;
    public static string Korean(string text, string original = "") => Clean(original == "" ? text : CircleTerms.Restore(text, original)).Replace("催眠術", "최면술").Replace("催眠", "최면").Replace("痴漢", "치한");
}

