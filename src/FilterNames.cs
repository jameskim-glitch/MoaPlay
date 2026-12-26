namespace MoaPlay;

public sealed partial class Movie
{
    // The cast and tag arrays are replaced by ActorLines/LinkedTags on edits, alias
    // merges and translation changes. Keying these caches by the rendered arrays
    // also handles a movie copied by the scanner without keeping old search results.
    CastLine[]? actorFilterSource;
    TagGroup[]? tagFilterSource;
    string[] actorKeys = [], tagKeys = [], tagLabels = [];
    TagGroup[]? tagLabelSource;
    static bool MatchNames(string[] options, string[] terms)
    {
        foreach (string term in terms)
        {
            bool found = false;
            foreach (string option in options)
            {
                if (!option.Contains(term, StringComparison.Ordinal))
                    continue;
                found = true;
                break;
            }
            if (!found)
                return false;
        }
        return true;
    }
    internal bool HasActorLabel(string name)
    {
        foreach (var person in ActorLines())
            if (person.Label.Equals(name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
    internal bool MatchesTagLabel(string key)
    {
        var groups = LinkedTags();
        if (!ReferenceEquals(tagLabelSource, groups))
        {
            tagLabels = groups.Select(g => GenreTerms.Key(g.Name)).ToArray();
            tagLabelSource = groups;
        }
        return Array.IndexOf(tagLabels, key) >= 0;
    }
    internal bool MatchesActors(string[] terms)
    {
        var cast = ActorLines();
        if (!ReferenceEquals(actorFilterSource, cast))
        {
            actorKeys = cast.SelectMany(x => x.Names.Prepend(x.Label)).Select(Times.Normal).Distinct(StringComparer.Ordinal).ToArray();
            actorFilterSource = cast;
        }
        return MatchNames(actorKeys, terms);
    }
    internal bool MatchesTags(string[] terms)
    {
        var tags = LinkedTags();
        if (!ReferenceEquals(tagFilterSource, tags))
        {
            tagKeys = tags.SelectMany(x => x.Aliases).Select(GenreTerms.Key).Distinct(StringComparer.Ordinal).ToArray();
            tagFilterSource = tags;
        }
        return MatchNames(tagKeys, terms);
    }
}
