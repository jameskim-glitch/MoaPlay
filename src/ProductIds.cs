using System.Text;
using System.Text.RegularExpressions;

namespace MoaPlay;

internal sealed record ProductNumber(string Text, string Maker, string Digits, string Suffix, string ExactCid = "")
{
    public string Key => ExactCid.Length != 0 ? "id:" + ExactCid : Maker + "-" + Digits.TrimStart('0') + Suffix;
    public bool Auto => ExactCid != "" || (ProductIds.Known(Maker) && Digits.Length is >= 2 and <= 5);
    public string[] Candidates => ProductIds.Candidates(this);
}
internal static partial class ProductIds
{
    // Common labels with no exceptional store prefix. Unknown labels can be requested by hand.
    static readonly HashSet<string> Basic = new(("adn sone ssis kssis ssni snis soav miaa midv mide mird mifd mibs miab miad mimk " +
        "sivr svdvd jufe juq july juvr jux jul jud juy juc juf rue eyan ipx ipz iptd ipzz ipvr ipit ipb ipxvr " +
        "cawd kcawd cavd dasd dvdes dldss dveh dvec dvec dmm hnd hunta hmn hrr hbad hnds hndvr jable " +
        "abp abw abf avop avsa bav bmha bnsps bth chn cwm dandy dab dss das dogma dpp dvd dsvr dvaj dvmm eas " +
        "ebod ebwh ekai emos fpre fsdss fset fway gvg gvh hjmo hnds hoks hrd hrr hunt hunter hzep hzim hqis " +
        "ienf ieny iesp iknow izu jks jujd kawd kbi kira kirm kisv ktra kure kzbg kuss lst lulu mdb mdsr mdtm " +
        "meyd mdyd mvsd mwm mrss mss mvg mvs mucc muku mxgs mxsps nnpj ntrd nsps nsfs nsps nhdtb ngod naka " +
        "okax okyh oks ond sdde sdmu sdmm sdjs stars star starbd ssin snis sspd ssm sspd spss spsa sude " +
        "ofje oppai ppbd pppe ppvd ppvr pred pppd pbd pts ppp prvr pcol pclo rct rctd rbd rki rvg scat sdmt " +
        "sora ssgv skmj skmj ssni sone swe svdvd t28 t38 tek tkw tksi tmhr tyod vec vema vdd vene vdd vesp " +
        "vnds vrkm wanz waaa wpcs wkd wand yam yar yml ysn zmen zex zuko zett zzzp").Split(' '));
    static readonly HashSet<string> Ignored = new(("img imgp image picture photo screenshot snap vid video movie clip cam camera webcam " +
        "sample rec recording screen capture file dsc dscn gopr gx gh gp pxl mvimg pano vlc wm dvd dvdvideo dmm " +
        "fc2 ppv hevc xvid xh hd blu ray sub subs eng subsync part disc disk track vol episode eps ep pt cd fps hz " +
        "uhd uhdhdr dolby hdr sdr rgb yuv opus aac ac mp mpeg web rmvb bluray hdtv divx iso mks episode ts mpv rip " +
        "hvc kbit bits srt wav avc audio tiktok yt movieid heif nv nvenc prores av avchd mov mvi dji insta studio").Split(' '));
    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    static readonly Regex Separated = new(@"(?<![A-Za-z0-9])(?<maker>[A-Za-z][A-Za-z0-9]{1,12}?)\s*-\s*(?<digits>[0-9]{2,8})(?<tail>[A-Za-z]?)(?![A-Za-z0-9])", Flags);
    static readonly Regex Compact = new(@"(?<![A-Za-z0-9])(?<maker>[A-Za-z]{2,12})[\s._]*(?<digits>[0-9]{2,8})(?<tail>[A-Za-z]?)(?![A-Za-z0-9])", Flags);
    static readonly Regex StoreFile = new(@"(?<![A-Za-z0-9])(?<cid>(?:h_[0-9]{2,5}|[0-9]{1,5})[a-z]{2,12}[0-9]{1,8}(?:re[0-9]{2}|[a-z]{0,2}))(?![A-Za-z0-9])", Flags);
    static readonly Regex JoinedQuality = new(@"(?<![A-Za-z0-9])(?<label>[A-Za-z]{2,12})[-._ ]*[0-9]{2,5}?[A-Za-z]??(?=(?<quality>FHD|UHD|HD|SD|HDR(?:10)?|1080p|720p|2160p)(?![A-Za-z0-9]))", Flags | RegexOptions.ExplicitCapture);
    static readonly Regex Reissue = new(@"(?<=[0-9])re(?!00)[0-9]{2}\z", Flags);
    internal static string BaseRelease(string id) => Reissue.Replace(id, "");
    static readonly Regex StoreId = new(@"\A(?:h_[0-9]{2,5}|[0-9]{1,5})?[a-z][a-z0-9_]{0,16}[0-9]{1,8}[a-z]{0,2}\z", Flags);
    static readonly Regex StoreLink = new(@"(?:[?&/](?:cid|id)=)([a-z0-9_]{3,32})(?=[&/#?]|\z)", Flags);
    static string Normalize(string raw) => Regex.Replace(raw.Normalize(NormalizationForm.FormKC), @"[‐‑‒–—―−]", "-").Trim();
    public static bool Known(string maker) => maker != "raw" && !Ignored.Contains(maker) && (Special.ContainsKey(maker) || Codes.ContainsKey(maker) || Prestige.Contains(maker) || Basic.Contains(maker));
    public static bool ValidId(string? cid) => cid != null && cid.Length <= 32 && StoreId.IsMatch(cid);
    static ProductNumber? Normal(Match m)
    {
        string maker = m.Groups["maker"].Value.ToLowerInvariant(), number = m.Groups["digits"].Value, suffix = m.Groups["tail"].Value.ToLowerInvariant();
        if (Ignored.Contains(maker) || number.Trim('0').Length == 0 || maker.StartsWith("fc2") || maker.EndsWith('_'))
            return null;
        if (maker.Contains('_') && !Special.ContainsKey(maker) && !Codes.ContainsKey(maker))
            return null;
        if (maker.Any(char.IsDigit) && !Known(maker))
            return null;
        string label = (maker + "-" + number + suffix).ToUpperInvariant();
        maker = maker switch
        {
            "kssis" => "ssis",
            "kcawd" => "cawd",
            _ => maker
        };
        return new(label, maker, number, suffix);
    }
    static ProductNumber? Id(string cid)
    {
        cid = cid.ToLowerInvariant();
        if (!ValidId(cid))
            return null;
        return new("cid=" + cid, "", "", "", cid);
    }
    public static ProductNumber? Input(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 1200)
            return null;
        string s = Normalize(input);
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || uri.UserInfo != "" || !uri.IsDefaultPort ||
                uri.IdnHost is not ("video.dmm.co.jp" or "www.dmm.co.jp" or "www.dmm.com"))
                return null;
            var m = StoreLink.Match(uri.PathAndQuery);
            return m.Success ? Id(m.Groups[1].Value) : null;
        }
        if (s.StartsWith("cid=", StringComparison.OrdinalIgnoreCase))
            return Id(s[4..]);
        if (s.Length > 42)
            return null;
        var joined = JoinedQuality.Match(s);
        if (joined.Success && joined.Index == 0 && joined.Length + joined.Groups["quality"].Length == s.Length &&
            Known(joined.Groups["label"].Value.ToLowerInvariant()))
            s = joined.Value;
        foreach (var r in new[] { StoreFile, Separated, Compact })
        {
            var m = r.Match(s);
            if (m.Success && m.Length == s.Length)
                return r == StoreFile ? Id(s) : Normal(m);
        }
        return null;
    }
    public static (ProductNumber? Number, bool Ambiguous) Scan(string? text, bool strict = false)
    {
        if (string.IsNullOrEmpty(text))
            return (null, false);
        string s = Normalize(text.Length <= 800 ? text : text[..800]);
        // Strip a joined resolution only after a known code. A real one-letter suffix stays part of the code.
        s = JoinedQuality.Replace(s, match => Known(match.Groups["label"].Value.ToLowerInvariant()) ? match.Value + " " : match.Value);
        if (Regex.IsMatch(s, @"(?i)(?<![a-z0-9])FC2[-_. ]*(?:PPV[-_. ]*)?\d{5,9}"))
            return (null, false);
        var found = new List<ProductNumber>();
        foreach (Match m in StoreFile.Matches(s))
        {
            var id = Id(m.Groups["cid"].Value);
            if (id != null && Regex.Match(id.ExactCid, @"^(?:h_[0-9]{2,5}|[0-9]{1,5})([a-z]{2,12})").Groups[1].Value is string part && Known(part))
                found.Add(id);
        }
        foreach (var r in new[] { Separated, Compact })
            foreach (Match m in r.Matches(s))
            {
                var number = Normal(m);
                if (number == null)
                    continue;
                if (r == Compact && m.Value.Contains(' ') && !Known(number.Maker))
                    continue;
                if (found.Any(x => x.Key == number.Key || x.ExactCid != "" && Matches(number, x.ExactCid)))
                    continue;
                found.Add(number);
            }
        var reliable = found.Where(f => f.Auto).ToList();
        var options = !strict && reliable.Count > 0 ? reliable : found;
        return options.Count switch
        {
            0 => (null, false),
            1 => (options[0], false),
            _ => (null, true)
        };
    }
    public static ProductNumber? For(Movie m)
    {
        if (m.CodeFixed)
            return Input(m.Code);
        var file = Scan(m.Name);
        if (file.Ambiguous)
            return null;
        var saved = Input(m.Code);
        if (m.Edited && saved != null)
            return saved;
        if (file.Number != null)
            return file.Number;
        if (saved != null)
            return saved;
        return Scan(m.Title).Number;
    }
    internal static string[] Candidates(ProductNumber code)
    {
        if (code.ExactCid.Length > 0)
            return [code.ExactCid];
        var maker = code.Maker;
        string raw = code.Digits + code.Suffix;
        string clean = code.Digits.TrimStart('0');
        string pad(int n) => clean.PadLeft(n, '0') + code.Suffix;
        var values = new List<string>();
        if (Special.TryGetValue(maker, out var list))
        {
            foreach (var rule in list)
                values.Add(rule.Prefix + rule.Stem + pad(rule.Pad) + rule.Tail);
        }
        else if (Prestige.Contains(maker))
        {
            values.AddRange(["118" + maker + raw, "118" + maker + raw + "r", "118" + maker + pad(5)]);
        }
        else
        {
            if (Codes.TryGetValue(maker, out var prefix))
                values.AddRange([prefix + maker + pad(5), prefix + maker + raw, prefix + maker + pad(3)]);
            values.AddRange([maker + pad(5), maker + raw, maker + pad(3)]);
        }
        return values.Where(ValidId).Distinct(StringComparer.Ordinal).Take(8).ToArray();
    }
    public static bool Matches(ProductNumber code, string? id)
    {
        if (!ValidId(id))
            return false;
        if (code.ExactCid != "")
            return code.ExactCid.Equals(id, StringComparison.OrdinalIgnoreCase);
        var ids = code.Candidates;
        return ids.Contains(id!, StringComparer.OrdinalIgnoreCase) ||
            code.Auto && ids.Contains(BaseRelease(id!), StringComparer.OrdinalIgnoreCase);
    }

    // Older players validate their own candidate lists when opening a database.
    // Pin the wire ID for previously unknown mappings, keeping the human code on the movie.
    internal static string ArchiveCode(ProductNumber code, string id)
    {
        return code.ExactCid != "" || code.Maker is "mdbk" or "aoz" or "rix" || BaseRelease(id) != id
            ? "cid=" + id : code.Text;
    }
}
