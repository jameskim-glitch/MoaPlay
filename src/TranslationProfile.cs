using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

internal sealed record TranslationStyle(bool Learn = false, int Tone = 0, int Wording = 0)
{
    internal bool Default => Tone == 0 && Wording == 0;
    internal string Instruction => (Tone switch
    {
        1 => "Prefer polite Korean speech. ", 2 => "Prefer casual Korean speech. ", _ => ""
    }) + (Wording switch
    {
        1 => "Use idiomatic conversational Korean. ", 2 => "Stay close to the source wording and preserve details. ", _ => ""
    });
}

internal sealed record ChoiceRate(int Seen, int Picked);
internal sealed record Correction(string Source, string Preferred, int Count);
internal sealed class SelectionHistory
{
    public Dictionary<string, ChoiceRate> Counts { get; init; } = new();
    public List<Correction> Expressions { get; init; } = [];
    internal ChoiceRate Rate(int group, TranslationMode model) => Counts.GetValueOrDefault($"{group}/{(int)model}") ?? new(0, 0);
    internal void Add(int group, TranslationMode selected, IEnumerable<TranslationMode> shown)
    {
        foreach (var m in shown.Append(selected).Distinct())
        {
            var rate = Rate(group, m);
            Counts[$"{group}/{(int)m}"] = new(rate.Seen + 1, rate.Picked + (m == selected ? 1 : 0));
        }
    }
    internal void Remember(string source, string preferred)
    {
        string a = Clean(source), b = Clean(preferred);
        if (a.Length is < 2 or > 60 || b.Length is < 2 or > 60 || !Needs(a) || !b.Any(Hangul)) return;
        var previous = Expressions.FirstOrDefault(x => x.Source == a && x.Preferred == b);
        if (previous != null) Expressions.Remove(previous);
        Expressions.Insert(0, new(a, b, (previous?.Count ?? 0) + 1));
        if (Expressions.Count > 400) Expressions.RemoveAt(Expressions.Count - 1);
    }
}

internal sealed record TranslationProfile(TranslationStyle Style, SelectionHistory History)
{
    internal static readonly string[] Kinds = ["일상 대화", "긴 설명", "존댓말·격식", "짧은 감탄사"];
    internal static int Group(string phrase)
    {
        string text = Clean(phrase);
        if (text.Contains("です") || text.Contains("ます") || text.Contains("下さい") || text.Contains("ください") ||
            text.Contains("ございます") || text.Contains("please", StringComparison.OrdinalIgnoreCase)) return 2;
        if (text.Length >= 26) return 1;
        return text.Count(char.IsLetterOrDigit) <= 4 ? 3 : 0;
    }
    internal static TranslationMode? Model(string label)
    {
        foreach (var mode in CaptionModels.CompareModes)
            if (label.Contains(CaptionModels.Name(mode), StringComparison.Ordinal)) return mode;
        return null;
    }

    internal TranslationMode? Recommend(int group)
    {
        if (!Style.Learn) return null;
        var rates = CaptionModels.CompareModes.Select(m => (Mode: m, Rate: History.Rate(group, m)))
            .Where(p => p.Rate.Picked >= 2).OrderByDescending(p => (p.Rate.Picked + 1d) / (p.Rate.Seen + 2)).ToList();
        static double ScoreRate(ChoiceRate r) => (r.Picked + 1d) / (r.Seen + 2d);
        if (rates.Count == 0 || rates.Count > 1 && ScoreRate(rates[0].Rate) == ScoreRate(rates[1].Rate)) return null;
        return rates[0].Mode;
    }

    // At most six preference points, always below a tone, length, glossary
    // or structural warning. Do not let a favourite model override safety checks.
    internal int Score(string source, string text, string name)
    {
        int points = 0;
        if (Style.Learn && Model(name) is { } model && Recommend(Group(source)) == model) points += 3;
        int tone = SubtitleChecks.Tone(text);
        if (Style.Tone == 1 && tone == 1 || Style.Tone == 2 && tone == -1) points += 2;
        int src = Clean(source).Count(char.IsLetterOrDigit);
        int length = Clean(text).Count(char.IsLetterOrDigit);
        if (src >= 6 && (Style.Wording == 1 && length >= src * .45 && length < src * .9 ||
            Style.Wording == 2 && Math.Abs(src - length) <= src * .2)) points += 1;
        return points;
    }
}
