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

    internal static string Prompt(string text, string source, TranslationMode mode, DialogueContext context, bool retry, TranslationStyle? style = null)
    {
        string phrase = Safe(text);
        if (mode == TranslationMode.Anis)
        {
            // GeTrans 0.2 infers the direction from the text. No translation
            // instructions, system message or thinking channel in this template.
            string line = context.Any ? "<tgt> " + phrase : phrase;
            if (context.Before.Length > 0) line = "<prev> " + Safe(context.Before) + " " + line;
            if (context.After.Length > 0) line += " <next> " + Safe(context.After);
            return $"<|turn>user\n{line}<turn|>\n<|turn>model\n";
        }
        if (mode is TranslationMode.Context or TranslationMode.Hy7)
        {
            string reference = "";
            if (context.Before.Length > 0) reference += $"Previous line(s): {Safe(context.Before)}\n";
            if (context.After.Length > 0) reference += $"Next line(s): {Safe(context.After)}\n";
            string instruction = context.Any ?
                $"Context for reference only:\n{reference}\nTranslate ONLY the following {source} subtitle into natural Korean. Match the speaker's politeness. Do not translate the context. Output only the translation:" :
                retry ? "Translate the following text into Korean. Note that you should only output the translated result without any additional explanation:" :
                "Translate the following line of dialogue into natural Korean. Match the speaker's politeness. Only output the translation:";
            if (style is { Default: false })
                instruction = style.Instruction + instruction.Replace("Match the speaker's politeness. ", style.Tone != 0 ? "" : "Match the speaker's politeness. ");
            // Tencent's 7B and 1.8B tokenizers use different control tokens.
            if (mode == TranslationMode.Hy7)
                return $"<|startoftext|>{instruction}\n\n{phrase}<|extra_0|>";
            return $"<｜hy_begin▁of▁sentence｜><｜hy_User｜>{instruction}\n\n{phrase}<｜hy_Assistant｜>";
        }
        string kind = retry ? "dialogue" : "text";
        return $"<|im_start|>user\n{(mode == TranslationMode.Catalog ? "" : style?.Instruction)}Translate the following {source} {kind} into Korean:\n{phrase} <ko><|im_end|>\n<|im_start|>assistant\n";
    }

    internal static async Task<List<Cue>> Korean(IReadOnlyList<Cue> input, string lang, bool cpu, Action<SpeechStatus> progress,
        CancellationToken ct, TranslationMode mode = TranslationMode.Dialogue, int contextRadius = 2,
        string? linkedFile = null, Cue[]? leading = null, Cue[]? trailing = null, DialogueContext[]? selectedContext = null,
        TranslationJournal? journal = null, Action? ready = null, TranslationStyle? style = null)
    {
        if (input.Count == 0)
            throw new InvalidDataException("번역할 대사가 없습니다.");
        if (mode != TranslationMode.Catalog && !CaptionModels.Supports(mode, lang))
            throw new InvalidDataException("선택한 번역 모델의 원본 언어를 확인하세요. ANIS는 일본어 자막만 지원합니다.");
        string name = CaptionModels.Name(mode);
        if (journal?.Done == input.Count)
        {
            progress(new(100, "저장한 번역을 확인하고 있습니다", input.Count, Untranslated: journal.Flags, Saved: input.Count));
            return journal.Prefix;
        }
        string file;
        if (CaptionModels.Linked(mode))
        {
            if (string.IsNullOrWhiteSpace(linkedFile)) throw new InvalidDataException(CaptionLink.Missing(mode));
            file = CaptionLink.Inspect(mode, linkedFile).FileName;
        }
        else
        {
            var model = CaptionModels.Translator(mode);
            if (!model.Installed)
                throw new FileNotFoundException($"자막 모델 관리에서 {name} 번역 모델을 먼저 받아 주세요.");
            file = model.FileName;
        }
        string source = lang switch { "en" => "English", "zh" => "Chinese", _ => "Japanese" };
        int saved = journal?.Done ?? 0;
        progress(new(Math.Max(1, (int)(saved * 100d / input.Count)), $"{name} 한국어 번역 모델을 준비하고 있습니다",
            saved, Untranslated: journal?.Flags ?? 0, Saved: saved));
        ready?.Invoke();
        if (!Speech.HasWeights)
        {
            NativeLibraryConfig.LLama.WithLogCallback((level, message) => { });
            NativeLibraryConfig.All.WithCuda(false).WithVulkan(!cpu).WithAutoFallback(true);
        }
        // The worker's working directory is Engine, even for Unicode installation paths.
        var options = new ModelParams(file) { ContextSize = 2048, GpuLayerCount = cpu ? 0 : 99,
            Threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8), BatchSize = 512 };
        var weights = Speech.Weights(() => LLamaWeights.LoadFromFile(options));
        using var releaseWeights = Speech.ReleaseAfterJob(weights);
        var executor = new StatelessExecutor(weights, options) { ApplyTemplate = false };

        async Task<string> Infer(string piece, DialogueContext context, bool retry)
        {
            ready?.Invoke();
            ct.ThrowIfCancellationRequested();
            using var sampling = new GreedySamplingPipeline();
            var config = new InferenceParams
            {
                SamplingPipeline = sampling, MaxTokens = Math.Clamp(piece.Length * 4 + 18, 36, 384),
                AntiPrompts = ["<|im_end|>", "<|endoftext|>", "<|im_start|>", "<｜hy_place▁holder▁no▁2｜>", "<｜hy_User｜>",
                    "<turn|>", "<|turn>", "<|channel>", "<eos>", "<|eos|>", "<|extra_0|>", "<|startoftext|>"]
            };
            var buffer = new StringBuilder();
            string prompt = Prompt(piece, source, mode, context, retry, style);
            await foreach (string token in executor.InferAsync(prompt, config, ct))
            {
                ready?.Invoke();
                buffer.Append(token);
                if (buffer.Length > Math.Max(piece.Length * 6 + 30, 128)) return "";
            }
            return Output(buffer.ToString());
        }
        return await Lines(input, lang, mode, Infer, progress, ct, contextRadius, leading, trailing, selectedContext, journal, ready);
    }

    internal static async Task<List<Cue>> Lines(IReadOnlyList<Cue> input, string lang, TranslationMode mode,
        Func<string, DialogueContext, bool, Task<string>> infer, Action<SpeechStatus> progress, CancellationToken ct,
        int contextRadius = 2, Cue[]? leading = null, Cue[]? trailing = null, DialogueContext[]? selectedContext = null,
        TranslationJournal? journal = null, Action? ready = null)
    {
        // A selection can contain unrelated lines from different scenes. Only
        // their actual neighbours in the full original may enter the prompt.
        if (selectedContext != null && (selectedContext.Length != input.Count ||
            selectedContext.Any(c => c.Before == null || c.After == null || c.Before.Length > 201 || c.After.Length > 201)))
            throw new InvalidDataException("선택한 자막과 앞뒤 대사 정보가 일치하지 않습니다.");
        var memo = new Dictionary<(string Text, DialogueContext Context), (string Output, bool Original)>();
        var result = new List<Cue>(input.Count);
        if (journal != null) result.AddRange(journal.Prefix);
        int flags = journal?.Flags ?? 0;
        bool catalog = mode == TranslationMode.Catalog;
        bool context = CaptionModels.Surround(mode) && contextRadius > 0;

        async Task<(string, bool)> Phrase(string piece, DialogueContext around, string last)
        {
            if (!Needs(piece)) return (piece, false);
            if (piece.Length > 400) return (piece, true);
            if (memo.TryGetValue((piece, around), out var cached)) return cached;
            string ko = await infer(piece, around, false);
            if (!Usable(piece, ko, around.Before.Length == 0 ? "" : last) || !ContextFits(piece, ko, around))
            {
                // Discard both context and any extra utterance on a bad response.
                ko = await infer(piece, DialogueContext.Empty, !around.Any);
                if (!Usable(piece, ko)) return memo[(piece, around)] = (piece, true);
            }
            if (memo.Count > 4096) memo.Clear();
            return memo[(piece, around)] = (Clean(ko), false);
        }

        void Add(Cue row, string text, bool preserved = false)
        {
            if (preserved) flags++;
            result.Add(row with { Text = text });
            journal?.Save(result, flags);
            progress(new(Math.Max(1, (int)(result.Count * 100d / input.Count)),
                $"한국어 번역 중   ·   {result.Count:N0} / {input.Count:N0}줄", result.Count,
                Untranslated: flags, Saved: journal?.Done ?? 0));
        }

        for (int i = result.Count; i < input.Count; i++)
        {
            ready?.Invoke();
            ct.ThrowIfCancellationRequested();
            var row = input[i];
            string text = Clean(row.Text);
            if (!Needs(text))
            {
                Add(row, row.Text);
                continue;
            }
            if (selectedContext == null && mode == TranslationMode.Dialogue && i + 1 < input.Count &&
                (journal == null || (i + 1) % TranslationJournal.Block != 0) && Adjacent(row, input[i + 1], .9))
            {
                var next = input[i + 1];
                string other = Clean(next.Text);
                if (Joins(text, other, lang))
                {
                    string raw = await infer(text + " " + Divider + " " + other, DialogueContext.Empty, false);
                    if (Pair(raw, text, other, out string first, out string second))
                    {
                        Add(row, Wrap(first));
                        Add(next, Wrap(second));
                        i++;
                        continue;
                    }
                }
            }
            var around = context ? selectedContext?[i] ?? Surrounding(input, i, contextRadius, leading, trailing) : DialogueContext.Empty;
            string last = selectedContext == null && around.Before.Length > 0 && i > 0 ? Clean(result[^1].Text) : "";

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
                    var (ko, kept) = await Phrase(piece, around, last);
                    parts.Add(ko);
                    original |= kept;
                    around = DialogueContext.Empty;
                }
                output.Add(prefix + string.Join(" ", parts));
            }
            string translated = string.Join("\n", output);
            if (string.IsNullOrWhiteSpace(translated)) Add(row, row.Text, true);
            else Add(row, catalog || speakers || original ? translated : Wrap(translated), original);
        }
        progress(new(100, flags > 0 ? $"번역 완료   ·   원문이 남은 구간 {flags}개" : "한국어 번역 완료",
            result.Count, Untranslated: flags, Saved: journal?.Done ?? 0));
        return result;
    }
}

