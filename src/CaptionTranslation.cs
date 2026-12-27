using System.Text.RegularExpressions;

namespace MoaPlay;

// Helpers for timed dialogue only. Catalog names, descriptions and genres must
// never inherit a previous item's dialogue, line wrapping or speaker.
internal static class CaptionTranslation
{
    internal const string Divider = "⟦1⟧";
    static readonly Regex Formatting = new(@"</?(?:i|b|u|font|c|v|ruby|rt)(?:\b[^>]*)?>|\{\\[^}]*\}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex Spaces = new(@"\s+", RegexOptions.NonBacktracking);
    static readonly Regex Digits = new(@"\d+", RegexOptions.NonBacktracking);
    static readonly Regex Repeating = new(@"(.{3,28})\1{3,}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(80));
    static readonly Regex Labels = new(@"^(?:한국어(?: 번역)?|번역(?:문| 결과)?|Korean(?: translation)?|Translation)\s*[:：]\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string Clean(string raw) => Spaces.Replace(Formatting.Replace(raw, ""), " ").Trim();
    internal static bool Hangul(char c) => c is >= '가' and <= '힣' or >= 'ㄱ' and <= 'ㅣ';
    internal static bool Needs(string s) => s.Any(c => char.IsLetter(c) && !Hangul(c));

    internal static string Safe(string s) => s.Replace("<|", "〈|").Replace("|>", "|〉")
        .Replace("<｜", "〈｜").Replace("｜>", "｜〉").Replace("<ko>", "〈ko〉");
    internal static string Output(string s)
    {
        int marker = s.IndexOf("<|", StringComparison.Ordinal);
        if (marker >= 0) s = s[..marker];
        marker = s.IndexOf("<｜", StringComparison.Ordinal);
        if (marker >= 0) s = s[..marker];
        s = s.Trim();
        if (s.StartsWith("<ko>", StringComparison.Ordinal)) s = s[4..].TrimStart();
        if (s.EndsWith("<ko>", StringComparison.Ordinal)) s = s[..^4].TrimEnd();
        return Labels.Replace(s, "").Trim();
    }

    internal static bool Usable(string original, string translation, string previous = "")
    {
        if (translation.Length == 0 || translation.Length > Math.Max(original.Length * 4 + 12, 54) ||
            !translation.Any(Hangul) || translation.Contains("⟦") || translation.Contains("⟧") ||
            translation.Contains("-->") || translation.Contains("<ko>") || translation.Contains("**") ||
            translation.Contains("Translate the", StringComparison.OrdinalIgnoreCase) ||
            translation.Contains("Previous line", StringComparison.OrdinalIgnoreCase) ||
            translation.Contains("번역 결과:") || translation.Contains("한국어 번역:") ||
            translation.Any(c => c is >= '\u3041' and <= '\u3096' or >= '\u30A1' and <= '\u30FA' or '\uFFFD')) return false;
        // Do not allow a response to silently lose an ID, year or clock value.
        if (original.Any(char.IsDigit))
        {
            static string Numeric(string value) => value.Normalize(System.Text.NormalizationForm.FormKC).Replace(",", "");
            string normalized = Numeric(translation);
            foreach (Match m in Digits.Matches(Numeric(original)))
                if (m.Length >= 2 && !normalized.Contains(m.Value, StringComparison.Ordinal)) return false;
        }
        if (previous.Length > 0)
        {
            if (DetachedParticle(translation) || translation.Contains('\n') || translation.Length > original.Length * 2 + 8 ||
                previous.Length >= 5 && translation.Contains(previous, StringComparison.Ordinal)) return false;
            if (original.Length <= 5 && translation.Length > 6 &&
                previous.Split(' ').Any(w => w.Length >= 3 && translation.Contains(w, StringComparison.Ordinal))) return false;
            if (original.Count(IsEnd) <= 1 && translation.Count(IsEnd) > 1) return false;
        }
        try { return !Repeating.IsMatch(translation) || Repeating.IsMatch(original); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    static bool IsEnd(char c) => "。！？!?.…".Contains(c);

    // A separator can strand a Korean particle at the front of the next
    // subtitle. Retry the source lines instead of guessing where it belongs.
    static bool DetachedParticle(string s)
    {
        int space = s.IndexOf(' ');
        return space is >= 1 and <= 3 && s[..space] is
            "은" or "는" or "을" or "를" or "에" or "에서" or "에서는" or "에게" or "에게는" or "으로" or "으로는" or "로" or "에는";
    }
    internal static bool UseContext(string text)
    {
        if (text.Length is 0 or > 100 || "-–—【（([♪♫".Contains(text[0])) return false;
        string answer = text.TrimEnd('。', '！', '!', '.', '…', '？', '?', '、', ',').ToLowerInvariant();
        // A stand-alone acknowledgement is particularly prone to attracting
        // invented objects and quantities from the preceding request.
        return answer is not ("はい" or "ええ" or "うん" or "いいえ" or "いや" or "ううん" or "了解" or
            "yes" or "no" or "ok" or "okay" or "yeah" or "嗯" or "好的" or "是" or "不是");
    }
    internal static bool Adjacent(Cue first, Cue second, double gap) =>
        second.Start - first.End >= -.04 && second.Start - first.End <= gap &&
        first.Text.IndexOfAny(['\n', '♪', '♫', '⟦', '⟧']) < 0 && second.Text.IndexOfAny(['\n', '♪', '♫', '⟦', '⟧']) < 0;

    internal static bool Joins(string first, string second, string lang)
    {
        if (first.Length is < 2 or > 85 || second.Length is < 2 or > 85 ||
            !Needs(first) || !Needs(second) || IsEnd(first[^1]) ||
            "-–—「『【（([\"“".Contains(second[0]) || "-–—【（([".Contains(first[0])) return false;
        if ("，,、".Contains(first[^1])) return true;
        if (lang == "ja")
            return "がはをとにへでてもやの".Contains(first[^1]) ||
                first.EndsWith("から", StringComparison.Ordinal) || first.EndsWith("けど", StringComparison.Ordinal);
        return lang == "en" && char.IsAsciiLetterLower(second[0]);
    }

    internal static bool Pair(string raw, string a, string b, out string first, out string second)
    {
        first = second = "";
        var pair = raw.Split(Divider, StringSplitOptions.TrimEntries);
        if (pair.Length != 2 || DetachedParticle(pair[1]) || !Usable(a, pair[0]) || !Usable(b, pair[1]) ||
            pair[0] == pair[1] && a != b || pair.Any(p => p.Contains('\n'))) return false;
        first = pair[0];
        second = pair[1];
        return true;
    }

    internal static string Wrap(string s)
    {
        if (s.Length < 29 || s.Contains('\n')) return s;
        int middle = s.Length / 2, pos = -1;
        for (int i = 1; i < s.Length - 1; i++)
            if (s[i] == ' ' && Math.Abs(i - middle) < Math.Min(12, Math.Abs(pos - middle))) pos = i;
        return pos > 0 ? s[..pos] + "\n" + s[(pos + 1)..] : s;
    }

    internal static IEnumerable<string> Pieces(string text)
    {
        int index = 0;
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        while (index < starts.Length)
        {
            int next = Math.Min(index + 200, starts.Length);
            if (next < starts.Length)
            {
                int boundary = next;
                while (boundary > index + 100 && !"。！？.!? 、，,".Contains(text[starts[boundary] - 1])) boundary--;
                if (boundary > index + 100) next = boundary;
            }
            var piece = text[starts[index]..(next < starts.Length ? starts[next] : text.Length)].Trim();
            if (piece.Length > 0) yield return piece;
            index = next;
        }
    }
}
