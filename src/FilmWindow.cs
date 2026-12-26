using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class FilmWindow : FrameWindow
{
    readonly Shell home;
    readonly Performer actor;
    readonly IFilmSource source;
    readonly FilmCache cache = new();
    readonly bool canPlay;
    readonly Library db;
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? request, covers, language;
    readonly Dictionary<string, FilmText> local = new(StringComparer.Ordinal);
    readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(185) };
    readonly DispatcherTimer fit = new() { Interval = TimeSpan.FromMilliseconds(120) };
    internal readonly TextBox Search = Input("", 37);
    internal readonly ComboBox Sorter = Combo(["최신순", "오래된순", "품번순", "제목순"], 0, 119);
    internal readonly Dictionary<FilmScope, Button> Tabs = [];
    readonly Grid cards = GridOf();
    readonly ScrollViewer scroll;
    readonly TextBlock info = Txt("", 13, Soft);
    readonly TextBlock notice = Txt("", 13, Amber, false, true);
    readonly TextBlock footer = Txt("", 13, Soft);
    readonly TextBlock current = Txt("", 14, White, true);
    readonly Button refresh, translate, previous, next, jump, clear;
    readonly ProgressBar bar;
    internal Movie? Chosen
    {
        get; private set;
    }
    internal FilmRow[] Films { get; private set; } = [];
    internal FilmRow[] Results { get; private set; } = [];
    internal FilmRow[] Shown { get; private set; } = [];
    internal FilmScope FilterBy
    {
        get; private set;
    }
    internal int Page
    {
        get; private set;
    }
    internal bool Busy => request != null;
    internal bool Translating => language != null;
    internal string Message => notice.Text;
    internal string HintText => info.Text;
    FilmSnapshot snapshot = FilmSnapshot.Empty;
    bool closed, changed, ready;
    int columns = 4;
    int CountPerPage => columns * 2;
    int Pages => Math.Max(1, (Results.Length + CountPerPage - 1) / CountPerPage);
    internal FilmWindow(Shell root, Window parent, Performer person, IFilmSource from, bool navigate) : base("FANZA 출연작")
    {
        home = root;
        db = root.Db;
        Owner = parent;
        actor = person;
        source = from;
        canPlay = navigate;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Paint(Bg);
        var area = SystemParameters.WorkArea;
        Width = Math.Min(1128, area.Width - 40);
        Height = Math.Min(775, area.Height - 38);
        MinWidth = Math.Min(715, Width);
        MinHeight = Math.Min(495, Height);
#if AUDIT
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT")))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -8400;
            Top = -8000;
            ShowActivated = false;
        }
#endif
        var top = HeaderContent.Put(Row(Logo(22).Space(18, 0, 11), Txt("배우 프로필", 13, Soft),
            Ui.Icon("right", 13, Dim).Space(7, 0, 7), Txt("FANZA 출연작", 13, White, true)));
        top.IsHitTestVisible = false;
        var rootGrid = Stage.Put(GridOf("*", "a a a a * a"));
        var profile = rootGrid.Put(GridOf("60 * a a").Space(26, 18, 26, 13));
        var photo = db.Settings.CatalogPhotos ? Artwork.Display(person.Picture, 120) : null;
        var face = profile.Put(Box(photo == null ? Ui.Icon("person", 25, Green) :
            new Image { Source = photo, Stretch = Stretch.UniformToFill }, Deep, 12).At(HorizontalAlignment.Left));
        face.Width = face.Height = 48;
        if (photo != null)
            face.Clip = new RectangleGeometry(new Rect(0, 0, 48, 48), 12, 12);
        var ident = profile.Put(Col(), 1);
        var name = ident.Put(GridOf("a *"));
        var title = name.Put(Head(person.Name, 23).Hint(person.Name));
        title.MaxWidth = Math.Min(400, MinWidth - 405);
        name.Put(Txt("출연작", 21, Soft).Space(9), 1);
        ident.Put(info.Space(0, 5, 7));
        var linked = actor.Members.Select(m => (Name: m.Name, Id: m.Id != "" ? m.Id : m.Edit.BrowseId)).Where(m => m.Id != "").ToArray();
        string names = string.Join("\n", linked.Select(m => m.Name + "   ·   FANZA " + m.Id));
        if (actor.FilmIds.Length > 1)
        {
            var more = profile.Put(Btn($"배우 번호 {actor.FilmIds.Length}개", () => ShowSources(names), "chip", null, 34).Space(0, 0, 8), 2);
            more.Padding = new(10, 3, 10, 3);
            more.FontSize = 12.5;
            more.Hint(names);
        }
        else
            title.Hint(person.Name + "\n" + names);
        refresh = profile.Put(Btn("", () => _ = Load(true), "", null, 36), 3);
        refresh.MinWidth = 108;
        refresh.Padding = new(11, 3, 11, 3);
        var tools = rootGrid.Put(GridOf("a * a").Space(26, 3, 26, 14), 0, 1);
        var filters = tools.Put(Row().Space(0, 0, 13));
        foreach (FilmScope kind in Enum.GetValues<FilmScope>())
        {
            var button = filters.Put(Btn("", () => Select(kind), "ghost", null, 36).Space(0, 0, 4));
            button.FontWeight = FontWeights.SemiBold;
            button.FontSize = 13.5;
            button.Padding = new(12, 4, 12, 4);
            Tabs.Add(kind, button);
        }
        Tabs[FilmScope.Owned].Hint("보관함에 등록된 작품입니다. 분할 영상도 한 편으로 셉니다.");
        Tabs[FilmScope.Missing].Hint("보관함에서 동일한 상품 번호나 품번을 찾지 못한 작품입니다.");
        Tabs[FilmScope.Check].Hint("한 품번에 둘 이상의 상품이 있습니다. 정확한 상품 링크를 영상 정보에 지정해 주세요.");
        var searchDock = tools.Put(GridOf(), 1);
        var search = searchDock.Put(Search.Placeholder("품번, 제목, 소개, 제작사 검색", true).At(HorizontalAlignment.Right));
        searchDock.SizeChanged += (_, _) => search.Width = Math.Min(365, searchDock.ActualWidth);
        clear = search.Put(IconBtn("x", "검색어 지우기", () => { Search.Clear(); Search.Focus(); }, 29, Soft, 15).At(HorizontalAlignment.Right).Space(0, 0, 5));
        clear.ShowIf(false);
        tools.Put(Sorter.Space(10), 2);
        var track = rootGrid.Put(GridOf(), 0, 2);
        track.Height = 3;
        track.Background = Paint(Line);
        bar = track.Put(new ProgressBar { Minimum = 0, Maximum = 1, Foreground = Paint(Green), Background = Paint(Line), BorderThickness = new(0) });
        bar.ShowIf(false);
        rootGrid.Put(notice.Space(26, 9, 26, 0), 0, 3);
        notice.ShowIf(false);
        scroll = rootGrid.Put(Scroll(cards), 0, 4);
        cards.Margin = new(19, 10, 19, 11);
        var foot = GridOf("* a *");
        rootGrid.Put(Box(foot, Bar, 0).Space(0, 0, 0, 0), 0, 5);
        foot.Height = 61;
        foot.Margin = new(25, 0, 25, 0);
        foot.Put(footer.Space(0, 0, 8));
        var pager = foot.Put(Row().At(HorizontalAlignment.Center), 1);
        previous = pager.Put(IconBtn("left", "이전 페이지", () => Turn(-1), 34));
        jump = pager.Put(Btn(current, JumpTo, "ghost", null, 34).Hint("페이지 번호로 이동   Ctrl+G"));
        jump.Padding = new(12, 3, 12, 3);
        next = pager.Put(IconBtn("right", "다음 페이지", () => Turn(1), 34));
        var actions = foot.Put(Row().At(HorizontalAlignment.Right), 2);
        translate = actions.Put(Btn("이 페이지 번역", () => _ = TranslatePage(), "active", null, 34));
        translate.Padding = new(11, 3, 11, 3);
        translate.FontSize = 13;
        translate.Hint("현재 페이지에 있는 일본어 제목을 이 PC에서 한국어로 번역");
        var close = actions.Put(Btn("닫기", Close, "", null, 34).Space(9));
        close.Padding = new(14, 3, 14, 3);
        Search.MaxLength = 180;
        Search.TextChanged += (_, _) => { clear.ShowIf(Search.Text.Length != 0); delay.Stop(); delay.Start(); };
        Search.KeyDown += (_, e) => { if (e.Key == Key.Enter) { delay.Stop(); Apply(true); e.Handled = true; } };
        Sorter.SelectionChanged += (_, _) => Apply(true);
        delay.Tick += (_, _) => { delay.Stop(); Apply(true); };
        fit.Tick += (_, _) => { fit.Stop(); Fit(); };
        SizeChanged += (_, _) => { if (ready) { fit.Stop(); fit.Start(); } };
        PreviewKeyDown += Keys;
        home.CatalogJobs.Finished += LibraryChanged;
        Loaded += (_, _) => { ready = true; Fit(); _ = Load(false); };
        Closed += (_, _) =>
        {
            closed = true;
            home.CatalogJobs.Finished -= LibraryChanged;
            delay.Stop();
            fit.Stop();
            lifetime.Cancel();
            request?.Cancel();
            language?.Cancel();
            covers?.Cancel();
            covers?.Dispose();
        };
    }

    void ShowSources(string lines)
    {
        var s = new Sheet(this, "연결한 배우 번호", 490);
        s.Body.Put(Txt("다음 번호로 확인한 출연작을 합쳐서 보여줍니다. 같은 상품 번호는 한 번만 셉니다.", 14, Soft, false, true));
        s.Body.Put(Txt(lines, 14, White, true, true).Space(0, 13)).LineHeight = 26;
        s.Option("닫기");
        s.ShowDialog();
    }
    void Keys(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (Search.IsKeyboardFocused && Search.Text != "")
                    Search.Clear();
                else
                    Close();
                break;
            case Key.F5:
                if (!Busy)
                    _ = Load(true);
                break;
            case Key.F when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                Search.Focus();
                Search.SelectAll();
                break;
            case Key.G when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                JumpTo();
                break;
            case Key.Home when !Search.IsKeyboardFocused && !Sorter.IsDropDownOpen:
                Turn(-Page);
                break;
            case Key.End when !Search.IsKeyboardFocused && !Sorter.IsDropDownOpen:
                Turn(Pages - 1 - Page);
                break;
            case Key.PageDown when !Sorter.IsDropDownOpen:
                Turn(1);
                break;
            case Key.PageUp when !Sorter.IsDropDownOpen:
                Turn(-1);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}

