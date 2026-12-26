using System.Text;
using System.Text.RegularExpressions;
namespace MoaPlay;

public sealed partial record Credit(string Id, string Display, string Original, string[] OtherNames)
{
    public string PhotoKey { get; init; } = "";
    public bool PhotoAvailable
    {
        get; init;
    }
    [System.Text.Json.Serialization.JsonIgnore] public string PhotoUrl { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string Portrait => Artwork.PathFor(PhotoKey);
    public IEnumerable<string> Names() => OtherNames.Prepend(Original).Prepend(Display).Distinct(StringComparer.OrdinalIgnoreCase);
}
internal static partial class NamesJP
{
    record Part(string Kana, string Roman, string Korean);
    static string Hiragana(string value) => new string(value.Normalize(NormalizationForm.FormKC).Trim().Select(c => c is >= 'ァ' and <= 'ヶ' ? (char)(c - 96) : c).ToArray());
    static string RomanKey(string value)
    {
        string s = value.ToLowerInvariant().Replace("'", "");
        foreach (var (a, b) in new[] { ("sya", "sha"), ("syu", "shu"), ("syo", "sho"), ("tya", "cha"), ("tyu", "chu"), ("tyo", "cho"), ("jya", "ja"), ("jyu", "ju"), ("jyo", "jo"), ("zya", "ja"), ("zyu", "ju"), ("zyo", "jo"), ("shi", "si"), ("chi", "ti"), ("tsu", "tu") })
            s = s.Replace(a, b);
        return s;
    }
    static (string Roman, string Korean)? Read(string reading, string original, string photo)
    {
        var raw = Regex.Replace(Hiragana(reading), @"[\s・·]+", " ").Trim();
        if (raw.Length is < 1 or > 100)
            return null;
        var parts = new List<Part>();
        for (int i = 0; i < raw.Length;)
        {
            string ch = raw[i].ToString();
            if (" んっー".Contains(ch))
            {
                parts.Add(new(ch, ch == "ん" ? "n" : ch == " " ? " " : "", ch == " " ? " " : ""));
                i++;
                continue;
            }
            string kana = i + 1 < raw.Length && Mora.ContainsKey(raw.Substring(i, 2)) ? raw.Substring(i, 2) : ch;
            if (!Mora.TryGetValue(kana, out var v))
                return null;
            parts.Add(new(kana, v.Roman, v.Korean));
            i += kana.Length;
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            string next = i + 1 < parts.Count ? parts[i + 1].Roman : "";
            if (p.Kana == "っ")
            {
                if (next == "" || "aeioun ".Contains(next[0]))
                    return null;
                parts[i] = p with
                {
                    Roman = next.StartsWith("ch") ? "t" : next[..1]
                };
            }
            if (p.Kana == "ー")
            {
                if (i == 0 || parts[i - 1].Roman.Length == 0 || !"aeiou".Contains(parts[i - 1].Roman[^1]))
                    return null;
                parts[i] = p with
                {
                    Roman = parts[i - 1].Roman[^1..]
                };
            }
            if (p.Kana == "ん" && next != "" && "aeiouy".Contains(next[0]))
                parts[i] = p with
                {
                    Roman = "n'"
                };
        }
        if (!raw.Contains(' '))
        {
            int cut = -1;
            // Only use the photo filename for word boundaries when its reading matches exactly.
            if (Uri.TryCreate(photo, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
               uri.IdnHost is "pics.dmm.co.jp" or "awsimgsrc.dmm.co.jp" or "p.dmm.co.jp" && Regex.IsMatch(uri.AbsolutePath, @"/actjpgs?/"))
            {
                var words = Regex.Replace(Path.GetFileNameWithoutExtension(uri.AbsolutePath).ToLowerInvariant(), @"_\d+$", "").Split('_');
                if (words.Length == 2 && RomanKey(string.Join("", words)) == RomanKey(string.Concat(parts.Select(p => p.Roman))))
                    for (int i = 1; i < parts.Count; i++)
                        if (RomanKey(string.Concat(parts.Take(i).Select(p => p.Roman))) == RomanKey(words[0]))
                        {
                            cut = i;
                            break;
                        }
            }
            if (cut < 0)
            {
                var hint = Regex.Match(original, @"^[㐀-䶿一-鿿々]+([ぁ-ゖァ-ヺー]+)$");
                string suffix = Hiragana(hint.Groups[1].Value);
                if (hint.Success && raw.EndsWith(suffix, StringComparison.Ordinal))
                    for (int i = 1; i < parts.Count; i++)
                        if (string.Concat(parts.Skip(i).Select(p => p.Kana)) == suffix)
                        {
                            cut = i;
                            break;
                        }
            }
            if (cut > 0)
                parts.Insert(cut, new(" ", " ", " "));
        }
        var ko = new StringBuilder();
        var roma = new StringBuilder();
        bool first = true;
        foreach (var p in parts)
        {
            if (p.Kana is "ん" or "っ")
            {
                if (ko.Length == 0 || ko[^1] < '가' || ko[^1] > '힣' || (ko[^1] - 0xAC00) % 28 != 0)
                    return null;
                ko[^1] = (char)(ko[^1] + (p.Kana == "ん" ? 4 : 19));
            }
            else
                ko.Append(p.Korean);
            if (first && p.Roman.Length != 0)
                roma.Append(char.ToUpperInvariant(p.Roman[0])).Append(p.Roman.AsSpan(1));
            else
                roma.Append(p.Roman);
            first = p.Kana == " ";
        }
        return (roma.ToString(), ko.ToString());
    }
    internal static string[] Split(string value)
    {
        if (!value.Contains('(') || value.Length > 520)
            return [value];
        var match = Regex.Match(value, @"\A([^()]+)(?:\(([^()]+)\)\s*)+\z", RegexOptions.CultureInvariant);
        if (!match.Success || string.IsNullOrWhiteSpace(match.Groups[1].Value))
            return [value];
        var aliases = match.Groups[2].Captures.SelectMany(c => c.Value.Split([',', '、', '/', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        return [match.Groups[1].Value.Trim(), .. aliases];
    }
    public static Credit Convert(string id, string name, string ruby, string photo = "")
    {
        string original = name.Normalize(NormalizationForm.FormKC).Trim();
        var written = Split(original);
        var spoken = Split(ruby.Normalize(NormalizationForm.FormKC).Trim());
        var names = new List<string>(written);
        string label = written[0];
        if (written.Length == spoken.Length || spoken.Length == 1)
        {
            for (int i = 0; i < written.Length; i++)
            {
                string reading = i >= spoken.Length || spoken[i] == "" ? written[i] : spoken[i];
                var sound = Read(reading, written[i], photo);
                if (sound == null)
                    continue;
                if (i == 0)
                    label = sound.Value.Korean;
                names.AddRange([reading, Hiragana(reading), sound.Value.Roman, sound.Value.Korean]);
            }
        }
        return new(id, label, original, names.Where(s => s != "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
        {
            PhotoUrl = photo,
            Ruby = ruby.Normalize(NormalizationForm.FormKC).Trim(),
            PhotoAvailable = Uri.TryCreate(photo.StartsWith("//") ? "https:" + photo : photo, UriKind.Absolute, out var link) && Artwork.Allowed(link)
        };
    }
}
