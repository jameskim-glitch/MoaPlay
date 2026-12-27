using System.Text.RegularExpressions;
namespace MoaPlay;

internal static class Localize
{
    sealed record Sentence(int Index, bool IsTitle, string Text, bool Translate);
    static IEnumerable<string> Parts(string text)
    {
        foreach (string row in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string s = row;
            while (s.Length > 145)
            {
                int cut = s.LastIndexOfAny(['。', '！', '？', '?', '!', '…', '、', ' '], 144);
                if (cut < 55)
                    cut = 144;
                if (char.IsHighSurrogate(s[cut]))
                    cut--;
                yield return s[..(cut + 1)].Trim();
                s = s[(cut + 1)..].Trim();
            }
            if (s != "")
                yield return s;
        }
    }
    static bool Good(string text, string original) => text.Length > 0 && text.Length <= Math.Max(90, original.Length * 4 + 16) &&
        Regex.IsMatch(text, @"[가-힣]") && !Regex.IsMatch(text, @"<\||^Translate the following|^<ko>|\b(?:assistant|system):", RegexOptions.IgnoreCase) &&
        !Regex.IsMatch(text, @"(.{4,24})\1{4,}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(120));
    public static async Task<WorkInfo[]> Batch(WorkInfo[] input, bool cpu, Action<int> update, CancellationToken ct, bool[]? text = null, bool[]? genres = null, IReadOnlyDictionary<string, string>? corrections = null, Wording? wording = null)
    {
        wording ??= Wording.Default;
        var sentences = new List<Sentence>();
        for (int i = 0; i < input.Length; i++)
        {
            if (text != null && !text[i])
                continue;
            var v = input[i];
            void Add(string original, bool title)
            {
                if (!WorkInfo.Japanese(wording.Clean(original)))
                    return;
                foreach (var x in Parts(wording.Clean(original)))
                    sentences.Add(new(i, title, x, WorkInfo.Japanese(x)));
            }
            if (v.TitleKo == "")
                Add(v.TitleJa, true);
            if (v.PlotKo == "")
                Add(v.PlotJa, false);
        }
        var unresolved = input.Where((v, i) => genres == null || genres[i]).SelectMany(v => v.Genres)
            .Where(g => g.Waiting(corrections)).Select(g => g.Original).Distinct(StringComparer.Ordinal).ToArray();
        var cues = sentences.Where(s => s.Translate).Select(s => s.Text).Concat(unresolved).Select((s, i) => new Cue(i * 2, i * 2 + 1, s)).ToArray();
        if (cues.Length == 0)
            return input;
        // Only text from the remote work record enters the local worker. No media filename is required.
        var rows = await Speech.Run(new SpeechJob("", "ja", cpu, TranslateLines: cues, Translation: TranslationMode.Catalog),
            new Progress<SpeechStatus>(s => update(s.Percent)), ct);
        ct.ThrowIfCancellationRequested();
        if (rows.Count != cues.Length)
            throw new InvalidDataException("작품 정보 번역 결과를 확인하지 못했습니다.");
        var result = input.ToArray();
        int cursor = 0;
        foreach (var group in sentences.GroupBy(s => (s.Index, s.IsTitle)))
        {
            bool valid = true;
            var pieces = new List<string>();
            foreach (var s in group)
            {
                if (!s.Translate)
                {
                    pieces.Add(s.Text);
                    continue;
                }
                var ko = wording.Korean(Fanza.Clean(rows[cursor++].Text, 1000), s.Text);
                if (!Good(ko, s.Text))
                    valid = false;
                pieces.Add(ko);
            }
            if (!valid)
                continue;
            string output = string.Join(" ", pieces);
            var index = group.Key.Index;
            result[index] = group.Key.IsTitle ? result[index] with
            {
                TitleKo = output
            } : result[index] with
            {
                PlotKo = output
            };
        }
        if (unresolved.Length > 0)
        {
            var translated = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string original in unresolved)
            {
                string label = GenreTerms.MachineLabel(rows[cursor++].Text, original);
                if (label != "")
                    translated[original] = label;
            }
            for (int i = 0; i < result.Length; i++)
            {
                if (genres != null && !genres[i])
                    continue;
                var v = result[i];
                if (!v.Genres.Any(g => g.Waiting(corrections) && translated.ContainsKey(g.Original)))
                    continue;
                result[i] = v with
                {
                    Genres = v.Genres.Select(g => g.Waiting(corrections) && translated.TryGetValue(g.Original, out string? label) ? g with { Korean = label } : g).ToArray()
                };
            }
        }
        return result;
    }
}
