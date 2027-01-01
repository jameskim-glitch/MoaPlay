using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoaPlay;

internal static class ActorKey
{
    public static bool ValidId(string? id) => id is { Length: > 0 and <= 16 } && id[0] != '0' && id.All(char.IsAsciiDigit);
    public static string Local(string name)
    {
        var text = name.Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();
        return "n:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
    public static string For(Credit c) => ValidId(c.Id) ? "f:" + c.Id : Local(c.Original);
    public static string Id(string key) => key.StartsWith("f:", StringComparison.Ordinal) && ValidId(key[2..]) ? key[2..] : "";
    public static bool Valid(string? key) => key != null && (Id(key) != "" || Regex.IsMatch(key, @"\An:[0-9a-f]{64}\z"));
}

public sealed record PersonEdit
{
    public string Name { get; init; } = "";
    public string[] Aliases { get; init; } = [];
    public string Photo { get; init; } = "";
    public string Birthday { get; init; } = "";
    public string Origin { get; init; } = "";
    public string Bio { get; init; } = "";
    public string BrowseId { get; init; } = "";
    internal bool Blank => BrowseId == "" && Name == "" && Aliases.Length == 0 && Photo == "" && Birthday == "" && Origin == "" && Bio == "";
    internal static bool BirthValid(string? value) => value == "" || (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var date) && date.Year >= 1800 && date <= DateOnly.FromDateTime(DateTime.Today));
    internal static bool NameOk(string? s) => s != null && s.Length <= 96 && s.Trim() == s && !s.Any(char.IsControl)
        && (s.Length == 0 || Times.Names(s).Length == 1 && Times.Names(s)[0] == s);
    internal bool Valid() => (BrowseId == "" || ActorKey.ValidId(BrowseId)) && NameOk(Name) && Aliases is { Length: <= 128 } && Aliases.All(n => NameOk(n) && n != "") &&
        (Photo == "" || Artwork.IsKey(Photo)) && BirthValid(Birthday) && Origin is { Length: <= 100 } && !Origin.Any(char.IsControl) && Bio is { Length: <= 4000 };
}

public sealed record LinkedName(string Label, string[] Variants, string Picture)
{
    internal bool Valid() => !string.IsNullOrWhiteSpace(Label) && Label.Length <= 400 && Variants is { Length: <= 256 } &&
        Variants.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 400) && (Picture == "" || Artwork.IsKey(Picture));
}
public sealed record ReceivedProfile(Credit Credit, DateTime FetchedUtc);
public sealed record ActorBook
{
    // Every node remains independent. A link changes the view only and never rewrites a movie or a source record.
    public Dictionary<string, LinkedName> SavedNames { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Links { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, PersonEdit> Edits { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, ReceivedProfile> Profiles { get; init; } = new(StringComparer.Ordinal);
    internal string Group(string node) => Links.GetValueOrDefault(node) ?? node;
    internal bool Bound(string node) => Links.ContainsKey(node) || Edits.ContainsKey(node) || Anchors.Contains(node);
    HashSet<string>? anchors;
    HashSet<string> Anchors => anchors ??= Links.Values.ToHashSet(StringComparer.Ordinal);
    internal IEnumerable<string> Photos() => Edits.Values.Select(e => e.Photo).Concat(Profiles.Values.Select(p => p.Credit.PhotoKey)).Concat(SavedNames.Values.Select(v => v.Picture)).Where(Artwork.IsKey);
    internal void Check()
    {
        if (Links == null || Edits == null || Profiles == null || Links.Count > 200000 || Edits.Count > 200000 || Profiles.Count > 200000 ||
            SavedNames == null || SavedNames.Count > 400000 || SavedNames.Any(p => !ActorKey.Valid(p.Key) || p.Value == null || !p.Value.Valid()) ||
            Links.Any(p => !ActorKey.Valid(p.Key) || !ActorKey.Valid(p.Value) || Links.ContainsKey(p.Value)) ||
            Edits.Any(p => !ActorKey.Valid(p.Key) || p.Value == null || !p.Value.Valid()) ||
            Profiles.Any(p => !ActorKey.ValidId(p.Key) || p.Value?.Credit == null || p.Value.Credit.Id != p.Key || !p.Value.Credit.Valid() ||
                p.Value.Credit.OtherNames.Length > 384 || p.Value.Credit.Original.Length > 300 || p.Value.Credit.Display.Length > 300))
            throw new InvalidDataException("배우 프로필 또는 활동명 연결을 확인하세요.");
        if (Links.GroupBy(x => x.Value).Any(g => g.Count() >= 128))
            throw new InvalidDataException("한 배우에 연결할 수 있는 활동명 항목은 최대 128개입니다.");
    }
    internal ActorBook Relink(Dictionary<string, string> links, IEnumerable<ActorNode>? people = null)
    {
        // A manually linked spelling remains searchable when the last video using that spelling leaves the library.
        var used = links.Keys.Concat(links.Values).ToHashSet();
        var remembered = SavedNames.Where(x => used.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
        if (people != null)
            foreach (var item in people.Where(p => p.Films.Count != 0))
                remembered[item.Key] = item.Remember();
        return new()
        {
            Links = links,
            Edits = Edits,
            Profiles = Profiles,
            SavedNames = remembered
        };
    }
}

public sealed partial class Library
{
    internal ActorBook Book { get; private set; } = new();
    ActorDirectory? directory;
    internal ActorDirectory ActorsIndex => directory ??= new ActorDirectory(this);
    void BindPeople(Movie m)
    {
        m.Options = Settings;
        m.DirectoryIndex = ActorsIndex;
        m.Words = Words;
    }
    void ReadBook()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT doc FROM preferences WHERE k='actors'";
        if (cmd.ExecuteScalar() is string doc)
        {
            Book = JsonSerializer.Deserialize<ActorBook>(doc) ?? throw new InvalidDataException("배우 정보를 읽지 못했습니다.");
            Book.Check();
        }
    }
    void CommitPeople(ActorBook next)
    {
        next.Check();
        UpdateWorkspace(tx =>
        {
            WriteActors(next, tx);
            if (ReferenceEquals(next.Links, Book.Links)) return;
            string Name(string key) => (next.SavedNames.GetValueOrDefault(key) ?? Book.SavedNames.GetValueOrDefault(key))?.Label ??
                ActorsIndex.Find(key)?.Name ?? "활동명";
            var different = next.Links.Keys.Union(Book.Links.Keys).Where(k => next.Links.GetValueOrDefault(k) != Book.Links.GetValueOrDefault(k)).ToArray();
            string summary = $"활동명 연결 {different.Length:N0}개\n" + string.Join("\n", different.Take(32).Select(key =>
                Name(key) + "    " + Name(Book.Group(key)) + "  →  " + Name(next.Group(key))));
            RecordEdit(tx, Guid.NewGuid().ToString("N"), "배우 활동명 변경", "people", "",
                SavedActors.Read(Book), SavedActors.Read(next), summary);
        });
        Book = next;
        ActorsIndex.Invalidate();
    }
    internal void EditPerson(Performer current, PersonEdit edit)
    {
        ActorsIndex.Require(current);
        if (!edit.Valid())
            throw new InvalidDataException("프로필 이름, 생년월일과 입력 길이를 확인하세요.");
        var edits = new Dictionary<string, PersonEdit>(Book.Edits);
        if (edit.Blank)
            edits.Remove(current.Key);
        else
            edits[current.Key] = edit;
        CommitPeople(Book with
        {
            Edits = edits
        });
    }
    internal void JoinPeople(Performer keep, Performer other, bool confirmed, bool differentIds = false, System.Windows.Window? owner = null)
    {
        ActorsIndex.Require(keep);
        ActorsIndex.Require(other);
        if (keep.Key == other.Key || !confirmed)
            throw new InvalidOperationException("두 항목이 같은 배우인지 먼저 확인하세요.");
        if (keep.BirthConflict(other))
            throw new InvalidOperationException("생년월일이 다릅니다. 프로필을 먼저 확인하세요.");
        if (keep.NumberConflict(other) && !differentIds)
            throw new InvalidOperationException("FANZA 배우 번호가 다릅니다. 두 기록을 확인해야 합니다.");
        var links = new Dictionary<string, string>(Book.Links);
        foreach (var member in other.Members)
            links[member.Key] = keep.Key;
        var next = Book.Relink(links, keep.Members.Concat(other.Members));
        next.Check();
        SafetyBackup("before-actors", owner);
        ActorsIndex.Require(keep);
        ActorsIndex.Require(other);
        CommitPeople(next);
    }
    internal void SplitPerson(Performer current, string separate)
    {
        ActorsIndex.Require(current);
        if (separate == current.Key || Book.Links.GetValueOrDefault(separate) != current.Key)
            throw new InvalidOperationException("분리할 활동명을 다시 선택하세요.");
        var links = new Dictionary<string, string>(Book.Links);
        links.Remove(separate);
        CommitPeople(Book.Relink(links));
    }
    internal void MakePrimary(Performer current, string primary)
    {
        ActorsIndex.Require(current);
        if (Book.Links.GetValueOrDefault(primary) != current.Key)
            throw new InvalidOperationException("대표 활동명을 다시 선택하세요.");
        var links = new Dictionary<string, string>(Book.Links);
        links.Remove(primary);
        foreach (var member in current.Members.Where(m => m.Key != primary))
            links[member.Key] = primary;
        CommitPeople(Book.Relink(links));
    }
    internal int UpdateProfiles(IReadOnlyList<string> requested, IReadOnlyDictionary<string, Credit> found,
        IReadOnlyDictionary<string, ReceivedProfile> previous)
    {
        var known = ActorsIndex.ActiveIds;
        var next = new Dictionary<string, ReceivedProfile>(Book.Profiles);
        int updated = 0;
        foreach (var id in requested.Distinct())
        {
            if (!ActorKey.ValidId(id) || !known.Contains(id) || !found.TryGetValue(id, out var value) || value.Id != id ||
                !value.Valid() || !ReferenceEquals(Book.Profiles.GetValueOrDefault(id), previous.GetValueOrDefault(id)))
                continue;
            var old = Book.Profiles.GetValueOrDefault(id)?.Credit;
            next[id] = new(value.Preserve(old), DateTime.UtcNow);
            updated++;
        }
        if (updated > 0)
            CommitPeople(Book with
            {
                Profiles = next
            });
        return updated;
    }
}

