using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MoaPlay;

// The online catalog is an overlay. Removing it leaves local fields, NFO data, ratings and tags intact.
public sealed record WorkInfo
{
    public string ProductId { get; init; } = "";
    public string SourceCode { get; init; } = "";
    public string TitleJa { get; init; } = "";
    public string TitleKo { get; init; } = "";
    public string PlotJa { get; init; } = "";
    public string PlotKo { get; init; } = "";
    public string Maker { get; init; } = "";
    public string Released { get; init; } = "";
    public GenreTag[] Genres { get; init; } = [];
    public Credit[] Cast { get; init; } = [];
    public string ImageKey { get; init; } = "";
    public DateTime SavedUtc { get; init; } = DateTime.UtcNow;
    [JsonIgnore] public string Url => "https://video.dmm.co.jp/av/content/?id=" + Uri.EscapeDataString(ProductId);
    [JsonIgnore] public string ImagePath => Artwork.PathFor(ImageKey);
    [JsonIgnore] public bool HasImage => ImageKey != "" && File.Exists(ImagePath);
    [JsonIgnore] public bool JacketOnly => ImageKey != "" && RawTitle == "" && RawPlot == "" && Cast.Length == 0 && Maker == "" && Released == "";
    [JsonIgnore] public string RawTitle => TitleKo != "" ? TitleKo : TitleJa;
    [JsonIgnore] public string RawPlot => PlotKo != "" ? PlotKo : PlotJa;
    [JsonIgnore] public string Title => TitleKo != "" ? MaskedText.Korean(TitleKo, TitleJa) : MaskedText.Clean(TitleJa);
    [JsonIgnore] public string Plot => PlotKo != "" ? MaskedText.Korean(PlotKo, PlotJa) : MaskedText.Clean(PlotJa);
    [JsonIgnore] public bool MissingPhotos => Cast.Any(c => c.PhotoAvailable && !File.Exists(c.Portrait));
    [JsonIgnore] public bool NeedsTranslation => (TitleKo == "" && Japanese(TitleJa)) || (PlotKo == "" && Japanese(PlotJa));
    internal static bool Japanese(string s) => Regex.IsMatch(s, @"[ぁ-ヿ㐀-鿿]");
    internal void Validate()
    {
        if (Genres == null || Genres.Length > 256 || Genres.Any(g => g == null || !g.Valid()) || Genres.Select(g => g.Key).Distinct().Count() != Genres.Length)
            throw new InvalidDataException("장르 정보의 형식을 확인하세요.");
        if (!ProductIds.ValidId(ProductId) || ProductIds.Input(SourceCode) is not { } n || !ProductIds.Matches(n, ProductId) ||
        TitleJa == null || TitleKo == null || PlotJa == null || PlotKo == null || Maker == null || Released == null || ImageKey == null ||
        (ImageKey != "" && !Artwork.IsKey(ImageKey)) || Cast == null || Cast.Length > 1000 ||
        Cast.Any(c => c == null || !c.Valid()))
            throw new InvalidDataException("작품 정보의 형식을 확인하세요.");
    }
    public IEnumerable<string> ArtworkKeys() => Cast.Select(c => c.PhotoKey).Prepend(ImageKey).Where(Artwork.IsKey);
    public Credit? Person(string actor) => Cast.FirstOrDefault(c => c.Display == actor || c.Names().Any(s => Times.Normal(s) == Times.Normal(actor)));
    internal WorkInfo FillFrom(WorkInfo? old)
    {
        if (old == null || ProductId != old.ProductId)
            return this;
        return this with
        {
            ImageKey = ImageKey != "" || !old.HasImage ? ImageKey : old.ImageKey,
            TitleJa = TitleJa != "" ? TitleJa : old.TitleJa,
            PlotJa = PlotJa != "" ? PlotJa : old.PlotJa,
            TitleKo = TitleKo != "" || TitleJa != "" && TitleJa != old.TitleJa ? TitleKo : old.TitleKo,
            PlotKo = PlotKo != "" || PlotJa != "" && PlotJa != old.PlotJa ? PlotKo : old.PlotKo,
            Maker = Maker != "" ? Maker : old.Maker,
            Released = Released != "" ? Released : old.Released,
            Genres = Genres.Length == 0 ? old.Genres : Genres.Select(g => g.Korean != "" ? g :
                old.Genres.FirstOrDefault(prior => prior.Original == g.Original && prior.Key == g.Key && prior.Korean != "") ?? g).ToArray(),
            Cast = Cast.Length != 0 ? Cast.Select(person =>
            {
                var previous = ActorKey.ValidId(person.Id) ? old.Cast.FirstOrDefault(a => a.Id == person.Id) : null;
                return person.Preserve(previous);
            }).ToArray() : old.Cast
        };
    }
}
public sealed partial class Movie
{
    public WorkInfo? Online
    {
        get; set;
    }
    public string Description { get; set; } = "";
    public bool CodeFixed
    {
        get; set;
    }
    public bool TitleFixed
    {
        get; set;
    }
    public bool PreferOnlineCover
    {
        get; set;
    }
    public string[] HiddenCredits { get; set; } = [];
    public string MatchNote { get; set; } = "";
    [JsonIgnore] public string DisplayStudio => !string.IsNullOrWhiteSpace(Studio) ? Studio : Online?.Maker ?? "";
    public bool KeepWording
    {
        get; set;
    }
    [JsonIgnore] public string RawDisplayPlot => !string.IsNullOrWhiteSpace(Description) ? Description : Online?.RawPlot ?? "";
    [JsonIgnore] public string DisplayPlot => KeepWording ? RawDisplayPlot : !string.IsNullOrWhiteSpace(Description) ? Words.Clean(Description) : Online != null ? Words.Plot(Online) : "";
    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            string text = RawDisplayTitle;
            if (KeepWording)
                return text;
            if (Online != null && text == Online.RawTitle && (!TitleFixed || string.IsNullOrWhiteSpace(Title)))
                return Words.Title(Online);
            // A file can be the only title. Project a marked word on the card while retaining the real path for playback and search.
            if (string.IsNullOrWhiteSpace(Title) && text == Name && !CircleTerms.PossibleWord(text))
                return text;
            return Words.Clean(text);
        }
    }
    [JsonIgnore] public bool HasWording => HasSolidMark || RawDisplayTitle != Words.Clean(RawDisplayTitle) || RawDisplayPlot != Words.Clean(RawDisplayPlot) || Online != null && Words.HasSource(Online);
    [JsonIgnore]
    public string RawDisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Title) && (TitleFixed || Online == null ||
                Times.Normal(Title) != Times.Normal(Code) && Times.Normal(Title) != Times.Normal(Name)))
                return Title;
            if (Online?.RawTitle.Length > 0)
                return Online.RawTitle;
            return string.IsNullOrWhiteSpace(Title) ? Name : Title;
        }
    }
    [JsonIgnore] public bool UseJacket => Online?.HasImage == true && (PreferOnlineCover || Cover == "" || !File.Exists(Cover));
    [JsonIgnore] public string DisplayCover => UseJacket ? Online!.ImagePath : Cover;
    [JsonIgnore] public bool HasMatch => Online != null;
    static string CreditKey(Credit c) => string.IsNullOrEmpty(c.Id) ? c.Original : c.Id;
    // The synopsis can span several hundred Japanese and Korean characters.
    // Normalize once per version of the text rather than once per search keystroke.
    readonly record struct SearchKey(string Path, string Title, string Code, string Studio, string Plot,
        bool Fixed, bool Keep, string[] Actors, string[] Tags, string[] Hidden, Dictionary<string, string[]> Aliases, WorkInfo? Info, string[] Excluded, IReadOnlyDictionary<string, string>? Terms, TagCatalog? TagRules, ActorDirectory? Directory, int DirectoryRevision, Wording Rules, SceneMark[]? Marks, string? WorkGroup);
    SearchKey indexed;
    string? searchable;
    string movieText = "";
    internal string SearchText(bool includeScenes = true)
    {
        var current = new SearchKey(FilePath, Title, Code, Studio, Description, TitleFixed, KeepWording, Actors, Tags, HiddenCredits, Aliases, Online, HiddenGenres, GenreNames, Options?.Tags, DirectoryIndex, DirectoryIndex?.Revision ?? 0, Words, Bookmarks, Options?.GroupFor(Key)?.Name);
        if (searchable != null && indexed == current)
            return includeScenes ? searchable : movieText;
        string?[] fields = [DisplayTitle,Title,Code,Name,current.WorkGroup,DisplayStudio,Online?.Maker,Online?.TitleJa,Online?.TitleKo,
            Online?.ProductId,Online?.SourceCode,Description,Online?.PlotJa,Online?.PlotKo,DisplayPlot,
            Words.Clean(Online?.TitleJa??""),Words.Clean(Online?.PlotJa??""),Online==null?"":Words.Title(Online),Online==null?"":Words.Plot(Online)];
        var words = fields.Concat(AllActorNames).Concat(AllTagNames).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal);
        movieText = Times.Normal(string.Join("\n", words));
        searchable = Scenes.Length == 0 ? movieText : movieText + "\n" + Times.Normal(string.Join("\n", Scenes.Select(s => s.SearchLabel)));
        indexed = current;
        return includeScenes ? searchable : movieText;
    }
    public void DropInfo()
    {
        Online = null;
        HiddenGenres = [];
        HiddenCredits = [];
        PreferOnlineCover = false;
        MatchNote = "";
    }
    public void SetInfo(WorkInfo data, bool pin, string? requested = null)
    {
        data.Validate();
        if (requested != null && (ProductIds.Input(requested) is not { } lookup || !ProductIds.Matches(lookup, data.ProductId)))
            throw new InvalidDataException("조회 품번과 상품 번호가 일치하지 않습니다.");
        if (data.JacketOnly && Online != null && Online.ProductId != data.ProductId)
            throw new InvalidDataException("다른 상품의 표지로 저장된 작품 정보를 교체할 수 없습니다.");
        if (Online?.ProductId != data.ProductId)
        {
            HiddenCredits = [];
            HiddenGenres = [];
        }
        Online = data.FillFrom(Online);
        if (pin || Code == "")
        {
            Code = requested ?? data.SourceCode;
            CodeFixed = pin;
        }
        MatchNote = "";
    }
    public void CopyInfo(Movie source)
    {
        Online = source.Online;
        HiddenCredits = source.HiddenCredits;
        HiddenGenres = source.HiddenGenres;
        Code = source.Code;
        CodeFixed = source.CodeFixed;
        MatchNote = source.MatchNote;
        PreferOnlineCover = source.PreferOnlineCover;
        TitleFixed = source.TitleFixed;
        Description = source.Description;
        KeepWording = source.KeepWording;
    }
}
public sealed partial class Library
{
    internal void ModifyInfo(Movie movie, Action<Movie> modify, string? batch = null)
    {
        if (!ReferenceEquals(FindMovie(movie.Key), movie))
            throw new InvalidOperationException("목록이 변경되었습니다. 다시 열어주세요.");
        var copy = movie.Copy();
        modify(copy);
        UpdateWorkspace(tx =>
        {
            Save(copy, tx);
            if (movie.Online != null && copy.Online == null)
                ForgetChanges(movie.Key, tx);
            else if (copy.Online != movie.Online || movie.HiddenGenres != copy.HiddenGenres || movie.PreferOnlineCover != copy.PreferOnlineCover)
            {
                string Describe(Movie m) => m.Online is { } info ?
                    $"{info.RawTitle}   ·   출연 {info.Cast.Length}명   ·   장르 {info.Genres.Length}개" : "조회 정보 없음";
                RecordEdit(tx, batch ?? Guid.NewGuid().ToString("N"), "작품 정보 갱신", "info", movie.Key,
                    SavedCatalog.Read(movie), SavedCatalog.Read(copy), movie.DisplayTitle + "\n" + Describe(movie) + "  →  " + Describe(copy));
            }
        });
        if (!movie.SameCreditSources(copy)) ActorsIndex.Invalidate();
        if (copy.Online?.ImageKey != movie.Online?.ImageKey || copy.PreferOnlineCover != movie.PreferOnlineCover)
            movie.InvalidateCover();
        bool received = copy.Online != null && movie.Online != copy.Online;
        movie.CopyInfo(copy);
        if (received) RunRules([movie]);
    }
}
