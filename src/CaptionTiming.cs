namespace MoaPlay;

internal readonly record struct SpeechPause(double Start, double End)
{
    internal double Middle => (Start + End) / 2;
}

internal static class CaptionTiming
{
    const int Frame = 320; // 20 milliseconds of mono PCM at 16 kHz

    // Without Silero, a steady hum or hiss can turn into a confident sentence.
    // Match only very quiet, nearly constant energy across every 100 ms block.
    // A single voiced block keeps the entire window, regardless of its words.
    internal static bool Stationary(ReadOnlySpan<float> samples)
    {
        if (!samples.ContainsAnyExcept(0f)) return true;
        if (samples.Length < Frame * 50) return false;
        double min = double.MaxValue, max = 0;
        const int block = Frame * 5;
        for (int i = 0; i + block <= samples.Length; i += block)
        {
            double sum = 0;
            foreach (float sample in samples.Slice(i, block)) sum += sample * sample;
            min = Math.Min(min, sum);
            max = Math.Max(max, sum);
            if (max > block * .012 * .012 || max > min * 1.42) return false;
        }
        foreach (float tail in samples[(samples.Length / block * block)..])
            if (Math.Abs(tail) > .03f) return false;
        return true;
    }

    // Work only on the worker's disposable PCM copy. The next window reuses
    // undecoded bytes, so a boundary is never amplified twice.
    internal static List<SpeechPause> Prepare(float[] samples, double origin)
    {
        int count = (samples.Length + Frame - 1) / Frame;
        if (count == 0) return [];
        var energy = new double[count];
        for (int i = 0; i < count; i++)
        {
            double sum = 0;
            int end = Math.Min(samples.Length, (i + 1) * Frame);
            for (int j = i * Frame; j < end; j++)
            {
                float value = samples[j];
                if (!float.IsFinite(value)) samples[j] = value = 0;
                sum += value * value;
            }
            energy[i] = Math.Sqrt(sum / (end - i * Frame));
        }
        double floor = energy.Order().ElementAt(count / 8);
        double threshold = Math.Clamp(floor * 2.2, .00045, .012);
        var pauses = new List<SpeechPause>();
        int quiet = 0;
        double gain = 1;
        for (int i = 0; i < count; i++)
        {
            if (energy[i] < threshold) quiet++;
            else
            {
                if (quiet >= 12) pauses.Add(new(origin + (i - quiet) * .02, origin + i * .02));
                quiet = 0;
            }
            // The loudest nearby frame sets a smooth, bounded gain. Avoid lifting
            // a constant noise floor or clipping normal speech after a quiet line.
            double strongest = 0;
            for (int j = Math.Max(0, i - 18); j <= Math.Min(i + 18, count - 1); j++)
                strongest = Math.Max(strongest, energy[j]);
            double target = strongest > Math.Max(.0007, floor * 3.5) ? Math.Clamp(.048 / strongest, 1, 16) : 1;
            double next = target < gain ? Math.Max(target, gain * .68) : Math.Min(target, gain * 1.4);
            if (gain != 1 || next != 1)
            {
                int end = Math.Min(samples.Length, (i + 1) * Frame);
                for (int k = i * Frame; k < end; k++)
                {
                    double g = gain + (next - gain) * (k - i * Frame) / Frame;
                    samples[k] = Math.Clamp((float)(samples[k] * g), -.99f, .99f);
                }
            }
            gain = next;
        }
        if (quiet >= 12) pauses.Add(new(origin + (count - quiet) * .02, origin + samples.Length / 16000d));
        return pauses;
    }

    internal static (double Start, double End) Align(double start, double end, double limit, IReadOnlyList<SpeechPause> gaps)
    {
        // Whisper can assign silence between speakers to either line. Move a
        // boundary only when a measured pause actually touches the estimate.
        double from = start, to = end;
        foreach (var p in gaps)
        {
            if (start >= p.Start - .10 && start < p.End - .12 && end >= p.End + .15)
                from = Math.Max(from, p.End - .09);
            if (end >= p.Start - .22 && end < p.End && p.Start > from + .15)
                to = Math.Min(limit, Math.Min(p.End, p.Start + .18));
        }
        return to > from + .13 ? (from, to) : (start, end);
    }

    static bool Stop(string s, int end)
    {
        char ch = s[end - 1];
        if ("。！？!?…".Contains(ch))
            return end == s.Length || !"。！？!?…」』”’）】".Contains(s[end]);
        if (ch != '.' || end < s.Length && !char.IsWhiteSpace(s[end])) return false;
        int start = s.LastIndexOf(' ', end - 1) + 1;
        string word = s[start..end].ToLowerInvariant();
        return word is not ("dr." or "mr." or "mrs." or "ms." or "prof." or "e.g." or "i.e.") &&
            !(word.Length == 2 && char.IsAsciiLetter(word[0]));
    }

    // Split at a sentence terminator or at a nearby space/comma before a long
    // line. Always advance by a whole text element, including joined emoji.
    internal static IEnumerable<int> Boundaries(string text)
    {
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        int first = 0, soft = -1;
        for (int i = 1; i < starts.Length; i++)
        {
            int end = starts[i];
            char ch = text[end - 1];
            bool terminal = Stop(text, end) || ("」』”’）】".Contains(ch) && end > 1 && "。！？!?…".Contains(text[end - 2]));
            if ("、,，;；:：".Contains(ch) || char.IsWhiteSpace(ch)) soft = i;
            int count = i - first;
            if (!terminal && count < 42 && !(count >= 28 && soft == i && !char.IsWhiteSpace(ch))) continue;
            int cut = !terminal && soft >= first + 20 ? soft : i;
            if (!terminal && starts.Length - cut < 5) continue;
            if (cut > first) yield return starts[cut];
            first = cut;
        }
    }

    internal static IEnumerable<Cue> Divide(Cue source, IReadOnlyList<SpeechPause> pauses)
    {
        string text = source.Text.Trim();
        double length = source.End - source.Start;
        if (length < 1.42 || text.Length < 3) { yield return source; yield break; }
        double begin = source.Start;
        int first = 0;
        foreach (int offset in Boundaries(text))
        {
            string line = text[first..offset].Trim();
            if (line.Length == 0 || !line.Any(char.IsLetterOrDigit) && !line.Any(char.IsSurrogate)) continue;
            double expected = source.Start + length * offset / text.Length;
            double best = Math.Min(1.12, .42 + length * .12);
            SpeechPause? match = null;
            foreach (var p in pauses)
            {
                if (p.Start < begin + .1 || p.End > source.End - .1 ||
                    p.Middle < begin + .38 || p.Middle > source.End - .38) continue;
                double error = Math.Abs(expected - p.Middle);
                if (error < best) { match = p; best = error; }
            }
            double cut = expected, next = cut;
            if (match is { } gap)
            {
                cut = Math.Clamp(gap.Start + .26, begin + .72, Math.Max(begin + .72, gap.End - .08));
                next = Math.Max(cut, gap.End - .08);
            }
            if (cut - begin < .70 || source.End - next < (match.HasValue ? .40 : .70)) continue;
            yield return new(begin, Math.Round(cut, 3), line);
            first = offset;
            begin = Math.Round(next, 3);
        }
        if (first < text.Length && !string.IsNullOrWhiteSpace(text[first..]))
            yield return new(begin, source.End, text[first..].Trim());
    }

    internal static void Finish(List<Cue> cues, double start, double end)
    {
        // Give short replies time to read, borrowing only unoccupied space.
        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            double limit = i + 1 < cues.Count ? cues[i + 1].Start : end;
            double to = Math.Min(limit, Math.Max(c.End + .08, c.Start + .82));
            double from = Math.Max(i == 0 ? start : cues[i - 1].End, Math.Min(c.Start, Math.Max(c.Start - .22, to - .82)));
            if (to > from) cues[i] = c with { Start = Math.Round(from, 3), End = Math.Round(to, 3) };
        }
    }
}
