namespace MoaPlay;

public sealed record SavedTag(string Text, string[] Sources, string Current);
public sealed record TagLook(string Label = "", int Color = 0, bool Hidden = false);
public sealed record TagCatalog
{
    public Dictionary<string, TagLook> Rules { get; init; } = new(StringComparer.Ordinal);
    internal static readonly string[] Colors = [Ui.Green, "#75BFFF", "#FFD16D", "#EC93BC", "#B9A2FF", "#FF956E", "#86D37C"];
    internal static readonly string[] Palette = ["기본 민트", "하늘", "노랑", "분홍", "보라", "주황", "연두"];
    internal static string Manual(string name) => "local:" + GenreTerms.Key(name);
    internal string Label(string id, string fallback) => Rules.GetValueOrDefault(id)?.Label is { Length: > 0 } s ? s : fallback;
    internal bool IsHidden(string id) => Rules.GetValueOrDefault(id)?.Hidden == true;
    internal string? Ink(IEnumerable<string> sources)
    {
        foreach (var key in sources)
            if (Rules.TryGetValue(key, out var style) && style.Color != 0) return Colors[style.Color];
        return null;
    }
    internal void Validate()
    {
        if (Rules == null || Rules.Count > 50000 || Rules.Any(x => !ValidId(x.Key) || x.Value == null ||
            x.Value.Color < 0 || x.Value.Color >= Colors.Length || x.Value.Label != "" && !GenreTerms.ValidText(x.Value.Label, 64)))
            throw new InvalidDataException("태그 관리 정보를 확인하세요.");
    }
    internal static bool ValidId(string? id) => !string.IsNullOrEmpty(id) && id.Length <= 2050 &&
        (id.StartsWith("local:", StringComparison.Ordinal) || id.StartsWith("id:", StringComparison.Ordinal) || id.StartsWith("jp:", StringComparison.Ordinal));
}

public sealed partial class Preferences
{
    public TagCatalog Tags { get; set; } = new();
}
internal sealed record TagInfo(string Name, string[] Sources, string[] Aliases, int Movies, long Plays, double Stars, bool Hidden, int Color)
{
    internal string Kind => Origin(Sources);
    internal static string Origin(string[]? keys) => keys is not { Length: > 0 } ? "이름으로 검색" :
        keys.All(x => x.StartsWith("local:")) ? "수동" : keys.Any(x => x.StartsWith("local:")) ? "수동 + FANZA" : "FANZA";
}
public sealed partial class Library
{
    internal string[]? TagKeys(string name, bool visibleOnly = false)
    {
        if (name == "") return null;
        var keys = Items.SelectMany(m => m.LinkedTags()).Where(g => GenreTerms.TagEquality.Equals(g.Name, name))
            .SelectMany(x => x.Sources).Where(k => !visibleOnly || !Settings.Tags.IsHidden(k)).Distinct().Order(StringComparer.Ordinal).ToArray();
        return keys.Length == 0 ? null : keys;
    }
    // Resolve tags from the old catalog before changing any names. A saved
    // label search remembers the identities it matched, including synonyms.
    // A missing label stays unbound and can be selected in the list editor.
    List<SmartList> BindTagRules(IEnumerable<SmartList> source)
    {
        var plans = source.ToList();
        var needed = new HashSet<string>(StringComparer.Ordinal);
        var submitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plan in plans)
        {
            var f = plan.Criteria;
            if (f.ExactTag != "" && f.TagSources == null) submitted.Add(GenreTerms.Key(f.ExactTag));
            needed.UnionWith(f.ExactWords().Except(f.BoundTerms?.Select(x => x.Text) ?? []));
        }
        var byLabel = new Dictionary<string, HashSet<string>>();
        var byAlias = new Dictionary<string, HashSet<string>>();
        static void Add(Dictionary<string, HashSet<string>> map, string word, TagGroup group)
        {
            if (!map.TryGetValue(word, out var keys)) map[word] = keys = new(StringComparer.Ordinal);
            keys.UnionWith(group.Sources);
        }
        if (needed.Count > 0 || submitted.Count > 0)
            foreach (var tag in Items.SelectMany(m => m.LinkedTags()))
            {
                string label = GenreTerms.Key(tag.Name);
                if (submitted.Contains(label)) Add(byLabel, label, tag);
                if (needed.Count > 0)
                    foreach (var alias in tag.Aliases.Select(GenreTerms.Key))
                        if (needed.Contains(alias)) Add(byAlias, alias, tag);
            }
        return plans.Select(plan =>
        {
            var f = plan.Criteria;
            var identity = f.TagSources;
            if (identity == null && f.ExactTag != "" && byLabel.TryGetValue(GenreTerms.Key(f.ExactTag), out var found))
                identity = found.Order(StringComparer.Ordinal).ToArray();
            var known = f.BoundTerms?.ToDictionary(t => t.Text);
            var terms = new List<SavedTag>();
            foreach (var word in f.ExactWords())
            {
                if (known != null && known.TryGetValue(word, out var entry)) terms.Add(entry);
                else if (byAlias.TryGetValue(word, out var keys)) terms.Add(new(word, keys.Order(StringComparer.Ordinal).ToArray(), ""));
            }
            var bindings = terms.Count == 0 ? null : f.BoundTerms?.SequenceEqual(terms) == true ? f.BoundTerms : terms.ToArray();
            if (f.TagSources == identity && bindings == f.BoundTerms) return plan;
            return plan with { Criteria = f with { TagSources = identity, BoundTerms = bindings } };
        }).ToList();
    }

    internal TagInfo[] TagIndex(int mode = 0)
    {
        bool Includes(string id) => mode switch
        {
            1 => id.StartsWith("local:"),
            2 => !id.StartsWith("local:"),
            3 => Settings.Tags.IsHidden(id),
            _ => true
        };
        var pairs = Items.SelectMany(m => m.LinkedTags().Select(g => (Film: m, Tag: g)))
            .Where(pair => mode == 0 || pair.Tag.Sources.Any(Includes));
        return pairs.GroupBy(x => x.Tag.Name, GenreTerms.TagEquality).Select(g =>
        {
            var keys = g.SelectMany(x => x.Tag.Sources).Where(Includes).Distinct().ToArray();
            var stars = g.Where(x => x.Film.Rating > 0).Select(x => x.Film.Rating).DefaultIfEmpty().Average();
            var aliases = g.SelectMany(x => x.Tag.Aliases).Distinct().ToArray();
            return new TagInfo(g.Key, keys, aliases, g.Count(), g.Sum(x => (long)x.Film.Plays), stars, keys.All(Settings.Tags.IsHidden),
                keys.Select(k => Settings.Tags.Rules.GetValueOrDefault(k)?.Color ?? 0).FirstOrDefault(c => c != 0));
        }).OrderByDescending(t => t.Movies).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    SavedTags PlanTags(Dictionary<string, string> terms, TagCatalog tags, string? mergeName = null)
    {
        tags.Validate();
        var plans = BindTagRules(Settings.SmartLists);
        if (plans.Any(p => p.Criteria.TagSources != null || p.Criteria.BoundTerms != null))
        {
            var labels = new Dictionary<string, string>();
            var p = Settings.Snapshot();
            p.Tags = tags;
            foreach (var m in Items)
            {
                var copy = m.Copy();
                copy.Options = p;
                copy.GenreNames = terms;
                foreach (var group in copy.LinkedTags())
                    foreach (var source in group.Sources) labels[source] = group.Name;
            }
            // Only an explicit merge may broaden a saved rule. A translation
            // can coincide with a local name without changing its identity.
            var byLabel = labels.ToLookup(x => x.Value, x => x.Key, GenreTerms.TagEquality);
            (string Display, string[] Sources) Update(string display, string[] sources)
            {
                var names = sources.Where(labels.ContainsKey).Select(x => labels[x]).Distinct(GenreTerms.TagEquality).ToArray();
                if (names.Length == 0) return (display, sources);
                string after = string.Join(" / ", names);
                if (!string.IsNullOrEmpty(mergeName) && names.Contains(mergeName, GenreTerms.TagEquality))
                    sources = sources.Concat(byLabel[mergeName]).Distinct().Order(StringComparer.Ordinal).ToArray();
                return (after.Length <= 2000 ? after : display, sources);
            }
            plans = plans.Select(plan =>
            {
                var f = plan.Criteria;
                if (f.TagSources != null)
                {
                    var exact = Update(f.ExactTag, f.TagSources);
                    f = f with { ExactTag = exact.Display, TagSources = exact.Sources };
                }
                if (f.BoundTerms != null)
                    f = f with
                    {
                        BoundTerms = f.BoundTerms.Select(t =>
                    {
                        var next = Update(t.Current, t.Sources);
                        return t with { Current = next.Display, Sources = next.Sources };
                    }).ToArray()
                    };
                return plan with { Criteria = f };
            }).ToList();
        }
        return new SavedTags(terms, tags, plans);
    }
    void ChangeTagSettings(Dictionary<string, string> terms, TagCatalog tags, string? mergeName = null)
        => CommitTagPlan(PlanTags(terms, tags, mergeName));
    void CommitTagPlan(SavedTags nextTags)
    {
        var (terms, tags, _) = nextTags;
        var touched = tags.Rules.Keys.Union(Settings.Tags.Rules.Keys)
            .Where(k => tags.Rules.GetValueOrDefault(k) != Settings.Tags.Rules.GetValueOrDefault(k))
            .Select(k => $"{Settings.Tags.Label(k, k)}  →  {tags.Label(k, k)}{(tags.IsHidden(k) ? "  ·  숨김" : "")}")
            .Concat(terms.Keys.Union(Settings.GenreNames.Keys).Where(k => terms.GetValueOrDefault(k) != Settings.GenreNames.GetValueOrDefault(k))
                .Select(k => $"{Settings.GenreNames.GetValueOrDefault(k, k)}  →  {terms.GetValueOrDefault(k, k)}"));
        UpdateWorkspace(tx =>
        {
            StageSettings(tx, nextTags.Put);
            RecordEdit(tx, Guid.NewGuid().ToString("N"), "태그 관리", "tags", "", SavedTags.Read(Settings),
                nextTags, "태그 표시와 저장된 조건\n" + string.Join("\n", touched.Take(30)));
        });
        nextTags.Put(Settings);
        foreach (var movie in Items) movie.GenreNames = terms;
    }
    internal SavedTags PlanStyles(IEnumerable<string> sources, string? name, int? color, bool? hidden)
    {
        var rules = new Dictionary<string, TagLook>(Settings.Tags.Rules);
        foreach (var key in sources.Distinct())
        {
            var old = rules.GetValueOrDefault(key) ?? new TagLook();
            var updated = new TagLook(name ?? old.Label, color ?? old.Color, hidden ?? old.Hidden);
            if (updated == new TagLook()) rules.Remove(key);
            else rules[key] = updated;
        }
        return PlanTags(Settings.GenreNames, new TagCatalog { Rules = rules }, name);
    }
    internal void StyleTags(IEnumerable<string> sources, string? name, int? color, bool? hidden, SavedTags? preview = null, System.Windows.Window? owner = null)
    {
        var next = PlanStyles(sources, name, color, hidden);
        if (preview != null)
        {
            if (Recovery.Signature(next) != Recovery.Signature(preview))
                throw new InvalidDataException("태그나 저장된 조건이 바뀌었습니다. 다시 미리보기를 확인하세요.");
            SafetyBackup("before-tags", owner);
            if (Recovery.Signature(PlanStyles(sources, name, color, hidden)) != Recovery.Signature(preview))
                throw new InvalidDataException("백업하는 동안 태그가 바뀌었습니다. 다시 확인하세요.");
        }
        CommitTagPlan(next);
    }
    internal int RemoveTags(IEnumerable<Movie> selection, IEnumerable<string> sources)
    {
        var keys = sources.ToHashSet(StringComparer.Ordinal);
        var changes = new List<(Movie Original, Movie Next)>();
        foreach (var movie in selection.DistinctBy(m => m.Key))
        {
            if (!ReferenceEquals(movie, FindMovie(movie.Key))) throw new InvalidDataException("영상이 변경되었습니다. 다시 선택하세요.");
            var copy = movie.Copy();
            copy.Tags = movie.Tags.Where(x => !keys.Contains(TagCatalog.Manual(x))).ToArray();
            copy.HiddenGenres = movie.HiddenGenres.Concat((movie.Online?.Genres ?? []).Select(g => g.Key).Where(keys.Contains))
                .Distinct().ToArray();
            if (copy.Tags.Length == movie.Tags.Length && copy.HiddenGenres.Length == movie.HiddenGenres.Length) continue;
            copy.Edited = true;
            copy.CheckTags();
            changes.Add((movie, copy));
        }
        UpdateWorkspace(tx =>
        {
            var batch = Guid.NewGuid().ToString("N");
            foreach (var (original, next) in changes)
            {
                Save(next, tx);
                RecordEdit(tx, batch, "태그 일괄 제거", "names", original.Key, SavedNames.Read(original), SavedNames.Read(next), NamePreview.Diff(original, next));
            }
        });
        foreach (var (movie, copy) in changes)
        {
            movie.Tags = copy.Tags;
            movie.HiddenGenres = copy.HiddenGenres;
            movie.Edited = true;
        }
        return changes.Count;
    }
}
