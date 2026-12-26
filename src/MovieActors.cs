using System.Text.Json.Serialization;

namespace MoaPlay;

public sealed partial class Movie
{
    internal ActorDirectory? DirectoryIndex;
    readonly record struct RawCastKey(string[] Names, Dictionary<string, string[]> Aliases, string[] Hidden, Credit[]? Cast,
        Dictionary<string, string>? Links, Dictionary<string, PersonEdit>? Edits);
    RawCastKey sourceKey;
    CastInput[]? sources;
    CastInput[]? renderedSources;
    ActorDirectory? renderedDirectory;
    int renderedRevision;
    CastLine[]? lines;
    internal bool SourceChanged => sources != null && (sourceKey.Names != Actors || sourceKey.Hidden != HiddenCredits || sourceKey.Aliases != Aliases || sourceKey.Cast != Online?.Cast);
    internal bool SameCreditSources(Movie movie) => Actors == movie.Actors && HiddenCredits == movie.HiddenCredits &&
        Aliases == movie.Aliases && Online?.Cast == movie.Online?.Cast;
    internal CastInput[] RawPeople()
    {
        var book = DirectoryIndex?.Book;
        var key = new RawCastKey(Actors, Aliases, HiddenCredits, Online?.Cast, book?.Links, book?.Edits);
        if (sources != null && key == sourceKey)
            return sources;
        var raw = new List<CastInput>();
        foreach (var actor in Actors.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] names = Spelling.Variants((Aliases.GetValueOrDefault(actor) ?? []).Prepend(actor));
            raw.Add(new(ActorKey.Local(actor), actor, names, [actor], []));
        }
        if (Online?.Cast.Length > 0)
        {
            var credits = Online.Cast.Where(c => !HiddenCredits.Contains(CreditKey(c), StringComparer.OrdinalIgnoreCase))
                .Select(c => new CastInput(ActorKey.For(c), c.Display, Spelling.Variants(c.Names()), [], [c])).ToArray();
            // A unique local + catalog spelling in one file is a single credit on that file.
            // Never use this to infer an identity on a different film or across two catalog IDs.
            if (raw.Count == 0)
                raw.AddRange(credits);
            else
            {
                var matches = new Dictionary<string, HashSet<int>>();
                for (int i = 0; i < raw.Count; i++)
                {
                    if (book?.Bound(raw[i].Key) == true)
                        continue;
                    foreach (var name in raw[i].Names.Select(Spelling.Compact).Where(n => n != ""))
                    {
                        if (!matches.TryGetValue(name, out var slots))
                            matches[name] = slots = [];
                        slots.Add(i);
                    }
                }
                var candidates = credits.Select(c => c.Names.Select(Spelling.Compact).Where(matches.ContainsKey)
                    .SelectMany(n => matches[n]).Distinct().Take(2).ToArray()).ToArray();
                var freq = candidates.SelectMany(x => x).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
                for (int i = 0; i < credits.Length; i++)
                {
                    var c = credits[i];
                    if (candidates[i] is [int slot] && freq[slot] == 1)
                    {
                        var local = raw[slot];
                        raw[slot] = c with
                        {
                            Label = local.Label,
                            Local = local.Local,
                            Names = Spelling.Variants(local.Names.Concat(c.Names))
                        };
                    }
                    else
                        raw.Add(c);
                }
            }
        }
        sourceKey = key;
        return sources = raw.ToArray();
    }
    internal CastLine[] ActorLines()
    {
        var rows = RawPeople();
        int rev = DirectoryIndex?.Revision ?? 0;
        if (lines != null && renderedSources == rows && renderedDirectory == DirectoryIndex && renderedRevision == rev)
            return lines;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CastLine>();
        foreach (var g in rows.GroupBy(r => DirectoryIndex?.Book.Group(r.Key) ?? r.Key))
        {
            var actor = DirectoryIndex?.Find(g.Key);
            string label = actor?.Name ?? g.First().Label;
            string credited = string.Join(" · ", g.SelectMany(r => r.Local.Concat(r.Credits.Select(c => c.Display))).DistinctBy(Spelling.Compact));
            if (actor != null && actor.Members.Length == 1 && actor.Primary.Edit.Name == "" && g.First().Local.Length > 0 && g.First().Credits.Length > 0)
                label = g.First().Label;
            if (!used.Add(label))
            {
                string id = ActorKey.Id(g.Key);
                string extra = id != "" ? "FANZA " + id : "직접 등록";
                var alternate = label + " (" + extra + ")";
                for (int i = 2; !used.Add(alternate); i++)
                    alternate = label + " (" + extra + " " + i + ")";
                label = alternate;
            }
            var names = actor?.Names ?? g.SelectMany(x => x.Names).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // A copy being edited may not have been imported into the directory yet.
            if (actor != null && (DirectoryIndex?.IsCurrent(this) != true && g.Any(s => s.Names.Any(n => !names.Contains(n)))))
                names = names.Concat(g.SelectMany(x => x.Names)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string photo = actor?.Picture ?? g.SelectMany(p => p.Credits).Select(c => c.Portrait).FirstOrDefault(File.Exists) ?? "";
            result.Add(new(g.Key, label, credited, names, photo, g.ToArray()));
        }
        renderedSources = rows;
        renderedRevision = rev;
        renderedDirectory = DirectoryIndex;
        return lines = result.ToArray();
    }
    [JsonIgnore] public string[] CastNames => ActorLines().Select(x => x.Label).ToArray();
    [JsonIgnore] public IEnumerable<string> AllActorNames => ActorLines().SelectMany(x => x.Names.Prepend(x.Label));
    public IEnumerable<string> ActorAliases(string display) => ActorLines().FirstOrDefault(x => x.Label == display)?.Names ?? [];
    public Dictionary<string, string[]> People() => ActorLines().ToDictionary(p => p.Label, p => p.Names, StringComparer.OrdinalIgnoreCase);
    internal bool IncludesPerson(string node) => ActorLines().Any(x => x.Key == (DirectoryIndex?.Book.Group(node) ?? node));

    public void EditCast(string[] names, string[]? opened = null)
    {
        var wanted = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shown = opened?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hidden = HiddenCredits.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var manual = new List<string>();
        foreach (var row in ActorLines())
        {
            if (wanted.Remove(row.Label) || shown != null && !shown.Contains(row.Label))
            {
                manual.AddRange(row.Sources.SelectMany(s => s.Local));
                continue;
            }
            foreach (var credit in row.Sources.SelectMany(s => s.Credits))
                hidden.Add(CreditKey(credit));
        }
        foreach (string name in names.Where(wanted.Remove))
        {
            string normalized = Spelling.Compact(name);
            var matches = (Online?.Cast ?? []).Where(c => hidden.Contains(CreditKey(c)) &&
                (c.Names().Any(n => Spelling.Compact(n) == normalized) ||
                 DirectoryIndex?.Find(ActorKey.For(c)) is { } actor && Spelling.Compact(actor.Name) == normalized)).ToArray();
            if (matches.Length > 0 && matches.Select(c => DirectoryIndex?.Book.Group(ActorKey.For(c)) ?? ActorKey.For(c)).Distinct().Count() == 1)
                foreach (var c in matches)
                    hidden.Remove(CreditKey(c));
            else
                manual.Add(name);
        }
        Actors = manual.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        HiddenCredits = hidden.ToArray();
    }
}

