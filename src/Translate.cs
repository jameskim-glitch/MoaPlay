using System.Text;
using System.Text.RegularExpressions;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace MoaPlay;

public static class Translate
{
    public static string Model => Path.Combine(Paths.Tools, "Tri-1.8B-Translation.Q6_K.gguf");
    static readonly Regex RemoveFormatting = new(@"</?(?:i|b|u|font|c|v|ruby|rt)(?:\b[^>]*)?>|\{\\[^}]*\}", RegexOptions.IgnoreCase);
    static string Prompt(string text, string source)
    {
        string phrase = text.Replace("<|", "〈｜").Replace("|>", "｜〉");
        return $"<|im_start|>user\nTranslate the following {source} text into Korean:\n{phrase} <ko><|im_end|>\n<|im_start|>assistant\n";
    }
    public static async Task<List<Cue>> Korean(IReadOnlyList<Cue> input, string lang, bool cpu, Action<SpeechStatus> progress, CancellationToken ct)
    {
        if (input.Count == 0)
            throw new InvalidDataException("번역할 대사가 없습니다.");
        if (!File.Exists(Model))
            throw new FileNotFoundException("Engine 폴더에 한국어 번역 모델이 없습니다.");
        string source = lang switch
        {
            "en" => "English",
            "zh" => "Chinese",
            _ => "Japanese"
        };
        progress(new(1, "한국어 번역 모델을 준비하고 있습니다"));
        NativeLibraryConfig.LLama.WithLogCallback((level, message) => { });
        NativeLibraryConfig.All.WithCuda(false).WithVulkan(!cpu).WithAutoFallback(true);
        // The worker process uses the engine directory. Pass the native loader an ASCII basename even in a Unicode installation.
        var modelPath = Path.GetFileName(Model);
        var options = new ModelParams(modelPath) { ContextSize = 1024, GpuLayerCount = cpu ? 0 : 99, Threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8), BatchSize = 512 };
        using var weights = LLamaWeights.LoadFromFile(options);
        var executor = new StatelessExecutor(weights, options) { ApplyTemplate = false };
        var memory = new Dictionary<string, string>();
        var result = new List<Cue>();
        int flags = 0;
        foreach (var row in input)
        {
            ct.ThrowIfCancellationRequested();
            string text = Regex.Replace(RemoveFormatting.Replace(row.Text, ""), @"\s+", " ").Trim();
            if (!memory.TryGetValue(text, out var ko))
            {
                if (string.IsNullOrWhiteSpace(text) || !text.Any(char.IsLetter))
                    ko = row.Text;
                else
                {
                    var output = new List<string>();
                    // Keep each inference independent so the source and translated cue times match exactly.
                    while (text.Length > 0)
                    {
                        int count = Math.Min(280, text.Length);
                        if (count < text.Length)
                        {
                            int split = text.LastIndexOfAny(['。', '！', '？', '.', '!', '?', ' ', '、', ','], count - 1);
                            if (split > 120)
                                count = split + 1;
                            if (char.IsHighSurrogate(text[count - 1]))
                                count--;
                        }
                        string piece = text[..count].Trim();
                        text = text[count..].Trim();
                        using var sampling = new GreedySamplingPipeline();
                        var config = new InferenceParams { SamplingPipeline = sampling, MaxTokens = Math.Clamp(piece.Length * 4 + 18, 36, 384), AntiPrompts = ["<|im_end|>", "<|endoftext|>", "<|im_start|>"] };
                        var buffer = new StringBuilder();
                        await foreach (string token in executor.InferAsync(Prompt(piece, source), config, ct))
                            buffer.Append(token);
                        var translated = buffer.ToString().Split("<|")[0].Trim();
                        translated = Regex.Replace(translated, @"^(?:<ko>\s*)|(?:\s*<ko>)$", "").Trim();
                        if (translated.Length == 0 || translated.Length > Math.Max(piece.Length * 5, 60))
                        {
                            translated = piece;
                            flags++;
                        }
                        output.Add(translated);
                    }
                    ko = string.Join(" ", output);
                }
                memory[Regex.Replace(RemoveFormatting.Replace(row.Text, ""), @"\s+", " ").Trim()] = ko;
            }
            result.Add(row with
            {
                Text = ko
            });
            progress(new(Math.Max(1, (int)(result.Count * 100d / input.Count)), $"한국어 번역 중   ·   {result.Count:N0} / {input.Count:N0}줄", result.Count));
        }
        progress(new(100, flags > 0 ? $"번역 완료   ·   원문이 남은 구간 {flags}개" : "한국어 번역 완료", result.Count));
        return result;
    }
}

