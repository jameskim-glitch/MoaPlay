using System.Text;
using System.Text.RegularExpressions;
using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

[Flags]
internal enum ReviewIssue
{
    None = 0, Original = 1, Repeat = 2, Numbers = 4, Explanation = 8,
    Tone = 16, Length = 32, Difference = 64, Ambiguous = 128
}

// These are review hints, never a reason to discard a translation. Even a
// faithfully translated number or a change of speaker can trigger a hint.
internal static class SubtitleChecks
{
    internal static readonly (ReviewIssue Flag, string Name, string Help)[] Reasons =
    [
        (ReviewIssue.Original, "원문 남음", "원문이 같거나 외국어가 남아 있습니다. 이름이나 지명일 수도 있습니다."),
        (ReviewIssue.Numbers, "숫자 차이", "원문과 번역의 숫자가 다릅니다. 한글로 풀어 쓴 숫자도 확인해 주세요."),
        (ReviewIssue.Repeat, "반복", "같은 표현이 여러 번 나오거나 서로 다른 원문이 같은 번역으로 반복됩니다."),
        (ReviewIssue.Explanation, "설명·기호", "번역 안내, 설명, 시간 표시나 모델의 제어 문자가 섞였을 수 있습니다."),
        (ReviewIssue.Length, "읽기 빠듯함", "표시 시간에 비해 글자가 많거나 줄이 너무 깁니다."),
        (ReviewIssue.Tone, "말투 변화", "앞뒤 대사 사이에서 존댓말과 반말이 바뀝니다. 화자가 바뀌었는지 확인하세요."),
        (ReviewIssue.Ambiguous, "중의적 답변", "제안 뒤의 짧은 답변은 수락과 거절 양쪽으로 해석될 수 있습니다."),
        (ReviewIssue.Difference, "번역 차이", "같은 원문의 번역끼리 부정 표현, 숫자 또는 어휘가 크게 다릅니다. 뜻이 같은 의역일 수도 있습니다.")
    ];
    internal static string Describe(ReviewIssue issues, bool detail = false) =>
        string.Join(detail ? "\n" : " · ", Reasons.Where(r => (issues & r.Flag) != 0).Select(r => detail ? r.Help : r.Name));
    const RegexOptions Simple = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    static readonly Regex Number = new(@"[0-9]+(?:[.][0-9]+)?", Simple);
    static readonly Regex Hint = new(@"(?:^|\s)(?:한국어 번역|번역(?:문| 결과)?|해설|설명|참고|역주|translation|note|context)\s*[:：]|<\||<｜|<tgt>|<prev>|<next>|⟦|⟧|-->|�|(?:출력|번역)하겠습니다|(?:이라는|라는) 뜻입니다",
        Simple | RegexOptions.IgnoreCase);
    static readonly Regex Loop = new(@"(.{3,24}?)\1{2,}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(40));
    static readonly Regex Negative = new(@"(?:^|\s)(?:안 |못 |아니|싫|없|말아|마세요|괜찮지 않)|(?:지\s?않|지\s?마|없어|없습|없다|안 돼|안돼|아닙|아냐)", Simple);
    static readonly Regex Offer = new(@"(いかが|ましょうか|ますか|どう[？?で]|要る[?？]|どうぞ|要ります|にする[？?])", Simple);
    static readonly Regex Answer = new(@"^(あ[、,]?)?(いいです|結構です|大丈夫です|いいよ|結構だよ)[。！!…、,.]*$", Simple);
    static readonly Regex Polite = new(@"(?:요|습니다|입니다|습니까|세요|십시오|합니다|됩니다|갑니다|드립니다|죠)$", Simple);
    static readonly Regex Casual = new(@"(?:했어|있어|없어|할게|갈게|할까|할래|됐어|아니야|야|하자|가자|말자|구나|잖아|어라|해라|거든|같아|좋아|해|줘|가봐|보자|몰라|알았어)$", Simple);

    static string Key(string text) => new(text.Where(char.IsLetterOrDigit).ToArray());
    static bool OtherScript(char c) => c is >= '\u3041' and <= '\u3096' or >= '\u30a1' and <= '\u30fa' or >= '\u4e00' and <= '\u9fff';
    static string[] Numbers(string text) => Number.Matches(text.Normalize(NormalizationForm.FormKC).Replace(",", ""))
        .Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
    static bool DifferentNumbers(string a, string b) => (a.Any(char.IsDigit) || b.Any(char.IsDigit)) &&
        !Numbers(a).SequenceEqual(Numbers(b));

    static bool Loops(string key)
    {
        if (key.Length < 9) return false;
        try { return Loop.IsMatch(key.Length > 1024 ? key[..1024] : key); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    internal static bool Diverges(string first, string second)
    {
        string a = Clean(first), b = Clean(second);
        if (a == b || !a.Any(Hangul) || !b.Any(Hangul)) return false;
        if (DifferentNumbers(a, b) || Negative.IsMatch(a) != Negative.IsMatch(b)) return true;
        string left = Key(a), right = Key(b);
        if (Math.Min(left.Length, right.Length) < 6 || left == right) return false;
        // Compare pairs of neighbouring characters, so spacing alone is ignored.
        var pairs = new HashSet<int>();
        static int PairAt(string s, int i) => s[i - 1] << 16 | s[i];
        for (int i = 1; i < left.Length; i++) pairs.Add(PairAt(left, i));
        int shared = 0;
        for (int i = 1; i < right.Length; i++) if (pairs.Remove(PairAt(right, i))) shared++;
        return shared * 10 < Math.Min(left.Length, right.Length) - 1;
    }

    internal static ReviewIssue Inspect(Cue source, Cue target)
    {
        var issues = ReviewIssue.None;
        string text = Clean(target.Text), original = Clean(source.Text);
        var key = Key(text);
        if (Needs(original) && (text.Length == 0 || key == Key(original) || text.Any(OtherScript) ||
            !text.Any(Hangul) && Needs(text))) issues |= ReviewIssue.Original;
        if (DifferentNumbers(original, text)) issues |= ReviewIssue.Numbers;
        if (Hint.IsMatch(text) && !Hint.IsMatch(original)) issues |= ReviewIssue.Explanation;
        if (Loops(key) && !Loops(Key(original))) issues |= ReviewIssue.Repeat;
        int chars = text.Count(c => !char.IsWhiteSpace(c));
        if (chars > 54 || chars >= 14 && chars > 12 * (target.End - target.Start) || target.Text.Count(c => c == '\n') > 1)
            issues |= ReviewIssue.Length;
        return issues;
    }

    internal static int Tone(string text)
    {
        string line = text.TrimEnd('!', '?', '。', '.', '…', '！', '？', '"', '”', '\'', '」', ' ');
        return Polite.IsMatch(line) ? 1 : Casual.IsMatch(line) ? -1 : 0;
    }
    internal static ReviewIssue[] Scan(Cue[] source, Cue[] current, CancellationToken ct = default)
    {
        if (!CaptionTasks.SameTimes(source, current))
            throw new InvalidDataException("원문과 번역의 줄 수 또는 시각이 다릅니다. 같은 원문으로 만든 자막을 골라 주세요.");
        var issues = new ReviewIssue[current.Length];
        var tones = new int[current.Length];
        var keys = new string[current.Length];
        bool Close(int i) => current[i].Start - current[i - 1].End is >= -.04 and < 3 &&
            !current[i].Text.Contains("♪") && !current[i - 1].Text.Contains("♪");
        for (int i = 0; i < current.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var ko = Clean(current[i].Text);
            issues[i] = Inspect(source[i], current[i]);
            keys[i] = Key(ko);
            tones[i] = Tone(ko);
            if (i < 1 || !Close(i)) continue;
            if (Answer.IsMatch(Clean(source[i].Text)) && Offer.IsMatch(Clean(source[i - 1].Text)))
                issues[i] |= ReviewIssue.Ambiguous;
            if (i < 2 || !Close(i - 1)) continue;
            if (tones[i] != 0 && tones[i] == tones[i - 2] && tones[i] == -tones[i - 1])
                issues[i - 1] |= ReviewIssue.Tone;
            if (keys[i].Length >= 4 && keys[i] == keys[i - 1] && keys[i] == keys[i - 2] &&
                (Key(source[i].Text) != Key(source[i - 1].Text) || Key(source[i].Text) != Key(source[i - 2].Text)))
                for (int n = i - 2; n <= i; n++) issues[n] |= ReviewIssue.Repeat;
        }
        return issues;
    }
}
