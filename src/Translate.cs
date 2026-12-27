using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

public static class Translate
{
    public static string Model => CaptionModels.Tri.Local;

    internal static string Prompt(string text, string source, bool hy, string previous, bool retry)
    {
        string phrase = Safe(text);
        if (hy)
        {
            string instruction = previous.Length > 0 && text.Length > 5 ?
                $"Previous line for reference only: {Safe(previous)}\nTranslate only the next subtitle into natural Korean. Preserve the original politeness. Do not add any words from the previous line. Output only the translation:" :
                previous.Length > 0 ?
                $"Previous line for reference: {Safe(previous)}\nTranslate only the next line of dialogue into natural spoken Korean. Only output the translation:" :
                retry ? "Translate the following text into Korean. Note that you should only output the translated result without any additional explanation:" :
                "Translate the following line of dialogue into natural Korean. Match the speaker's politeness. Only output the translation:";
            return $"<｜hy_begin▁of▁sentence｜><｜hy_User｜>{instruction}\n\n{phrase}<｜hy_Assistant｜>";
        }
        string kind = retry ? "dialogue" : "text";
        return $"<|im_start|>user\nTranslate the following {source} {kind} into Korean:\n{phrase} <ko><|im_end|>\n<|im_start|>assistant\n";
    }

    public static async Task<List<Cue>> Korean(IReadOnlyList<Cue> input, string lang, bool cpu, Action<SpeechStatus> progress,
        CancellationToken ct, TranslationMode mode = TranslationMode.Dialogue)
    {
        if (input.Count == 0)
            throw new InvalidDataException("번역할 대사가 없습니다.");
        var model = CaptionModels.Translator(mode);
        if (!File.Exists(model.Local))
            throw new FileNotFoundException($"자막 모델 관리에서 {model.Name} 번역 모델을 먼저 받아 주세요.");
        string source = lang switch { "en" => "English", "zh" => "Chinese", _ => "Japanese" };
        progress(new(1, $"{model.Name} 한국어 번역 모델을 준비하고 있습니다"));
        NativeLibraryConfig.LLama.WithLogCallback((level, message) => { });
        NativeLibraryConfig.All.WithCuda(false).WithVulkan(!cpu).WithAutoFallback(true);
        // The worker's working directory is Engine, even for Unicode installation paths.
        var options = new ModelParams(model.FileName) { ContextSize = 2048, GpuLayerCount = cpu ? 0 : 99,
            Threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8), BatchSize = 512 };
        using var weights = LLamaWeights.LoadFromFile(options);
        var executor = new StatelessExecutor(weights, options) { ApplyTemplate = false };

        async Task<string> Infer(string piece, string previous, bool retry)
        {
            ct.ThrowIfCancellationRequested();
            using var sampling = new GreedySamplingPipeline();
            var config = new InferenceParams
            {
                SamplingPipeline = sampling, MaxTokens = Math.Clamp(piece.Length * 4 + 18, 36, 384),
                AntiPrompts = ["<|im_end|>", "<|endoftext|>", "<|im_start|>", "<｜hy_place▁holder▁no▁2｜>", "<｜hy_User｜>"]
            };
            var buffer = new StringBuilder();
            string prompt = Prompt(piece, source, model == CaptionModels.Hy, previous, retry);
            await foreach (string token in executor.InferAsync(prompt, config, ct))
            {
                buffer.Append(token);
                if (buffer.Length > Math.Max(piece.Length * 6 + 30, 128)) return "";
            }
            return Output(buffer.ToString());
        }
        return await Lines(input, lang, mode, Infer, progress, ct);
    }

    internal static async Task<List<Cue>> Lines(IReadOnlyList<Cue> input, string lang, TranslationMode mode,
        Func<string, string, bool, Task<string>> infer, Action<SpeechStatus> progress, CancellationToken ct)
    {
        var memo = new Dictionary<(string Text, string Before), (string Output, bool Original)>();
        var result = new List<Cue>(input.Count);
        int flags = 0;
        bool catalog = mode == TranslationMode.Catalog;
        bool context = mode == TranslationMode.Context;

        async Task<(string, bool)> Phrase(string piece, string before, string last)
        {
            if (!Needs(piece)) return (piece, false);
            if (piece.Length > 400) return (piece, true);
            if (memo.TryGetValue((piece, before), out var cached)) return cached;
            string ko = await infer(piece, before, false);
            if (!Usable(piece, ko, before.Length == 0 ? "" : last))
            {
                // Discard both context and any extra utterance on a bad response.
                ko = await infer(piece, "", before.Length == 0);
                if (!Usable(piece, ko)) return memo[(piece, before)] = (piece, true);
            }
            if (memo.Count > 4096) memo.Clear();
            return memo[(piece, before)] = (Clean(ko), false);
        }

        void Add(Cue row, string text, bool preserved = false)
        {
            if (preserved) flags++;
            result.Add(row with { Text = text });
            progress(new(Math.Max(1, (int)(result.Count * 100d / input.Count)),
                $"한국어 번역 중   ·   {result.Count:N0} / {input.Count:N0}줄", result.Count, Untranslated: flags));
        }

        for (int i = 0; i < input.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = input[i];
            string text = Clean(row.Text);
            if (!Needs(text))
            {
                Add(row, row.Text);
                continue;
            }
            if (mode == TranslationMode.Dialogue && i + 1 < input.Count && Adjacent(row, input[i + 1], .9))
            {
                var next = input[i + 1];
                string other = Clean(next.Text);
                if (Joins(text, other, lang))
                {
                    string raw = await infer(text + " " + Divider + " " + other, "", false);
                    if (Pair(raw, text, other, out string first, out string second))
                    {
                        Add(row, Wrap(first));
                        Add(next, Wrap(second));
                        i++;
                        continue;
                    }
                }
            }
            string before = "", last = "";
            if (context && i > 0 && UseContext(text) && Adjacent(input[i - 1], row, 3))
            {
                string prior = Clean(input[i - 1].Text);
                if (prior.Length is > 0 and <= 100 && Needs(prior) && prior != text)
                {
                    before = prior;
                    last = Clean(result[^1].Text);
                }
            }

            // Preserve two-speaker cues without turning normal SRT line wrapping
            // into separate utterances. Never re-time or coalesce source cues.
            string[] lines = row.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            bool speakers = !catalog && lines.Length > 1 && lines.Count(l => "-—–".Contains(l[0])) >= 2;
            var output = new List<string>();
            bool original = false;
            foreach (var line in speakers ? lines : new[] { text })
            {
                string dialogue = Clean(line);
                string prefix = speakers && dialogue.Length > 1 && "-—–".Contains(dialogue[0]) ? dialogue[0] + " " : "";
                if (prefix.Length > 0) dialogue = dialogue[1..].TrimStart();
                var parts = new List<string>();
                foreach (var piece in Pieces(dialogue))
                {
                    ct.ThrowIfCancellationRequested();
                    var (ko, kept) = await Phrase(piece, before, last);
                    parts.Add(ko);
                    original |= kept;
                    before = "";
                }
                output.Add(prefix + string.Join(" ", parts));
            }
            string translated = string.Join("\n", output);
            if (string.IsNullOrWhiteSpace(translated)) Add(row, row.Text, true);
            else Add(row, catalog || speakers || original ? translated : Wrap(translated), original);
        }
        progress(new(100, flags > 0 ? $"번역 완료   ·   원문이 남은 구간 {flags}개" : "한국어 번역 완료",
            result.Count, Untranslated: flags));
        return result;
    }
}

