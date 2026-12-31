using System.Security.Cryptography;
using System.Text;

namespace MoaPlay;

internal static class ReviewIdentity
{
    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string Key(string value) => Hash(value);
    internal static string Track(string path) => Hash(Path.GetFullPath(path).ToUpperInvariant());
    internal static string Model(Library db, TranslationMode mode, TranslationStyle style)
    {
        string link = "";
        if (CaptionModels.Linked(mode) && db.LinkedModel(mode) is { } file)
            link = file.FileName + "|" + file.Variant + "|" + string.Join(',', file.Modified);
        else if (!CaptionModels.Linked(mode))
        {
            var fileInfo = new FileInfo(CaptionModels.Translator(mode).Local);
            link = fileInfo.Exists ? $"{fileInfo.Length}|{fileInfo.LastWriteTimeUtc.Ticks}" : "";
        }
        link += $"|{style.Tone}|{style.Wording}";
        return Hash(link);
    }
    internal static string Content(IEnumerable<Cue> source, IEnumerable<Cue> translated) =>
        Hash(Subs.Format(source).ReplaceLineEndings("\n") + "\0" + Subs.Format(translated).ReplaceLineEndings("\n"));
}
