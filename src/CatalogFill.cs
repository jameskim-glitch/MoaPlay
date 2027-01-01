using System.Text.RegularExpressions;

namespace MoaPlay;

// Only plain text reaches the editor. Never follow links or read the clipboard automatically.
internal sealed record CatalogFill(string Code, string Title, string Maker, string Date, string[] Actors, string Plot)
{
    const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    static readonly Regex Link = new(@"\[([^\[\]\r\n]+)\]\(https?://[^\s)]+\)", Options | RegexOptions.IgnoreCase);
    static readonly Regex CodeLine = new(@"^품번\s*[:：]\s*(.+)$", Options);
    static readonly Regex Field = new(@"^(제목|출시일?|발매일?|배우|출연(?:자| 배우)?|제작사|제조사|영상 소개|소개|줄거리|설명|레이블|시리즈|감독|재생시간|장르)\s*[:：]\s*(.*)$", Options);

    static string Clean(string line) => Link.Replace(line, "$1").Replace("**", "").Trim().TrimEnd('\\').Trim();
    internal static CatalogFill Parse(string text, ProductNumber wanted)
    {
        if (text.Length is 0 or > 20000 || text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            throw new InvalidDataException("품번이 포함된 작품 정보를 2만 자 이내로 붙여넣으세요.");
        var lines = text.ReplaceLineEndings("\n").Split('\n').Select(Clean).Where(x => x != "").ToArray();
        var found = new List<ProductNumber>();
        bool reading = false, heading = false;
        string title = "", maker = "", date = "", cast = "", plot = "";
        foreach (var line in lines)
        {
            var start = CodeLine.Match(line);
            if (start.Success)
            {
                var number = ProductIds.Input(start.Groups[1].Value);
                reading = number != null && (number.Key == wanted.Key ||
                    wanted.ExactCid != "" && ProductIds.Matches(number, wanted.ExactCid) ||
                    number.ExactCid != "" && ProductIds.Matches(wanted, number.ExactCid));
                if (reading) found.Add(number!);
                heading = reading;
                continue;
            }
            if (!reading) continue;
            var match = Field.Match(line);
            if (!match.Success)
            {
                if (heading && !line.Contains("프로필") && !line.Contains("://") && !line.StartsWith('#'))
                    title = line;
                heading = false;
                continue;
            }
            heading = false;
            var value = match.Groups[2].Value.Trim();
            switch (match.Groups[1].Value)
            {
                case "제목": title = value; break;
                case "제작사" or "제조사": maker = value.TrimStart('#').Trim(); break;
                case "배우" or "출연" or "출연자" or "출연 배우": cast = value; break;
                case "출시" or "출시일" or "발매" or "발매일":
                    date = value.TrimEnd('.').Replace('.', '-').Replace('/', '-');
                    if (date != "")
                    {
                        if (!DateOnly.TryParseExact(date, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var released))
                            throw new InvalidDataException("출시일은 연-월-일 형식으로 확인하세요.");
                        date = released.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                    break;
                case "소개" or "줄거리" or "설명" or "영상 소개": plot = value; break;
            }
        }
        if (found.Count != 1)
            throw new InvalidDataException(found.Count == 0 ? $"‘품번: {wanted.Text}’으로 시작하는 정보를 확인하세요." : "같은 품번이 두 번 있습니다. 한 작품만 남겨 주세요.");
        var actors = Times.Names(cast.Replace('#', ',').Replace('·', ','));
        if (title.Length > 500 || maker.Length > 160 || actors.Length > 100 || actors.Any(a => a.Length > 120) || plot.Length > 10000 ||
            new[] { title, maker, cast, plot }.Any(v => v.Contains("://")))
            throw new InvalidDataException("정보가 너무 길거나 주소가 남아 있습니다. 제목과 배우 등 텍스트만 확인하세요.");
        return new(wanted.Text, title, maker, date, actors, plot);
    }

    // Local text belongs to the user's editable fields. Pictures and remote credits stay separate.
    internal string[] Fill(Movie m)
    {
        var id = ProductIds.Input(Code);
        if (id == null || ProductIds.For(m)?.Key != id.Key || m.Online != null && !ProductIds.Matches(id, m.Online.ProductId))
            throw new InvalidDataException("영상과 작품의 품번이 다릅니다. 연결된 품번을 먼저 확인하세요.");
        var list = new List<string>();
        if (Title != "" && m.Title == "" && !m.TitleFixed && string.IsNullOrWhiteSpace(m.Online?.RawTitle))
        {
            m.Title = Title;
            m.TitleFixed = true;
            list.Add("제목   " + Title);
        }
        if (Maker != "" && m.DisplayStudio == "")
        {
            m.Studio = Maker;
            list.Add("제작사   " + Maker);
        }
        if (Date != "" && m.CatalogDate == "")
        {
            m.ReleaseDate = Date;
            list.Add("출시일   " + Date);
        }
        if (Actors.Length > 0 && m.Actors.Length == 0 && m.HiddenCredits.Length == 0 && m.ActorLines().Length == 0)
        {
            m.Actors = Actors.ToArray();
            list.Add("출연   " + string.Join(", ", Actors));
        }
        if (Plot != "" && m.RawDisplayPlot == "")
        {
            m.Description = Plot;
            list.Add("소개   " + Plot);
        }
        if (list.Count != 0) m.Edited = true;
        return list.ToArray();
    }
}

internal sealed record FilledFields(SavedCatalog Work, string Title, bool TitleFixed, string Studio, string Date,
    string[] Actors, string Plot, bool Edited)
{
    internal static FilledFields Read(Movie m) => new(SavedCatalog.Read(m), m.Title, m.TitleFixed, m.Studio, m.ReleaseDate,
        m.Actors, m.Description, m.Edited);
    internal void Put(Movie m)
    {
        Work.Put(m);
        m.Title = Title;
        m.TitleFixed = TitleFixed;
        m.Studio = Studio;
        m.ReleaseDate = Date;
        m.Actors = Actors;
        m.Description = Plot;
        m.Edited = Edited;
    }
}

public sealed partial class Library
{
    internal void FillCatalog(IReadOnlyList<(Movie Target, WorkInfo? Remote, CatalogFill? Fields)> input)
    {
        if (input.Count == 0 || input.Select(p => p.Target.Key).Distinct().Count() != input.Count)
            throw new InvalidDataException("작품을 한 번씩 선택하세요.");
        var changes = new List<(Movie Target, Movie After)>();
        foreach (var (item, remote, fields) in input)
        {
            if (!ReferenceEquals(FindMovie(item.Key), item) || ProductIds.For(item) is not { } number)
                throw new InvalidOperationException("보관함의 영상 또는 품번이 변경되었습니다.");
            var copy = item.Copy();
            if (remote != null)
            {
                if (item.Online != null || !ProductIds.Matches(number, remote.ProductId))
                    throw new InvalidDataException("다른 상품이나 이미 연결된 작품은 변경하지 않습니다.");
                copy.SetInfo(remote, false, number.Text);
            }
            int count = fields?.Fill(copy).Length ?? 0;
            if (count == 0 && remote == null)
                throw new InvalidDataException("채울 수 있는 빈 항목이 없습니다.");
            changes.Add((item, copy));
        }
        string batch = Guid.NewGuid().ToString("N");
        UpdateWorkspace(tx =>
        {
            foreach (var (item, copy) in changes)
            {
                Save(copy, tx);
                RecordEdit(tx, batch, "작품 정보 보완", "catalog-fill", item.Key, FilledFields.Read(item),
                    FilledFields.Read(copy), copy.Code + "   ·   " + copy.DisplayTitle);
            }
        });
        foreach (var (item, copy) in changes)
        {
            if (item.Online?.ImageKey != copy.Online?.ImageKey) item.InvalidateCover();
            FilledFields.Read(copy).Put(item);
        }
        ActorsIndex.Invalidate();
    }
}
