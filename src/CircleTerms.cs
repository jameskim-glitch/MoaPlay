using System.Text.RegularExpressions;

namespace MoaPlay;

// These expressions occur in older translations as well as original catalog text.
// A one-syllable clue is not enough to restore an arbitrary circle in a name or a list.
internal static class CircleTerms
{
    public const string Filled = "●⬤⚫⦿◉⏺⦁";
    public const string Round = Filled + "○〇◯◎";
    public const string Signs = Round + "□■◇◆×✕✖❌OoＯｏ0０";
    public const string Spacing = @"[ \t　\u00a0\u200b\ufeff]{0,2}";
    public const string Selector = @"[\ufe0e\ufe0f]?";
    const string Hole = Spacing + "[" + Round + "OoＯｏ]" + Selector;
    static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(160);
    static readonly Regex ko = new(@"[치찌마레윤륜노강조매미혼리링코하아](?<hole>" + Hole + @")(?:(?<tail>" + Spacing + @"[포코프])|(?<post>를|는|가|와|로|라|였))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Limit);
    static readonly Regex solidWord = new(@"[가-힣ぁ-ヿ㐀-鿿]" + Spacing + "[" + Filled + "]" + Selector +
        "|[" + Filled + "]" + Selector + Spacing + "[가-힣ぁ-ヿ㐀-鿿]", RegexOptions.CultureInvariant, Limit);
    public static bool FilledIn(string? text) => !string.IsNullOrEmpty(text) && text.AsSpan().IndexOfAny(Filled.AsSpan()) >= 0;
    public static bool PossibleWord(string text)
    {
        if (!FilledIn(text))
            return false;
        try
        {
            return solidWord.IsMatch(text);
        }
        catch (RegexMatchTimeoutException) { return false; }
    }

    public static string DropSelector(string raw)
    {
        if (raw.AsSpan().IndexOfAny('\ufe0e', '\ufe0f') < 0)
            return raw;
        return Regex.Replace(raw, "(?<=[" + Signs + "])" + @"[\ufe0e\ufe0f]", "");
    }

    static readonly string[] Contexts = ["리조트", "전철", "지하철", "열차", "버스", "스파", "온천", "출근길", "집단"];
    static bool Letter(char c) => char.IsAsciiLetterOrDigit(c) || c is >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ' or >= '０' and <= '９';
    static bool Space(char c) => char.IsWhiteSpace(c) || c is '\u200b' or '\ufeff';
    static bool Syllable(char c) => c is >= '가' and <= '힣';

    // The stored Japanese field is only used to disambiguate its own Korean translation.
    // Never align masks by ordinal: the translator can reorder or omit an entire clause.
    public static string Restore(string raw, string original = "")
    {
        if (raw.Length < 2 || raw.AsSpan().IndexOfAny(Signs.AsSpan()) < 0)
            return raw;
        string? source = null;
        bool InSource(string word)
        {
            if (original == "")
                return false;
            source ??= MaskedText.Clean(original);
            return source.Contains(word, StringComparison.Ordinal);
        }
        try
        {
            return ko.Replace(raw, m =>
            {
                var hole = m.Groups["hole"];
                int i = m.Index, end = hole.Index + hole.Length;
                string prefix = raw[Math.Max(0, i - 5)..i];
                char before = i > 0 ? raw[i - 1] : '\0', after = end < raw.Length ? raw[end] : '\0';
                char shape = hole.Value.First(c => Signs.Contains(c));
                string tail = m.Groups["tail"].Value;
                var start = m.Value[0];
                bool alone = !Syllable(before) && !Letter(before);
                if (tail.Length != 0)
                {
                    // A longer word wins when it stands alone or its Japanese equivalent is present.
                    // In compounds the same syllables may instead surround a separator.
                    (string word, string evidence) = (start, tail[^1]) switch
                    {
                        ('치', '포') => ("친포", "チンポ"),
                        ('치', '코') => ("친코", "チンコ"),
                        ('찌', '포') => ("찐포", "チンポ"),
                        ('찌', '코') => ("찐코", "チンコ"),
                        ('마', '코') => ("만코", "マンコ"),
                        ('레', '프') => ("레이프", "レイプ"),
                        _ => ("", "")
                    };
                    if (word != "")
                    {
                        int afterWord = i + m.Length;
                        bool spacedWord = tail.Length > 1 && afterWord < raw.Length && Syllable(raw[afterWord])
                            && !"에을은이가를는의와과도만로".Contains(raw[afterWord]);
                        if (alone && !spacedWord || InSource(evidence))
                            return word;
                        if (tail.Length == 1 && !InSource("痴漢"))
                            return m.Value;
                    }
                }
                string Resolve()
                {
                    bool round = Round.Contains(shape);
                    if (Signs.Contains(after) && !(round && after is 'O' or 'o' or '0' or '０' or 'Ｏ' or 'ｏ'))
                        return m.Value;
                    if (!round && (Letter(after) || Letter(before)))
                        return m.Value;
                    if (start == '치' && (before is '위' or '김' or '장' or '터' or '빈' or '정' or '자' or '설') && !Contexts.Any(p => prefix.EndsWith(p, StringComparison.Ordinal)))
                        return m.Value;
                    if (start == '코' && after == '케' && (alone || InSource("コミケ")))
                        return "코미";
                    if (start == '하' && after == '공' && InSource("ハチ公"))
                        return "하치";
                    if (start == '아' && after == '코' && InSource("アソコ"))
                        return "아소";
                    if (start == '혼' && InSource("昏睡"))
                        return "혼수";
                    if (start is '매' or '미' && InSource("媚薬"))
                        return "미약";
                    if (start == '조' && InSource("調教"))
                        return "조교";
                    if (start == '노' && InSource("奴隷"))
                        return "노예";
                    if (start is '윤' or '륜' or '링' or '리' && InSource("輪姦") && (start is '윤' or '륜' || alone))
                        return "윤간";
                    if (start == '강')
                    {
                        if (after == '마' && InSource("強姦魔"))
                            return "강간";
                        if (InSource("強制") && !InSource("強姦"))
                            return "강제";
                        if (InSource("強姦") && !InSource("強制"))
                            return "강간";
                    }
                    if (start != '치')
                        return m.Value;
                    if (!alone && !InSource("痴漢") && !Contexts.Any(p => prefix.EndsWith(p, StringComparison.Ordinal)))
                        return m.Value;
                    if (after == '한' && !InSource("痴漢"))
                        return "치";
                    if (after is '하' or '해' or '한' or '당' && InSource("痴漢"))
                        return "추행";
                    if (Syllable(after) && !"에의를을은는이가와과도만로으라였더인지사마중남해하한후피행전집대물극범단".Contains(after) && !InSource("痴漢"))
                        return m.Value;
                    if (Letter(after) && !char.IsDigit(after) && !InSource("痴漢"))
                        return m.Value;
                    if (Space(after) && !alone && !InSource("痴漢") && m.Groups["hole"].Value.Length > 1)
                        return m.Value;
                    return "치한";
                }
                var fixedWord = Resolve();
                if (fixedWord == m.Value)
                    return fixedWord;
                string post = m.Groups["post"].Value;
                if (fixedWord is "치한" or "윤간" or "강간" or "미약" &&
                   (end + 1 >= raw.Length || !Syllable(raw[end + 1]) || post == "였" || post == "라" && raw[end + 1] == '는'))
                    post = post switch
                    {
                        "를" => "을",
                        "는" => "은",
                        "가" => "이",
                        "와" => "과",
                        "로" => "으로",
                        "라" => "이라",
                        "였" => "이었",
                        _ => post
                    };
                return fixedWord + post + tail;
            });
        }
        catch (RegexMatchTimeoutException) { return raw; }
    }
}

