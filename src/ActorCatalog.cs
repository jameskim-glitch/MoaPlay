using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    readonly StackPanel actorTools = Row();
    Performer[] indexPeople = [];
    Button? reviewActors, repairActors;
    StackPanel PeopleTools()
    {
        reviewActors = actorTools.Put(ActionBtn("person", "활동명 후보", () => ActorLinker.Review(this), "active").Space(0, 0, 8));
        reviewActors.Hint("이름이나 별칭이 비슷한 배우를 비교합니다. 다른 이름은 프로필에서 직접 검색할 수 있습니다.");
        repairActors = actorTools.Put(ActionBtn("download", "프로필 보완", () => ProfileLoad.Open(this)));
        repairActors.Hint("배우 번호가 있는 항목 중 프로필이나 사진이 누락된 경우에만 FANZA에서 받습니다.");
        actorTools.ShowIf(false);
        return actorTools;
    }
    internal FrameworkElement ActorLinks(Movie movie, bool list)
    {
        var rows = movie.ActorLines();
        if (rows.Length == 0)
            return Txt("배우 미등록", 13, Dim);
        var grid = GridOf("* a");
        var text = grid.Put(Txt("", 13, Soft));
        text.Cursor = Cursors.Arrow;
        int count = Math.Min(list ? 5 : 2, rows.Length);
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
                text.Inlines.Add(new Run("  ·  ") { Foreground = Paint(Dim) });
            var row = rows[i];
            var link = new Hyperlink(new Run(row.Label))
            {
                Cursor = Cursors.Hand,
                TextDecorations = null,
                Foreground = Paint(Soft),
                ToolTip = row.Label + "   ·   배우 프로필" + (row.As != "" && row.As != row.Label ? "\n이 작품의 활동명   " + row.As : "")
            };
            link.MouseEnter += (_, _) => { link.Foreground = Paint(Green); link.TextDecorations = TextDecorations.Underline; };
            link.MouseLeave += (_, _) => { link.Foreground = Paint(Soft); link.TextDecorations = null; };
            link.Click += (_, e) => { e.Handled = true; OpenActor(row.Key); };
            text.Inlines.Add(link);
        }
        if (rows.Length > count)
        {
            var more = grid.Put(Btn("+" + (rows.Length - count).ToString("N0"), () => ShowWork(this, movie), "chip", null, 21).Space(3), 1);
            more.Padding = new(6, 0, 6, 1);
            more.FontSize = 11.5;
            more.Hint("전체 출연 배우 보기\n" + string.Join(", ", rows.Skip(count).Select(r => r.Label).Take(15)));
        }
        return grid;
    }
    internal void ChooseActor(string key)
    {
        if (Db.ActorsIndex.Find(key) is not { } actor)
        {
            Refresh(false);
            return;
        }
        suppress = true;
        Scope = Section.All;
        browse = "";
        filters.ShowIf(false);
        QueryBox.Clear();
        ActorBox.Clear();
        TagBox.Clear();
        MinBox.Clear();
        MaxBox.Clear();
        RatingBox.SelectedIndex = 0;
        WorkBox.SelectedIndex = 0;
        actorChoice = tagChoice = folderChoice = shelfId = "";
        savedTerms = null;
        tagSources = null;
        advanced = AdvancedRules.Empty;
        sceneCriteria = new();
        activeSmart = null;
        healthFilter = null;
        personKey = actor.Key;
        suppress = false;
        Refresh();
    }
    internal void OpenActor(string key)
    {
        if (importing != null)
        {
            Toast("스캔이 끝난 후에 배우 프로필을 열어 주세요.");
            return;
        }
        if (Db.ActorsIndex.Find(key) is not { } actor)
        {
            Toast("배우 정보가 바뀌었습니다. 다시 선택하세요.");
            Refresh(false);
            return;
        }
        foreach (var video in Tiles.Children.OfType<VideoTile>())
            video.StopPreview();
        var profile = new ActorPanel(this, this, actor, true);
        profile.Sheet.ShowForm();
        if (profile.ShowAll != "")
            ChooseActor(profile.ShowAll);
        else
        {
            if (profile.Changed || !ReferenceEquals(Db.ActorsIndex.Find(key), actor))
                Refresh(false);
            if (profile.Play is Movie target)
                OpenMovie(target);
        }
    }
    void ShowPeople(bool reset)
    {
        chips.ShowIf(false);
        string needle = Times.Normal(QueryBox.Text);
        var all = Db.ActorsIndex.All;
        indexPeople = all.Where(p => needle == "" || p.Search.Contains(needle)).OrderByDescending(x => x.Films.Length)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
        reviewActors!.IsEnabled = all.Count > 1;
        repairActors!.IsEnabled = all.Any(p => p.Members.Any(m => m.Id != "" && m.Films.Count != 0));
        subtitle.Text = indexPeople.Length.ToString("N0") + "명";
        page = Math.Clamp(page, 0, PageCount - 1);
        ShowPeoplePage(reset);
    }
    void ShowPeoplePage(bool top = true)
    {
        if (closing || browse != "배우")
            return;
        double y = top ? 0 : Scroller.VerticalOffset;
        TearDownPage();
        paginator.ShowIf(PageCount > 1);
        paging.Text = $"{page + 1}  /  {PageCount}";
        previous.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < PageCount;
        if (indexPeople.Length == 0)
        {
            MessagePanel(QueryBox.Text == "" ? "등록된 배우가 없습니다" : "일치하는 배우가 없습니다",
                QueryBox.Text == "" ? "영상 정보를 편집하거나 FANZA에서 출연 배우를 받아보세요." : "다른 활동명, 원어 이름 또는 배우 번호로 찾아보세요.", QueryBox.Text != "");
            return;
        }
        int first = page * PageSize;
        notice.Text = $"{first + 1:N0}–{Math.Min(first + PageSize, indexPeople.Length):N0}  /  {indexPeople.Length:N0}명     ·     배우를 선택하면 사진과 프로필, 출연 영상을 볼 수 있습니다.";
        var duplicates = Db.ActorsIndex.All.GroupBy(p => Spelling.Compact(p.Name)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var actor in indexPeople.Skip(first).Take(PageSize))
        {
            var section = GridOf("70 * 16");
            var picture = section.Put(new Portrait(Pref.CatalogPhotos ? actor.Picture : "", 56));
            var details = section.Put(Col().At(HorizontalAlignment.Stretch), 1);
            var topline = details.Put(GridOf("* a"));
            topline.Put(Txt(actor.Name, 16, White, true));
            if (actor.Members.Length > 1)
                topline.Put(Badge("연결 " + actor.Members.Length, Green, Deep).Space(6, 0, 2), 1);
            string extra = actor.Alternatives.Length == 0 ? actor.InfoLine : string.Join("  ·  ", actor.Alternatives.Take(4));
            if (duplicates.Contains(Spelling.Compact(actor.Name)))
                extra = (actor.Ids.Length > 0 ? "FANZA " + actor.Ids[0] : "직접 등록") + "   " + actor.Original;
            if (extra == "")
                extra = actor.Ids.Length > 0 ? "FANZA " + actor.Ids[0] : "직접 등록";
            details.Put(Txt(extra, 12.5, actor.Alternatives.Length != 0 ? Green : Soft).Space(0, 4));
            details.Put(Txt($"영상 {actor.Films.Length:N0}개   ·   재생 {actor.Plays:N0}회", 12.5, Dim).Space(0, 5));
            section.Put(Ui.Icon("right", 16, Dim), 2);
            var tile = Btn(section, () => OpenActor(actor.Key), "", null, 104);
            tile.Tag = picture;
            tile.Padding = new(15, 10, 10, 10);
            tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            tile.Background = Paint(Card);
            Tiles.Put(tile.Space(0, 0, 12, 12).Hint(string.Join("\n", actor.Stages.Concat(actor.Names).Distinct().Take(12)) + "\n배우 프로필 보기"));
        }
        FitTiles();
        Scroller.ScrollToVerticalOffset(y);
        Dispatcher.BeginInvoke(LoadVisible, DispatcherPriority.Loaded);
    }
}

