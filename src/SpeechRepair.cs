using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

internal sealed record SpeechSpot(int Index, double Start, double End, string Reason, bool Certain);
internal sealed record SpeechChange(SpeechSpot Spot, Cue Proposal, bool Suggested);
internal sealed record RepairResult(Cue[] Source, int[] OldRows, int[] Changed, RepairLine[] Details);

internal static class SpeechRepair
{
    // Estimate interference only when nearby *non-speech* frames are nearly
    // as loud as speech. A loud voice alone is not evidence of background noise.
    internal static SpeechPause[] Background(float[] pcm, double origin, SpeechPause[] voice)
    {
        if (voice.Length == 0) return [];
        List<(double At, double Power)> ambient = [], dialogue = [];
        int index = 0;
        for (int from = 0; from + 3200 <= pcm.Length; from += 3200)
        {
            double at = origin + (from + 1600) / 16000d;
            while (index < voice.Length && voice[index].End < at) index++;
            double sum = 0;
            for (int n = from; n < from + 3200; n += 4) sum += pcm[n] * pcm[n];
            (index < voice.Length && voice[index].Start <= at ? dialogue : ambient).Add((at, Math.Sqrt(sum / 800)));
        }
        List<SpeechPause> noisy = [];
        foreach (var span in voice)
        {
            var around = ambient.Where(f => f.At >= span.Start - 2.5 && f.At <= span.End + 2.5)
                .Select(f => f.Power).Order().ToArray();
            if (around.Length < 3) continue;
            double floor = around[around.Length / 2];
            var peak = dialogue.Where(f => f.At >= span.Start && f.At <= span.End).Select(f => f.Power).DefaultIfEmpty().Average();
            if (floor > .022 && floor > peak * .58) noisy.Add(span);
        }
        return [.. noisy];
    }

    static bool Odd(string text, string language)
    {
        if (text.Contains('�') || text.Contains("[BLANK_AUDIO]") || text.Contains("ご視聴ありがとうございました") ||
            text.Contains("字幕提供") || text.Contains("字幕制作")) return true;
        string key = string.Concat(text.Where(char.IsLetter));
        if (key.Length >= 6 && key.Distinct().Count() <= 2) return true;
        return language == "ja" && key.Length >= 10 && !key.Any(c => c is >= 'ぁ' and <= 'ヿ') &&
            (key.Any(Hangul) || key.All(c => char.IsAsciiLetter(c) || c is >= '一' and <= '龥'));
    }

    internal static List<SpeechSpot> Inspect(Cue[] source, IReadOnlyList<SpeechWindow> windows, string lang, double shift = 0)
    {
        var spots = new List<SpeechSpot>();
        var texts = source.Select(c => Clean(c.Text)).ToArray();
        var noise = windows.SelectMany(w => w.Noise).OrderBy(n => n.Start).ToArray();
        int noisy = 0;
        for (int i = 0; i < source.Length; i++)
        {
            var c = source[i];
            double length = c.End - c.Start;
            var reasons = new List<string>();
            if (Odd(texts[i], lang)) reasons.Add("원문 확인");
            if (length < .38 || length > 9 || texts[i].Length > 10 && texts[i].Length > length * 19)
                reasons.Add("대사 길이");
            if (texts[i].Length >= 3 && Enumerable.Range(Math.Max(0, i - 2), Math.Min(i, 2) + 1)
                .Any(start => start + 2 < source.Length && texts[start] == texts[i] && texts[start + 1] == texts[i] &&
                    texts[start + 2] == texts[i] && source[start + 2].End - source[start].Start < 16))
                reasons.Add("비정상 반복");
            bool certain = reasons.Count > 0;
            while (noisy < noise.Length && noise[noisy].End <= c.Start + shift) noisy++;
            if (noisy < noise.Length && noise[noisy].Start < c.End + shift) reasons.Add("큰 배경음 추정");
            if (reasons.Count > 0) spots.Add(new(i, c.Start, c.End, string.Join(" · ", reasons), certain));
        }

        // Subtract captions from each voiced interval. Ignore short breaths
        // and padded boundaries. A missing line is an insertion, never a deletion.
        int next = 0;
        foreach (var segment in windows.SelectMany(w => w.Speech).OrderBy(s => s.Start))
        {
            double a = Math.Max(0, segment.Start - shift), b = segment.End - shift;
            while (next < source.Length && source[next].End <= a) next++;
            void Gap(double left, double right)
            {
                if (right - left >= 1.05) spots.Add(new(-1, left, right, "말소리만 감지", true));
            }
            for (int i = next; i < source.Length && source[i].Start < b; i++)
            {
                Gap(a, Math.Min(source[i].Start, b));
                a = Math.Max(a, source[i].End);
            }
            Gap(a, b);
        }
        return [.. spots.OrderBy(s => s.Start)];
    }

    internal static List<SpeechSpot[]> Groups(IEnumerable<SpeechSpot> spots)
    {
        List<SpeechSpot[]> output = [];
        List<SpeechSpot> group = [];
        foreach (var spot in spots.OrderBy(s => s.Start))
        {
            if (group.Count > 0 && (spot.Start > group[^1].End + 3 || spot.End > group[0].Start + 35))
            {
                output.Add([.. group]);
                group.Clear();
            }
            group.Add(spot);
        }
        if (group.Count > 0) output.Add([.. group]);
        return output;
    }

    internal static IEnumerable<SpeechChange> Propose(Cue[] source, SpeechSpot[] group, List<Cue> recognized, string lang, double shift)
    {
        var taken = new HashSet<int>();
        foreach (var spot in group)
        {
            int i = spot.Index;
            var rows = recognized.Select((cue, n) => (Cue: cue with { Start = cue.Start - shift, End = cue.End - shift }, N: n))
                .Where(x => !taken.Contains(x.N) && Math.Min(spot.End, x.Cue.End) - Math.Max(spot.Start, x.Cue.Start)
                    >= Math.Min(.4, Math.Min(spot.End - spot.Start, x.Cue.End - x.Cue.Start) * .5))
                .Where(x => (x.Cue.Start + x.Cue.End) / 2 >= spot.Start - .1 && (x.Cue.Start + x.Cue.End) / 2 <= spot.End + .1)
                .ToArray();
            if (rows.Length == 0) continue;
            foreach (var row in rows) taken.Add(row.N);
            if (i < 0)
            {
                foreach (var row in rows)
                {
                    var t = row.Cue;
                    var extra = t with { Start = Math.Round(Math.Max(spot.Start, t.Start), 3), End = Math.Round(Math.Min(t.End, spot.End), 3) };
                    if (extra.End - extra.Start < .27 || string.IsNullOrWhiteSpace(t.Text) || Odd(t.Text, lang)) continue;
                    bool nearby = source.Any(c => Math.Abs(c.Start - extra.Start) < 4 && Clean(c.Text) == Clean(extra.Text));
                    yield return new(spot, extra, !nearby && t.Text.Count(char.IsLetter) >= 2 &&
                        (lang != "ja" || t.Text.Any(c => c is >= 'ぁ' and <= 'ヿ' or >= '一' and <= '龥')));
                }
                continue;
            }
            var current = source[i];
            double a = i == 0 ? 0 : source[i - 1].End, b = i + 1 == source.Length ? double.MaxValue : source[i + 1].Start;
            var proposal = new Cue(Math.Round(Math.Max(Math.Max(a, current.Start - .85), rows[0].Cue.Start), 3),
                Math.Round(Math.Min(Math.Min(b, current.End + .85), rows[^1].Cue.End), 3),
                string.Join(" ", rows.Select(t => t.Cue.Text.Trim())));
            if (proposal.End - proposal.Start < .22 || proposal.Text.Length == 0 ||
                Clean(proposal.Text) == Clean(current.Text) && Math.Abs(proposal.Start - current.Start) < .15 &&
                Math.Abs(proposal.End - current.End) < .15) continue;
            bool better = spot.Certain && !Odd(proposal.Text, lang) && proposal.End - proposal.Start is >= .38 and < 9 &&
                (!spot.Reason.Contains("반복") || Clean(proposal.Text) != Clean(current.Text)) &&
                (!current.Text.Any(char.IsDigit) || current.Text.Where(char.IsDigit).SequenceEqual(proposal.Text.Where(char.IsDigit)));
            yield return new(spot, proposal, better);
        }
    }

    // Independent windows can both claim the same instant. Leave both
    // candidates for manual review instead of trimming away a whole line.
    internal static HashSet<SpeechChange> Suggested(Cue[] source, IEnumerable<SpeechChange> choices)
    {
        var sorted = choices.Where(c => c.Suggested).OrderBy(c => c.Proposal.Start).ToArray();
        var safe = sorted.ToHashSet();
        int left = 0, farthest = -1;
        for (int i = 0; i < sorted.Length; i++)
        {
            var change = sorted[i];
            var cue = change.Proposal;
            while (left < source.Length && source[left].End <= cue.Start) left++;
            for (int n = left; n < source.Length && source[n].Start < cue.End; n++)
                if (n != change.Spot.Index && source[n].End > cue.Start) { safe.Remove(change); break; }
            if (farthest >= 0 && sorted[farthest].Proposal.End > cue.Start)
            {
                safe.Remove(sorted[farthest]);
                safe.Remove(change);
            }
            if (farthest < 0 || sorted[farthest].Proposal.End < cue.End) farthest = i;
        }
        return safe;
    }

    internal static RepairResult Apply(Cue[] source, IEnumerable<SpeechChange> chosen)
    {
        var updates = chosen.ToArray();
        var replace = updates.Where(t => t.Spot.Index >= 0).ToDictionary(t => t.Spot.Index);
        List<(Cue Row, int Old, SpeechChange? Change)> items = [];
        for (int i = 0; i < source.Length; i++)
        {
            var change = replace.GetValueOrDefault(i);
            items.Add((change?.Proposal ?? source[i], i, change));
        }
        foreach (var extra in updates.Where(t => t.Spot.Index < 0)) items.Add((extra.Proposal, -1, extra));
        items = [.. items.OrderBy(x => x.Row.Start)];
        List<RepairLine> edits = [];
        var rows = items.Select(x => x.Row).ToArray();
        for (int n = 0; n < rows.Length; n++)
        {
            var item = items[n];
            if (item.Change == null) continue;
            double a = n > 0 ? Math.Max(rows[n - 1].End, rows[n].Start) : rows[n].Start;
            double b = n + 1 < rows.Length ? Math.Min(rows[n].End, rows[n + 1].Start) : rows[n].End;
            if (b - a < .07) throw new InvalidDataException("재인식 후보의 표시 시각이 겹칩니다. 겹친 후보를 해제하세요.");
            rows[n] = rows[n] with { Start = a, End = b };
            edits.Add(new(n, item.Old < 0 ? "" : source[item.Old].Text, item.Row.Text, item.Change.Spot.Reason));
        }
        return new(rows, items.Select(x => x.Old).ToArray(), edits.Where(e => e.Previous != e.Current).Select(e => e.Index).ToArray(), [.. edits]);
    }
}
