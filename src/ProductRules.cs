// Content ID conventions carried forward from the existing local FANZA matcher.
// CID prefix mappings use the ShowCover 2.8.11 convention. Order matters.
namespace MoaPlay;

internal static partial class ProductIds
{
    readonly record struct FormatRule(string Prefix, string Stem, int Pad, string Tail);
    static readonly Dictionary<string, FormatRule[]> Special = new()
    {
        ["start"] = [new("1", "start", 5, "")],
        ["mdbk"] = [new("h_1496", "mdbk", 5, ""), new("", "mdbk", 5, ""), new("", "mdbk", 3, "")],
        ["aoz"] = [new("h_308", "aoz", 5, ""), new("", "aoz", 5, ""), new("", "aoz", 3, "")],
        ["rix"] = [new("118", "rix", 5, ""), new("", "rix", 5, ""), new("", "rix", 3, "")],
        ["dandya"] = [new("1", "dandya", 5, "")],
        ["fthtd"] = [new("1", "fthtd", 5, "")],
        ["svmgm"] = [new("1", "svmgm", 5, "")],
        ["ftkd"] = [new("1", "ftkd", 5, "")],
        ["svfla"] = [new("1", "svfla", 5, "")],
        ["svvrt"] = [new("1", "svvrt", 5, "")],
        ["svcao"] = [new("1", "svcao", 5, "")],
        ["mogi"] = [new("1", "mogi", 5, "")],
        ["mimk"] = [new("", "mimk", 5, "")],
        ["mida"] = [new("", "mida", 5, "")],
        ["mizd"] = [new("", "mizd", 5, "")],
        ["nact"] = [new("h_237", "nact", 5, "")],
        ["mbmh"] = [new("h_460", "mbmh", 5, ""), new("118", "mbmh", 5, ""), new("", "mbmh", 5, "")],
        ["mkmp"] = [new("", "mkmp", 5, ""), new("84", "mkmp", 5, "")],
        ["pako"] = [new("h_1133", "pako", 5, ""), new("", "pako", 5, "")],
        ["fsbk"] = [new("h_491", "fsbk", 5, ""), new("", "fsbk", 5, "")],
        ["alog"] = [new("h_491", "alog", 5, ""), new("", "alog", 5, "")],
        ["tnik"] = [new("h_1133", "tnik", 5, ""), new("", "tnik", 5, "")],
        ["tenn"] = [new("h_491", "tenn", 5, ""), new("", "tenn", 5, "")],
        ["nine"] = [new("h_1133", "nine", 5, ""), new("", "nine", 5, "")],
        ["lock"] = [new("h_491", "lock", 5, ""), new("", "lock", 5, "")],
        ["hez"] = [new("59", "hez", 5, ""), new("", "hez", 5, "")],
        ["hrsm"] = [new("h_1745", "hrsm", 5, ""), new("", "hrsm", 5, "")],
        ["kv"] = [new("", "kv", 5, ""), new("1", "kv", 5, "")],
        ["timd"] = [new("h_019", "timd", 5, ""), new("", "timd", 5, "")],
        ["xmom"] = [new("h_086", "xmom", 5, ""), new("", "xmom", 5, "")],
        ["stsk"] = [new("h_1605", "stsk", 5, ""), new("", "stsk", 5, "")],
        ["ps"] = [new("h_113", "ps", 5, ""), new("", "ps", 5, "")],
        ["mgold"] = [new("1", "mgold", 5, ""), new("", "mgold", 5, "")],
        ["fcdss"] = [new("1", "fcdss", 5, ""), new("", "fcdss", 5, "")],
        ["sy"] = [new("h_113", "sy", 5, ""), new("", "sy", 5, "")],
        ["murikuri"] = [new("1", "murikuri", 5, ""), new("", "murikuri", 5, "")],
        ["drpt"] = [new("1", "drpt", 5, ""), new("36", "drpt", 5, "")],
        ["moon"] = [new("1", "moon", 5, ""), new("", "moon", 5, "")],
        ["wo"] = [new("1", "wo", 5, ""), new("", "wo", 5, "")],
        ["sods"] = [new("1", "sods", 5, ""), new("", "sods", 5, "")],
        ["sdmua"] = [new("1", "sdmua", 5, ""), new("", "sdmua", 5, "")],
        ["startbd"] = [new("1", "start", 5, ""), new("1", "startbd", 5, "")],
        ["ftav"] = [new("1", "ftav", 5, ""), new("", "ftav", 5, "")],
        ["hnbr"] = [new("h_1664", "hnbr", 5, ""), new("", "hnbr", 5, "")],
        ["olm"] = [new("h_1757", "olm", 5, "e"), new("h_1757", "olm", 5, "")],
        ["san"] = [new("h_796", "san", 5, ""), new("h_796", "san", 5, "z")],
        ["mism"] = [new("", "mism", 5, ""), new("84", "mism", 5, "")],
        ["enki"] = [new("", "enki", 5, ""), new("2", "enki", 5, "")],
        ["saba"] = [new("", "saba", 5, ""), new("h_244", "saba", 5, "")],
        ["nmsl"] = [new("h_1814", "nmsl", 5, "")],
        ["fays"] = [new("55", "fays", 5, "")],
        ["t38"] = [new("55", "t38", 5, ""), new("55", "t038", 3, "")],
        ["jera"] = [new("1", "jera", 5, "")],
        ["mgtd"] = [new("h_1711", "mgtd", 5, "")],
        ["ebon"] = [new("h_1711", "ebon", 5, "")],
        ["sgki"] = [new("1", "sgki", 5, "")],
        ["fns"] = [new("1", "fns", 5, "")],
        ["namh"] = [new("1", "namh", 5, "")],
        ["gvh"] = [new("", "gvh", 5, ""), new("13", "gvh", 5, "")],
        ["hoks"] = [new("", "hoks", 5, "")],
        ["mkck"] = [new("", "mkck", 5, ""), new("", "mkck", 3, "")],
        ["mngs"] = [new("", "mngs", 5, "")],
        ["mird"] = [new("", "mird", 5, ""), new("84", "mird", 5, "")],
        ["yrk"] = [new("118", "yrk", 0, ""), new("118", "yrk", 0, "r")],
        ["abf"] = [new("118", "abf", 0, ""), new("118", "abf", 0, "r")],
        ["mxgs"] = [new("h_068", "mxgs", 5, ""), new("2", "mxgs", 5, "")],
        ["pym"] = [new("h_283", "pym", 5, "")],
        ["wa"] = [new("h_047", "wa", 5, "")],
        ["davk"] = [new("", "davk", 5, ""), new("55", "davk", 5, "")],
    };
    static readonly HashSet<string> Prestige = new("abf abp abs abw afs ama bgn cdc che chn cmi dcv dic dnw docp dom drc dtt esk evo fcp gdl ggen gnab gne gooe gwjac gyan gzap hrv jac jnt job kdk kfne kpb kum lxv mas mbd mgt mrd npv onez ppt prb pxh raw sga shs sim siv trd tre tus vpc yrh yrk".Split(' '));
    static readonly Dictionary<string, string> Codes = PrefixRules();
    static Dictionary<string, string> PrefixRules()
    {
        var prefixes = new Dictionary<string, string>();
        foreach (var m in "stars sdfk silku star sdjs sdnm kmhr sdth kuse sdab sdmm danuhd nyh zozo ftht akdl silks sdam sdde kire shn fsdss fsvss nhdtb nhdtc mist svdvd iesp piyo dldss sun dandy rctd hawa sw ienf gs hbad okb dandan nhvr havd mtvr iesm ftdss okp oks svomn hypn sdnt sdmu nttr fset shyn dvdm miha aege wawa asex namh fns jera sgki".Split(' '))
            prefixes[m] = "1";
        foreach (var m in "dfe wfr ekw wpvr wkd ktb neob enki hunbl cko hnamh chuc chc inot avop".Split(' '))
            prefixes[m] = "2";
        foreach (var m in "bur lol imo scr".Split(' '))
            prefixes[m] = "12";
        foreach (var m in "gvg dsvr gqe gvh ovg yvg rvg".Split(' '))
            prefixes[m] = "13";
        foreach (var m in "mght mond sprd ntrd spbx".Split(' '))
            prefixes[m] = "18";
        foreach (var m in "dfbvr vdd".Split(' '))
            prefixes[m] = "24";
        foreach (var m in "nha msc msa".Split(' '))
            prefixes[m] = "30";
        foreach (var m in "drop dkwt".Split(' '))
            prefixes[m] = "36";
        foreach (var m in "sp".Split(' '))
            prefixes[m] = "42";
        foreach (var m in "davk fays t38 tmavr t28".Split(' '))
            prefixes[m] = "55";
        foreach (var m in "jksr mcsr itsr bdsr husr sgsr".Split(' '))
            prefixes[m] = "57";
        foreach (var m in "gas".Split(' '))
            prefixes[m] = "71";
        foreach (var m in "kmvr umso mida miaa miae miab miad midd midv mimk mird mism mizd xrw ongp mkmp".Split(' '))
            prefixes[m] = "84";
        foreach (var m in "axdvd".Split(' '))
            prefixes[m] = "86";
        foreach (var m in "tv yen".Split(' '))
            prefixes[m] = "100";
        foreach (var m in "umd".Split(' '))
            prefixes[m] = "125";
        foreach (var m in "rd".Split(' '))
            prefixes[m] = "149";
        foreach (var m in "lhtd".Split(' '))
            prefixes[m] = "171";
        foreach (var m in "hsf".Split(' '))
            prefixes[m] = "189";
        foreach (var m in "mbdd".Split(' '))
            prefixes[m] = "301";
        foreach (var m in "kagd".Split(' '))
            prefixes[m] = "422";
        foreach (var m in "gun neo".Split(' '))
            prefixes[m] = "433";
        foreach (var m in "bubb".Split(' '))
            prefixes[m] = "436";
        foreach (var m in "ibw".Split(' '))
            prefixes[m] = "504";
        foreach (var m in "tsds".Split(' '))
            prefixes[m] = "5013";
        foreach (var m in "loota".Split(' '))
            prefixes[m] = "5443";
        foreach (var m in "mwkd".Split(' '))
            prefixes[m] = "5448";
        foreach (var m in "brth flvr11 lvid ftsh vntg shmo".Split(' '))
            prefixes[m] = "5561";
        foreach (var m in "pitv".Split(' '))
            prefixes[m] = "5581";
        foreach (var m in "bndv hodv".Split(' '))
            prefixes[m] = "5642";
        foreach (var m in "acz kck".Split(' '))
            prefixes[m] = "h_019";
        foreach (var m in "wa".Split(' '))
            prefixes[m] = "h_047";
        foreach (var m in "fera jrze jura mesu nuka abba cvdx toen zeaa iqqq hima ferax iga kaad hone".Split(' '))
            prefixes[m] = "h_086";
        foreach (var m in "ktra".Split(' '))
            prefixes[m] = "h_094";
        foreach (var m in "bbacos cb ek kpp spo".Split(' '))
            prefixes[m] = "h_113";
        foreach (var m in "hmnf".Split(' '))
            prefixes[m] = "h_172";
        foreach (var m in "ghkr gtrl ryoj tbb thp".Split(' '))
            prefixes[m] = "h_173";
        foreach (var m in "cha milf pc tsm uta vio".Split(' '))
            prefixes[m] = "h_189";
        foreach (var m in "jukf".Split(' '))
            prefixes[m] = "h_227";
        foreach (var m in "ambi ambs clot hdka nacr nacx nact zmar".Split(' '))
            prefixes[m] = "h_237";
        foreach (var m in "saba supa".Split(' '))
            prefixes[m] = "h_244";
        foreach (var m in "kir ofku spz vnds doki mgdn dmat udak nxg kazk eih".Split(' '))
            prefixes[m] = "h_254";
        foreach (var m in "pym".Split(' '))
            prefixes[m] = "h_283";
        foreach (var m in "rebd".Split(' '))
            prefixes[m] = "h_346";
        foreach (var m in "hsm".Split(' '))
            prefixes[m] = "h_458";
        foreach (var m in "dogd".Split(' '))
            prefixes[m] = "h_496";
        foreach (var m in "iqpa".Split(' '))
            prefixes[m] = "h_574";
        foreach (var m in "tms".Split(' '))
            prefixes[m] = "h_580";
        foreach (var m in "snkh snkp shm jbjb macb dasd".Split(' '))
            prefixes[m] = "h_687";
        foreach (var m in "anda coch gredb prbyb sbmo sprbd thnib ppmn".Split(' '))
            prefixes[m] = "h_706";
        foreach (var m in "zex".Split(' '))
            prefixes[m] = "h_720";
        foreach (var m in "much".Split(' '))
            prefixes[m] = "h_796";
        foreach (var m in "nmk".Split(' '))
            prefixes[m] = "h_897";
        foreach (var m in "vrtm".Split(' '))
            prefixes[m] = "h_910";
        foreach (var m in "hj".Split(' '))
            prefixes[m] = "h_921";
        foreach (var m in "spye".Split(' '))
            prefixes[m] = "h_1000";
        foreach (var m in "oyaj".Split(' '))
            prefixes[m] = "h_1001";
        foreach (var m in "jgaho".Split(' '))
            prefixes[m] = "h_1002";
        foreach (var m in "bdsm".Split(' '))
            prefixes[m] = "h_1096";
        foreach (var m in "hzgd hzhb".Split(' '))
            prefixes[m] = "h_1100";
        foreach (var m in "cafuku cami casmani cafr capi cabe caca".Split(' '))
            prefixes[m] = "h_1116";
        foreach (var m in "vovs gopj vosf vosm".Split(' '))
            prefixes[m] = "h_1127";
        foreach (var m in "crvr".Split(' '))
            prefixes[m] = "h_1155";
        foreach (var m in "goju".Split(' '))
            prefixes[m] = "h_1165";
        foreach (var m in "ss".Split(' '))
            prefixes[m] = "h_1231";
        foreach (var m in "milk".Split(' '))
            prefixes[m] = "h_1240";
        foreach (var m in "kiwvr".Split(' '))
            prefixes[m] = "h_1248";
        foreach (var m in "tpvr tprm".Split(' '))
            prefixes[m] = "h_1256";
        foreach (var m in "mtes".Split(' '))
            prefixes[m] = "h_1300";
        foreach (var m in "tg".Split(' '))
            prefixes[m] = "h_1304";
        foreach (var m in "pydvr".Split(' '))
            prefixes[m] = "h_1321";
        foreach (var m in "skmj".Split(' '))
            prefixes[m] = "h_1324";
        foreach (var m in "wvr9c".Split(' '))
            prefixes[m] = "h_1337";
        foreach (var m in "nsm".Split(' '))
            prefixes[m] = "h_1342";
        foreach (var m in "gnax".Split(' '))
            prefixes[m] = "h_1345";
        foreach (var m in "komz".Split(' '))
            prefixes[m] = "h_1368";
        foreach (var m in "arso".Split(' '))
            prefixes[m] = "h_1378";
        foreach (var m in "dinm".Split(' '))
            prefixes[m] = "h_1386";
        foreach (var m in "ad".Split(' '))
            prefixes[m] = "h_1416";
        foreach (var m in "clo bth".Split(' '))
            prefixes[m] = "h_1435";
        foreach (var m in "fgan".Split(' '))
            prefixes[m] = "h_1440";
        foreach (var m in "com pyu".Split(' '))
            prefixes[m] = "h_1462";
        foreach (var m in "hmvf stvf".Split(' '))
            prefixes[m] = "h_1472";
        foreach (var m in "siror".Split(' '))
            prefixes[m] = "h_1492";
        foreach (var m in "bank".Split(' '))
            prefixes[m] = "h_1495";
        foreach (var m in "pm".Split(' '))
            prefixes[m] = "h_1526";
        foreach (var m in "can".Split(' '))
            prefixes[m] = "h_1533";
        foreach (var m in "ftvr".Split(' '))
            prefixes[m] = "h_1553";
        foreach (var m in "csdx".Split(' '))
            prefixes[m] = "h_1558";
        foreach (var m in "shind".Split(' '))
            prefixes[m] = "h_1560";
        foreach (var m in "mol".Split(' '))
            prefixes[m] = "h_1563";
        foreach (var m in "nkkvr".Split(' '))
            prefixes[m] = "h_1569";
        foreach (var m in "ftuj".Split(' '))
            prefixes[m] = "h_1573";
        foreach (var m in "sgkx".Split(' '))
            prefixes[m] = "h_1575";
        foreach (var m in "favkh fbcpv".Split(' '))
            prefixes[m] = "h_1577";
        foreach (var m in "ein".Split(' '))
            prefixes[m] = "h_1587";
        foreach (var m in "cubex fanq fanx papak".Split(' '))
            prefixes[m] = "h_1593";
        foreach (var m in "spro".Split(' '))
            prefixes[m] = "h_1594";
        foreach (var m in "mgtd ebon".Split(' '))
            prefixes[m] = "h_1711";
        foreach (var m in "nmsl".Split(' '))
            prefixes[m] = "h_1814";
        return prefixes;
    }
}
