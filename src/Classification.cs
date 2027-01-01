using System.Globalization;
using System.Text.Json.Serialization;

namespace MoaPlay;

public enum RuleField { Title, File, Folder, Code, Studio, Actor, Tag, Height, Minutes, Subtitle, Stars, Plays, Year }
public enum RuleCompare { Contains, EqualsText, Starts, AtLeast, AtMost, Has, Missing }
public sealed record RuleTerm(RuleField Field, RuleCompare Compare, string Text)
{
    internal static readonly string[] Fields = ["제목", "파일 이름", "폴더 경로", "품번", "제작사", "배우", "태그", "세로 해상도(px)", "길이(분)", "자막", "영상 별점", "영상 재생수", "출시 연도"];
    internal static readonly string[] Operations = ["포함", "일치", "시작", "이상", "이하", "있음", "없음"];
    internal bool Header => Field is RuleField.Height or RuleField.Minutes;
    internal string Summary => Fields[(int)Field] + " " + Text + " " + Operations[(int)Compare];
    internal static RuleCompare[] Modes(RuleField f) => f switch
    {
        RuleField.Subtitle => [RuleCompare.Has, RuleCompare.Missing],
        RuleField.Height or RuleField.Minutes or RuleField.Stars or RuleField.Plays or RuleField.Year =>
            [RuleCompare.AtLeast, RuleCompare.AtMost, RuleCompare.EqualsText],
        _ => [RuleCompare.Contains, RuleCompare.EqualsText, RuleCompare.Starts, RuleCompare.Has, RuleCompare.Missing]
    };
    bool Number(out double value) => double.TryParse(Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value) && value >= 0;
    internal void Check()
    {
        if (!Enum.IsDefined(Field) || !Modes(Field).Contains(Compare) || Text == null || Text.Length > 500 || Text.Any(char.IsControl) ||
            Compare is not (RuleCompare.Has or RuleCompare.Missing) && (string.IsNullOrWhiteSpace(Text) ||
                Modes(Field)[0] == RuleCompare.AtLeast && !Number(out _)))
            throw new InvalidDataException("조건의 검색어나 숫자를 확인하세요. 소수점은 점으로 구분합니다.");
    }
    internal bool Test(Movie m)
    {
        if (Field == RuleField.Subtitle) return m.Captioned == (Compare == RuleCompare.Has);
        if (Modes(Field)[0] == RuleCompare.AtLeast)
        {
            double value = Field switch
            {
                RuleField.Height => m.Height, RuleField.Minutes => m.Duration / 60,
                RuleField.Stars => m.Rating, RuleField.Plays => m.Plays,
                _ => int.TryParse(m.Year, out int year) ? year : 0
            };
            if (value <= 0 && Field is RuleField.Height or RuleField.Minutes or RuleField.Year || !Number(out double n)) return false;
            return Compare == RuleCompare.AtLeast ? value >= n : Compare == RuleCompare.AtMost ? value <= n : Math.Abs(value - n) < .00001;
        }
        IEnumerable<string> fields = Field switch
        {
            RuleField.Title => [m.DisplayTitle, m.Title, m.Online?.TitleJa ?? ""],
            RuleField.File => [Path.GetFileName(m.FilePath)], RuleField.Folder => [Path.GetDirectoryName(m.FilePath) ?? ""],
            RuleField.Code => [m.Code], RuleField.Studio => [m.DisplayStudio, m.Maker],
            RuleField.Actor => m.AllActorNames, RuleField.Tag => m.AllTagNames, _ => []
        };
        if (Compare is RuleCompare.Has or RuleCompare.Missing)
            return fields.Any(v => !string.IsNullOrWhiteSpace(v)) == (Compare == RuleCompare.Has);
        string needle = Times.Normal(Text.Trim());
        return fields.Select(Times.Normal).Any(v => Compare switch
        {
            RuleCompare.Starts => v.StartsWith(needle, StringComparison.Ordinal),
            RuleCompare.EqualsText => v == needle,
            _ => v.Contains(needle, StringComparison.Ordinal)
        });
    }
}
public sealed record FilingRule(string Id, string Name, RuleTerm[] Conditions, RuleTerm[] Except, string Tags, string Actors,
    string Shelf = "", bool Any = false, bool Stop = false, bool Automatic = true, bool Enabled = true)
{
    internal bool NeedsHeader => Conditions.Concat(Except).Any(c => c.Header);
    internal bool Matches(Movie m) => Enabled && !Except.Any(x => x.Test(m)) &&
        (Any ? Conditions.Any(x => x.Test(m)) : Conditions.All(x => x.Test(m)));
    internal static void Check(List<FilingRule> rules)
    {
        if (rules == null || rules.Count > 128 || rules.Any(r => r == null) || rules.Select(r => r.Id).Distinct().Count() != rules.Count)
            throw new InvalidDataException("분류 규칙을 128개까지 저장할 수 있습니다.");
        foreach (var r in rules)
        {
            if (!Guid.TryParseExact(r.Id, "N", out _) || string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 64 || r.Name.Any(char.IsControl) ||
                r.Conditions is not { Length: > 0 and <= 20 } || r.Except is not { Length: <= 20 } ||
                r.Conditions.Concat(r.Except).Any(c => c == null) || !SceneMark.Clean(r.Tags) || !SceneMark.Clean(r.Actors) ||
                r.Shelf != "" && !Guid.TryParseExact(r.Shelf, "N", out _) ||
                r.Shelf == "" && Times.Names(r.Tags).Length + Times.Names(r.Actors).Length == 0 ||
                Times.Names(r.Tags).Concat(Times.Names(r.Actors)).Any(t => t.Length > 400))
                throw new InvalidDataException("규칙 이름, 조건과 추가할 태그·배우·컬렉션 중 하나 이상을 확인하세요.");
            foreach (var test in r.Conditions.Concat(r.Except)) test.Check();
        }
    }
}

public sealed partial class Preferences
{
    public List<FilingRule> FilingRules { get; set; } = [];
    [JsonIgnore] internal bool NeedsRuleProbe => FilingRules.Any(r => r.Enabled && r.Automatic && r.NeedsHeader);
}

public sealed partial class Movie
{
    // Do not re-add removed or undone labels when another online field arrives.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AppliedRules { get; set; }
}

internal sealed record RuleChange(Movie Movie, SavedNames Before, SavedNames After, string[] Shelves, string[] Matched, string Text);
internal sealed record RulePreview(List<FilingRule> Rules, Movie[] Films, RuleChange[] Changes, bool Auto);
internal sealed record AddedMembers(string Id, string Name, string[] Keys);

public sealed partial class Library
{
    internal RulePreview Classify(IEnumerable<Movie> input, List<FilingRule>? selected = null, bool automatic = false)
    {
        var rules = selected ?? Settings.FilingRules;
        FilingRule.Check(rules);
        var enabled = rules.Where(r => r.Enabled && (!automatic || r.Automatic)).ToArray();
        var films = input.DistinctBy(m => m.Key).ToArray();
        var shelves = Settings.Shelves.Where(s => !s.Scenes && enabled.Any(r => r.Shelf == s.Id)).ToDictionary(s => s.Id);
        var members = shelves.ToDictionary(p => p.Key, p => p.Value.Items.Select(i => i.Key).ToHashSet());
        var changes = new List<RuleChange>();
        foreach (var m in films)
        {
            if (FindMovie(m.Key) != m) throw new InvalidDataException("보관함이 바뀌었습니다. 다시 확인하세요.");
            if (m.DetachedFrom != null || m.NeedsFileCheck || automatic && m.Unavailable) continue;
            var hits = new List<FilingRule>();
            foreach (var r in enabled)
            {
                if (automatic && r.NeedsHeader && (m.Height <= 0 || m.Duration <= 0) &&
                    r.Conditions.Concat(r.Except).Any(c => c.Field == RuleField.Height && m.Height <= 0 || c.Field == RuleField.Minutes && m.Duration <= 0)) continue;
                if (!r.Matches(m)) continue;
                if (!automatic || !(m.AppliedRules ?? []).Contains(r.Id)) hits.Add(r);
                if (r.Stop) break;
            }
            if (hits.Count == 0) continue;
            var ids = hits.Select(r => r.Shelf).Where(id => id != "" && members.TryGetValue(id, out var set) && !set.Contains(m.Key)).Distinct().ToArray();
            var copy = m.Copy();
            // Append only. Keep manual names, aliases and hidden FANZA credits in place.
            var tags = m.AllTagNames.Select(GenreTerms.Key).ToHashSet();
            var actors = m.AllActorNames.Select(Spelling.Compact).ToHashSet();
            if (m.HiddenGenres.Length > 0)
                foreach (var g in m.Online?.Genres ?? [])
                    if (m.HiddenGenres.Contains(g.Key)) tags.Add(GenreTerms.Key(g.Display(m.GenreNames)));
            if (m.HiddenCredits.Length > 0)
                foreach (var credit in m.Online?.Cast ?? [])
                    if (m.HiddenCredits.Contains(string.IsNullOrEmpty(credit.Id) ? credit.Original : credit.Id, StringComparer.OrdinalIgnoreCase))
                        actors.UnionWith(credit.Names().Select(Spelling.Compact));
            var extraTags = hits.SelectMany(r => Times.Names(r.Tags)).Where(s => tags.Add(GenreTerms.Key(s))).ToArray();
            var extraActors = hits.SelectMany(r => Times.Names(r.Actors)).Where(s => actors.Add(Spelling.Compact(s))).ToArray();
            if (extraActors.Length + extraTags.Length + ids.Length == 0) continue;
            copy.Actors = [..m.Actors, ..extraActors];
            copy.Tags = [..m.Tags, ..extraTags];
            copy.Edited |= extraActors.Length + extraTags.Length > 0;
            copy.CheckTags();
            string detail = NamePreview.Diff(m, copy) + (ids.Length == 0 ? "" : "\n컬렉션 추가    " + string.Join(", ", ids.Select(id => shelves[id].Name))) +
                "\n규칙    " + string.Join("  →  ", hits.Select(r => r.Name));
            changes.Add(new(m, SavedNames.Read(m), SavedNames.Read(copy), ids, hits.Select(r => r.Id).ToArray(), detail));
        }
        return new(rules, films, changes.ToArray(), automatic);
    }

    internal int ApplyClassification(RulePreview preview)
    {
        if (preview.Changes.Length == 0) return 0;
        if (!preview.Auto)
        {
            var fresh = Classify(preview.Films, preview.Rules);
            string Snapshot(RulePreview plan) => Encode(plan.Changes.Select(c => new { c.Movie.Key, c.Before, c.After, c.Shelves, c.Matched, c.Text }));
            if (Snapshot(fresh) != Snapshot(preview)) throw new InvalidDataException("미리보기 이후 정보가 바뀌었습니다. 다시 확인하세요.");
        }
        var id = Guid.NewGuid().ToString("N");
        var rows = preview.Changes;
        var additions = rows.SelectMany(c => c.Shelves.Select(k => (k, c.Movie.Key))).ToLookup(x => x.k, x => x.Key);
        var shelves = Settings.Shelves.Select(s => !additions.Contains(s.Id) ? s :
            s with { Items = [.. s.Items, .. additions[s.Id].Select(key => new ShelfItem(key))] }).ToList();
        var applied = new List<(Movie Film, Movie Next)>();
        string label = preview.Auto ? "자동 분류" : "분류 규칙 적용";
        UpdateWorkspace(tx =>
        {
            if (additions.Count > 0)
            {
                StageSettings(tx, p => p.Shelves = shelves);
                foreach (var s in shelves.Where(s => additions.Contains(s.Id)))
                    RecordEdit(tx, id, label, "rule-shelf", s.Id, new AddedMembers(s.Id, s.Name, []),
                        new AddedMembers(s.Id, s.Name, additions[s.Id].ToArray()), $"{s.Name}   ·   {additions[s.Id].Count():N0}편 추가");
            }
            foreach (var c in rows)
            {
                var copy = c.Movie.Copy();
                c.After.Put(copy);
                copy.AppliedRules = (copy.AppliedRules ?? []).Concat(c.Matched).Distinct().Where(k => preview.Rules.Any(r => r.Id == k)).ToArray();
                Save(copy, tx);
                RecordEdit(tx, id, label, "names", copy.Key, c.Before, c.After, c.Text);
                applied.Add((c.Movie, copy));
            }
        });
        if (additions.Count > 0) Settings.Shelves = shelves;
        foreach (var (film, copy) in applied) { SavedNames.Read(copy).Put(film); film.AppliedRules = copy.AppliedRules; }
        ActorsIndex.Invalidate();
        return rows.Length;
    }

    internal void RunRules(IEnumerable<Movie> records)
    {
        if (!Settings.FilingRules.Any(r => r.Enabled && r.Automatic)) return;
        try { ApplyClassification(Classify(records, automatic: true)); }
        catch (Exception ex) { Paths.Log("auto-rules", ex); }
    }
}
