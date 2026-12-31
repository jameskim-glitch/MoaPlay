using System.Text;
using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

public sealed record TranslationTerm(string Source, string Preferred, string Existing = "");

internal sealed class TranslationTerms
{
    internal const int Limit = 1000;
    readonly Dictionary<char, TranslationTerm[]> byInitial;
    internal static readonly TranslationTerms Empty = new([]);
    internal TranslationTerms(IReadOnlyList<TranslationTerm> entries)
    {
        if (entries == null || entries.Count > Limit)
            throw new InvalidDataException($"번역 사전은 {Limit:N0}개까지 저장할 수 있습니다.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry == null || !Valid(entry.Source) || !Valid(entry.Preferred) ||
                entry.Existing != "" && !Valid(entry.Existing) || !entry.Preferred.Any(Hangul))
                throw new InvalidDataException("원문과 한국어 표현을 한 줄로 입력하세요. 각 칸은 최대 100자입니다.");
            if (!keys.Add(Key(entry.Source))) throw new InvalidDataException("같은 원문이 이미 있습니다. 기존 항목을 수정하세요.");
        }
        byInitial = entries.Select(e => e with { Source = Key(e.Source) }).GroupBy(e => e.Source[0])
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Source.Length).ToArray());
    }

    static bool Valid(string value) => value is { Length: > 0 and <= 100 } && value == value.Trim()
        && value.Any(char.IsLetterOrDigit) && !value.Any(char.IsControl)
        && !value.Contains("-->") && !value.Contains('<') && !value.Contains('>') && !value.Contains('\uFFFD');
    static string Key(string value) => value.Normalize(NormalizationForm.FormKC).Trim();
    static bool Latin(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
    static bool Boundary(string text, int pos, string part) =>
        (pos == 0 || !Latin(part[0]) || !Latin(text[pos - 1])) &&
        (pos + part.Length == text.Length || !Latin(part[^1]) || !Latin(text[pos + part.Length]));

    internal TranslationTerm[] Matches(string source)
    {
        if (byInitial.Count == 0) return [];
        string text = Key(Clean(source));
        var matches = new List<TranslationTerm>();
        for (int i = 0; i < text.Length; i++)
        {
            if (!byInitial.TryGetValue(text[i], out var terms)) continue;
            foreach (var term in terms)
            {
                if (!text.AsSpan(i).StartsWith(term.Source, StringComparison.Ordinal) || !Boundary(text, i, term.Source)) continue;
                if (!matches.Contains(term)) matches.Add(term);
                i += term.Source.Length - 1;
                break;
            }
        }
        return [.. matches];
    }

    static string WithoutEnd(string s) => s.TrimEnd('。', '.', '！', '!', '？', '?', '…', '、', ',', ' ');
    static bool IsWord(string s, int from, int length) =>
        (from == 0 || !char.IsLetterOrDigit(s[from - 1])) &&
        (from + length == s.Length || !char.IsLetterOrDigit(s[from + length]));

    // A stand-alone source phrase may replace the complete utterance. In a
    // sentence require both a source match and a unique, bounded Korean match.
    // Never run replacements on the output of another rule.
    internal static string? Suggest(string source, string current, IReadOnlyList<TranslationTerm> matches)
    {
        if (matches.Count == 0 || current.Contains("-->") || current.Contains('<') || current.Contains('{')) return null;
        string original = Key(Clean(source));
        var edits = new List<(int At, int Length, string Replacement)>();
        foreach (var term in matches)
        {
            if (term.Existing == "" && WithoutEnd(Key(Clean(current))) == WithoutEnd(Key(term.Preferred))) continue;
            if (term.Existing == "")
            {
                if (WithoutEnd(original) != WithoutEnd(term.Source) || matches.Count != 1 ||
                    current.ReplaceLineEndings("\n").Split('\n').Count(l => l.TrimStart().StartsWith('-')) > 1) continue;
                string suffix = term.Preferred == WithoutEnd(term.Preferred) ? original[WithoutEnd(original).Length..] : "";
                return term.Preferred + suffix.Replace('。', '.').Replace('、', ',');
            }
            int at = current.IndexOf(term.Existing, StringComparison.Ordinal);
            if (at < 0 || current.LastIndexOf(term.Existing, StringComparison.Ordinal) != at ||
                !IsWord(current, at, term.Existing.Length) ||
                original.IndexOf(term.Source, StringComparison.Ordinal) != original.LastIndexOf(term.Source, StringComparison.Ordinal)) continue;
            if (edits.Any(e => e.At < at + term.Existing.Length && e.At + e.Length > at)) return null;
            edits.Add((at, term.Existing.Length, term.Preferred));
        }
        if (edits.Count == 0) return null;
        var result = new StringBuilder(current);
        foreach (var edit in edits.OrderByDescending(e => e.At))
            result.Remove(edit.At, edit.Length).Insert(edit.At, edit.Replacement);
        return result.ToString();
    }

    internal (Cue[]? Copy, int Changed) Apply(Cue[] source, IReadOnlyList<Cue> current, CancellationToken ct)
    {
        if (byInitial.Count == 0) return (null, 0);
        Cue[]? copy = null;
        int changes = 0;
        for (int i = 0; i < source.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string? text = Suggest(source[i].Text, current[i].Text, Matches(source[i].Text));
            if (text == null || text == current[i].Text || !text.Any(Hangul)) continue;
            var revised = current[i] with { Text = text };
            var issues = SubtitleChecks.Inspect(source[i], revised);
            if ((issues & (ReviewIssue.Numbers | ReviewIssue.Explanation | ReviewIssue.Repeat | ReviewIssue.Original)) != 0) continue;
            copy ??= current.ToArray();
            copy[i] = revised;
            changes++;
        }
        return (copy, changes);
    }
}
