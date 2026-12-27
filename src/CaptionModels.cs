namespace MoaPlay;

public enum RecognitionMode { Fast, Detailed, Large }
// Existing numbers are stored in local preferences, backups and queued jobs.
public enum TranslationMode { Dialogue = 0, Context = 1, Independent = 2, Catalog = 3, Anis = 4, Hy7 = 5 }

internal sealed record CaptionModel(string Name, string Description, string FileName, long Size, string Sha256, string Location)
{
    internal string Local => Path.Combine(Paths.Tools, FileName);
    internal string DisplaySize => $"{Size / 1e9:0.00} GB";
    internal bool Installed
    {
        get
        {
            try { return new FileInfo(Local) is { Exists: true, LinkTarget: null } f && f.Length == Size; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }
}

internal static class CaptionModels
{
    internal static readonly CaptionModel Tri = new("Tri 1.8B", "기본 한국어 번역과 작품 정보 번역",
        "Tri-1.8B-Translation.Q6_K.gguf", 1489888640, "ba1744baa88fc51103bd2bb4daf6d073675a6a73258c6632026be17a0f39ab98",
        "mradermacher/Tri-1.8B-Translation-GGUF/resolve/2ea0edd4dac13a06e3acfd9cf01ebbf591420628");
    internal static readonly CaptionModel Large = new("Whisper large-v3", "음성 인식용 전체 모델 · 처리 시간이 늘어날 수 있습니다.",
        "ggml-large-v3-q5_0.bin", 1081140203, "d75795ecff3f83b5faa89d1900604ad8c780abd5739fae406de19f23ecd98ad1",
        "ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1");
    internal static readonly CaptionModel Hy = new("Hy-MT3 1.8B", "앞뒤 대사를 참고하는 한국어 자막 번역",
        "Hy-MT3-1.8B-Q8_0.gguf", 1908528448, "03e246991a57d31fe01ac203331e032eabd327ffd0098e570411b811f6119af8",
        "tencent/Hy-MT3-1.8B-GGUF/resolve/02969629feae5b30a9c084179517a5de188f8862");
    internal static readonly TranslationMode[] Modes =
        [TranslationMode.Dialogue, TranslationMode.Context, TranslationMode.Independent, TranslationMode.Anis, TranslationMode.Hy7];
    internal static readonly TranslationMode[] CompareModes =
        [TranslationMode.Dialogue, TranslationMode.Context, TranslationMode.Anis, TranslationMode.Hy7];
    internal static readonly string[] Ranges = ["한 줄씩 번역", "앞뒤 1줄씩", "앞뒤 2줄씩"];
    internal static bool Linked(TranslationMode mode) => mode is TranslationMode.Anis or TranslationMode.Hy7;
    internal static bool Surround(TranslationMode mode) => mode == TranslationMode.Context || Linked(mode);
    internal static bool Supports(TranslationMode mode, string language) => Modes.Contains(mode) &&
        language is "ja" or "en" or "zh" && (mode != TranslationMode.Anis || language == "ja");
    internal static string Name(TranslationMode mode) => mode switch
    {
        TranslationMode.Anis => "ANIS GeTrans 0.2",
        TranslationMode.Hy7 => "Hy-MT3 7B",
        _ => Translator(mode).Name
    };
    internal static bool Ready(TranslationMode mode, Library? db) => Linked(mode) ?
        db?.LinkedModel(mode) is { } link && link.Available(mode) : Translator(mode).Installed;
    internal static CaptionModel Translator(TranslationMode mode) => mode switch
    {
        TranslationMode.Context => Hy,
        TranslationMode.Dialogue or TranslationMode.Independent or TranslationMode.Catalog => Tri,
        _ => throw new InvalidDataException("외부 번역 모델의 연결을 확인하세요.")
    };
}
