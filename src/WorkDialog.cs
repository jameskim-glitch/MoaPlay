using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class WorkDialog
{
    readonly Shell home;
    readonly Movie item;
    readonly Window owner;
    internal readonly Sheet Sheet;
    internal readonly TextBox InputCode;
    readonly Button fetch, save, detach, edit, paste;
    readonly StackPanel view;
    readonly TextBlock status;
    CancellationTokenSource? request;
    WorkInfo? preview;
    bool jp, closed;
    WorkInfo[] choices = [];
    bool editing;
    public string Actor { get; private set; } = "";
    internal Movie? StartFilm
    {
        get; private set;
    }
    void ShowPerson(CastLine row, Movie subject, bool trial)
    {
        Performer? actor;
        if (trial)
        {
            var node = new ActorNode(row.Key);
            foreach (var part in row.Sources)
                node.Add(subject, part);
            node.Finish(new());
            actor = new Performer([node]);
        }
        else
            actor = home.Db.ActorsIndex.Find(row.Key);
        if (actor == null)
        {
            Render();
            Sheet.Warn("배우 정보가 바뀌었습니다. 다시 선택하세요.");
            return;
        }
        var panel = new ActorPanel(home, Sheet, actor, owner == home && !trial, trial);
        panel.Sheet.ShowForm();
        if (closed)
            return;
        if (panel.ShowAll != "" || panel.Play != null)
        {
            Actor = panel.ShowAll;
            StartFilm = panel.Play;
            Sheet.Close();
        }
        else
            Render();
    }
    public WorkDialog(Shell shell, Window parent, Movie movie)
    {
        home = shell;
        owner = parent;
        item = movie;
        Sheet = new Sheet(owner, "작품 정보", Math.Min(802, SystemParameters.WorkArea.Width - 40));
        var top = Sheet.Body.Put(GridOf("* a").Space(0, 3, 0, 0));
        var hint = top.Put(Txt("FANZA / DMM", 12.5, Green, true));
        top.Put(Txt("품번 또는 상품 페이지 주소", 12.5, Soft), 1);
        var query = Sheet.Body.Put(GridOf("* a").Space(0, 9));
        InputCode = Input(ProductIds.For(item)?.Text ?? "");
        query.Put(InputCode.Placeholder("품번 또는 FANZA / DMM 상품 링크 입력", true));
        fetch = query.Put(ActionBtn("search", "조회", () => _ = Lookup(), "active", 38).Space(8), 1);
        InputCode.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Lookup(); } };
        InputCode.TextChanged += (_, _) => { if (preview != null || choices.Length != 0) { preview = null; choices = []; jp = false; Render(); } };
        status = Sheet.Body.Put(Txt("", 13, Soft, false, true).Space(0, 10));
        view = Sheet.Body.Put(Col().Space(0, 16));
        detach = Sheet.Option("받은 정보 해제", Detach, false, "ghost");
        paste = Sheet.Option("정보 붙여넣기", PasteInfo, false, "active");
        edit = Sheet.Option("직접 편집", () => { editing = true; Sheet.Close(); });
        Sheet.Option("닫기");
        save = Sheet.Option("이 정보 적용", Commit, true);
        home.CatalogJobs.RecordChanged += ExternalChange;
        home.CatalogJobs.Finished += Complete;
        Sheet.Closed += (_, _) =>
        {
            closed = true;
            request?.Cancel();
            home.CatalogJobs.RecordChanged -= ExternalChange;
            home.CatalogJobs.Finished -= Complete;
        };
        Render();
    }
    void ExternalChange(Movie movie)
    {
        if (movie == item && preview == null && request == null && !closed)
            Render();
    }
    void Complete(string summary)
    {
        if (preview == null && request == null && !closed)
            Render();
    }
    public void Open()
    {
        Sheet.ShowForm();
        if (editing)
            Editing.Metadata(owner, home.Db, item);
    }
    void Message(string text, string color = Soft)
    {
        status.Text = text;
        status.Foreground = Paint(color);
        status.ShowIf(text != "");
    }
    internal async Task Lookup()
    {
        if (request != null)
        {
            request.Cancel();
            return;
        }
        if (home.CatalogJobs.Includes(item) && home.CatalogJobs.Busy)
        {
            Message("이 작품을 일괄 조회 중입니다. 완료 후에 다시 시도하세요.", Amber);
            return;
        }
        if (ProductIds.Input(InputCode.Text) is not { } id)
        {
            Message("품번이나 FANZA / DMM의 상품 링크를 입력하세요. 검색 결과 주소는 사용할 수 없습니다.", Amber);
            return;
        }
        preview = null;
        choices = [];
        jp = false;
        Sheet.Warn("");
        var life = request = new CancellationTokenSource();
        var ct = life.Token;
        Block(true);
        try
        {
            preview = await home.CatalogJobs.Preview(id, home.Db.Settings.LocalizeCatalog, s =>
            {
                if (!closed && request == life && !ct.IsCancellationRequested)
                    Message(s, Green);
            }, ct);
            if (!closed && !ct.IsCancellationRequested)
            {
                Render();
                Sheet.Body.BringIntoView();
            }
        }
        catch (OperationCanceledException) { if (!closed) { Render(); Message("조회를 중지했습니다. 저장된 정보는 그대로입니다."); } }
        catch (LookupProblem error) { if (!closed) { choices = error.Choices; Render(); Message(error.Message, Amber); } }
        catch (Exception ex) { Paths.Log("info-preview", ex); if (!closed) { Render(); Message("작품 정보를 읽지 못했습니다. 기존 정보는 유지됩니다.", Amber); } }
        finally { life.Dispose(); request = null; if (!closed) Block(false); }
    }
    void Block(bool live)
    {
        InputCode.IsEnabled = !live;
        save.IsEnabled = !live;
        edit.IsEnabled = !live;
        paste.IsEnabled = !live;
        detach.IsEnabled = !live;
        fetch.Content = Row(Ui.Icon(live ? "x" : "search", 17, live ? Rose : Green).Space(0, 0, 7), Txt(live ? "중지" : "조회", 14, live ? Rose : Green, true));
        if (live)
            save.ShowIf(false);
    }
    internal void Commit()
    {
        if (preview == null || request != null || closed)
            return;
        try
        {
            var key = ProductIds.Input(InputCode.Text);
            if (key == null || !ProductIds.Matches(key, preview.ProductId))
                throw new InvalidDataException("조회한 품번을 다시 확인하세요.");
            home.Db.ModifyInfo(item, m => m.SetInfo(preview, true, key.Text));
            preview = null;
            Sheet.Finish();
        }
        catch (Exception error) { Sheet.Warn(error.Message); }
    }
    void Detach()
    {
        if (item.Online == null)
            return;
        if (!MoaPlay.Sheet.Confirm(Sheet, "받은 작품 정보 해제", "표지와 배우, 장르 태그, 제목, 소개 등 이 작품에 연결된 온라인 정보만 해제할까요? 직접 편집한 정보와 원본 파일은 보존됩니다.", "해제"))
            return;
        try
        {
            home.Db.ModifyInfo(item, m => m.DropInfo());
            preview = null;
            jp = false;
            Render();
        }
        catch (Exception ex) { Sheet.Warn(ex.Message); }
    }
    void RepairText()
    {
        if (request != null || home.CatalogJobs.Busy)
        {
            Sheet.Warn("진행 중인 조회가 끝난 뒤 다시 시도하세요.");
            return;
        }
        if (!MoaPlay.Sheet.Confirm(Sheet, "가림말 다시 번역", "원문에 가림말이 있거나 한국어에 ●가 있는 제목과 소개만 이 PC에서 다시 번역합니다. 성공한 부분의 자동 번역만 교체하며 직접 입력한 정보와 원문은 유지됩니다.", "다시 번역"))
            return;
        if (home.CatalogJobs.Submit([item], repair: true) > 0)
        {
            jp = false;
            Render();
            Message("저장된 원문을 이 PC에서 다시 번역하고 있습니다.", Green);
        }
    }
    void Source(WorkInfo info)
    {
        if (!ProductIds.ValidId(info.ProductId))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(info.Url) { UseShellExecute = true });
        }
        catch { Sheet.Warn("기본 브라우저에서 작품 페이지를 열 수 없습니다."); }
    }
    void Zoom(string path)
    {
        var w = new Sheet(Sheet, "전체 표지", Math.Min(1180, SystemParameters.WorkArea.Width - 42));
        var image = new Image { Source = Artwork.Display(path, 2000), Stretch = Stretch.Uniform, MaxHeight = SystemParameters.WorkArea.Height - 245 };
        w.Body.Put(image);
        w.Option("닫기");
        w.ShowForm();
    }
    void Render()
    {
        view.Children.Clear();
        bool busy = home.CatalogJobs.Busy && home.CatalogJobs.Includes(item);
        var info = preview ?? item.Online;
        bool trial = preview != null;
        bool otherJacket = trial && info!.JacketOnly && item.Online != null && info.ProductId != item.Online.ProductId;
        save.ShowIf(trial && !otherJacket);
        edit.ShowIf(!trial);
        paste.ShowIf(!trial && !busy);
        detach.ShowIf(item.Online != null && !trial && !busy && choices.Length == 0);
        if (choices.Length > 0)
        {
            ShowCandidates();
            return;
        }
        if (otherJacket)
            Message("이미 다른 상품이 연결되어 있습니다. 새 표지만으로 기존 정보를 덮어쓸 수 없습니다.", Amber);
        else if (trial && info!.JacketOnly)
            Message("DMM 공식 표지만 확인했습니다. 적용하면 같은 상품에 저장된 제목과 배우 정보는 유지됩니다.", Amber);
        else if (trial)
            Message("미리보기입니다. 품번과 표지를 확인한 뒤 ‘이 정보 적용’을 누르세요.", Green);
        else if (busy)
            Message("작품 정보를 처리하는 중입니다. 완료하면 이 창에도 반영됩니다.", Green);
        else if (item.MatchNote != "")
            Message(item.MatchNote, Amber);
        else if (info?.JacketOnly == true)
            Message(item.Title != "" || item.Actors.Length > 0 || item.Studio != "" || item.Description != "" || item.ReleaseDate != ""
                ? "DMM에서 표지만 받았습니다. 제목과 출연 등 직접 추가한 정보는 다시 조회해도 보존됩니다."
                : "DMM 공식 표지 · 상세 정보를 받지 못했습니다. ‘정보 붙여넣기’로 빈 항목을 채울 수 있습니다.", Amber);
        else if (info != null)
            Message($"최근 조회   {info.SavedUtc.ToLocalTime():yyyy.MM.dd  HH:mm}     ·     {info.ProductId}");
        else
            Message("품번만 FANZA에 전송합니다. 조회한 정보는 적용하기 전에 확인할 수 있습니다.");
        var lead = view.Put(GridOf("1.08* 1*", "a"));
        var picture = lead.Put(Col().Space(0, 0, 20, 0));
        string path = info?.HasImage == true ? info.ImagePath : item.Cover;
        if (!File.Exists(path))
            path = item.CacheFile;
        var bitmap = Artwork.Display(path);
        var box = GridOf();
        box.Height = 231;
        var image = box.Put(new Image { Source = bitmap, Stretch = Stretch.Uniform });
        if (bitmap != null)
        {
            image.Cursor = Cursors.Hand;
            image.ToolTip = "큰 표지 보기";
            image.MouseLeftButtonUp += (_, _) => Zoom(path);
        }
        else
        {
            box.Put(Col(Ui.Icon("library", 37, Dim), Txt("표지 없음", 13, Dim).Space(0, 10)).At(HorizontalAlignment.Center));
        }
        picture.Put(Box(box, "#0F1319", 9, Line, 3));
        if (info?.HasImage == true && File.Exists(item.Cover))
        {
            if (trial)
                picture.Put(Txt("카드에는 기존 표지를 우선 표시합니다.", 12, Soft, false, true).Space(0, 8));
            else
            {
                var use = picture.Put(Check("목록에서 이 표지 사용", item.PreferOnlineCover).Space(0, 11));
                use.Click += (_, _) => { try { home.Db.ModifyInfo(item, m => m.PreferOnlineCover = use.IsChecked == true); } catch (Exception ex) { Sheet.Warn(ex.Message); } };
            }
        }
        var about = lead.Put(Col(), 1);
        var row = about.Put(new WrapPanel());
        string label = trial ? ProductIds.Input(InputCode.Text)?.Text ?? "" : item.Code;
        if (label == "") label = info?.SourceCode ?? "";
        if (label != "")
            row.Put(Badge(label, Green, Deep).Space(0, 0, 8, 5));
        var date = trial ? info!.Released : item.CatalogDate;
        if (date != "")
            row.Put(Txt(date, 12.5, Soft).Space(2, 0, 0, 5));
        string title = jp && info != null ? info.TitleJa : trial ? item.Words.Title(info!) : item.DisplayTitle;
        if (title == "")
            title = item.Name;
        var heading = about.Put(Txt(title, 17.5, White, true, true).Space(0, 4, 0, 8));
        heading.LineHeight = 25;
        if (info != null && (!trial && item.Words.Title(info) != item.DisplayTitle && !item.KeepWording || jp && item.Words.Title(info) != info.TitleJa))
            about.Put(Txt(item.Words.Title(info), 13, Soft, false, true).Space(0, 0, 0, 8));
        string studio = trial ? info!.Maker : item.DisplayStudio;
        if (studio != "")
            about.Put(Txt(studio, 13.5, Soft, false, true).Space(0, 0, 0, 6));
        about.Put(Txt("출연 배우", 12.5, Dim, true).Space(0, 7, 0, 8));
        var chips = about.Put(new WrapPanel());
        var subject = trial ? new Movie { Online = info } : item;
        var names = subject.ActorLines();
        foreach (var entry in names)
        {
            bool hasFace = home.Db.Settings.CatalogPhotos && entry.Portrait != "";
            var caption = GridOf("a *");
            if (hasFace)
            {
                var face = caption.Put(new Portrait(entry.Portrait, 27).Space(0, 0, 7));
                face.Loaded += (_, _) => face.Start();
            }
            caption.Put(Txt(entry.Label, 13.5, hasFace ? White : Soft, true), 1);
            var chip = Btn(caption, () => ShowPerson(entry, subject, trial), "chip", null, hasFace ? 36 : 30);
            chip.Padding = new(hasFace ? 5 : 10, 2, 10, 3);
            chip.MaxWidth = 284;
            chip.Tag = entry;
            chip.Hint(string.Join("\n", entry.Names.Prepend(entry.Label).Distinct().Take(12).Append("배우 프로필 보기")));
            chips.Put(chip.Space(0, 0, 6, 5));
        }
        if (names.Length == 0)
            chips.Put(Txt("등록된 배우가 없습니다.", 13, Dim));
        if (info?.JacketOnly == true)
            about.Put(Badge("DMM 공식 표지", Green, Deep).At(HorizontalAlignment.Left).Space(0, 8));
        else if (info != null)
        {
            var source = about.Put(Btn("FANZA에서 보기  ↗", () => Source(info), "ghost", null, 30).At(HorizontalAlignment.Left).Space(0, 6));
            source.Padding = new(1, 0, 5, 0);
            source.Foreground = Paint(Green);
        }
        if (!trial && item.HasWording)
        {
            var wording = view.Put(GridOf("* a a").Space(0, 12));
            var toggle = wording.Put(Check("제목과 소개의 가림말 정리", !item.KeepWording));
            toggle.Hint("이 영상에서만 가림말 정리 표시를 켜거나 끕니다. 받은 원문은 보존됩니다.");
            toggle.Click += (_, _) =>
            {
                try
                {
                    home.Db.ModifyInfo(item, m => m.KeepWording = toggle.IsChecked != true);
                    jp = false;
                    Render();
                }
                catch (Exception ex) { Sheet.Warn(ex.Message); }
            };
            if (!home.CatalogJobs.Busy)
                wording.Put(Btn("가림말 사전", () => { if (WordEditor.Create(home, Sheet).ShowForm() == true) Render(); }, "ghost", null, 30), 1);
            if (item.CanRepair && !busy)
                wording.Put(Btn("가림말 다시 번역", () => RepairText(), "active", null, 30).Space(4), 2);
        }
        view.Put(Rule().Space(0, 18, 0, 14));
        ShowTags(info, trial, busy);
        var headingRow = view.Put(GridOf("* a a"));
        headingRow.Put(Txt("영상 소개", 15, White, true));
        if (info != null)
        {
            if (info.TitleKo != "" || info.PlotKo != "" || item.Words.HasSource(info))
                headingRow.Put(Btn(jp ? (info.TitleKo != "" || info.PlotKo != "" ? "한국어 보기" : "정리한 문장") : "일본어 원문", () => { jp = !jp; Render(); }, "active", null, 30), 1);
            if (info.TitleJa != "" && !trial && item.Description != "")
            {
                var original = headingRow.Put(Btn("받은 소개", () => MoaPlay.Sheet.Info(Sheet, "받은 작품 소개", item.Words.Plot(info) != "" ? item.Words.Plot(info) : "공개된 소개가 없습니다."), "ghost", null, 30).Space(6), 2);
            }
        }
        string plot = jp && info != null ? info.PlotJa : trial ? item.Words.Plot(info!) : item.DisplayPlot;
        var desc = view.Put(Txt(plot != "" ? plot : "등록된 소개가 없습니다. 품번으로 조회하거나 직접 편집할 수 있습니다.", 14.5, plot != "" ? Soft : Dim, false, true).Space(0, 10));
        desc.LineHeight = 23;
        if (info != null)
        {
            List<string> notes = [];
            if (!info.HasImage)
                notes.Add("표지를 받지 못했습니다.");
            if (!info.JacketOnly && info.Cast.Length == 0 && item.ActorLines().Length == 0)
                notes.Add("공개된 배우 정보가 없습니다.");
            if (home.Db.Settings.CatalogPhotos && info.MissingPhotos)
                notes.Add("일부 배우 사진을 받지 못했습니다.");
            if (info.NeedsTranslation && home.Db.Settings.LocalizeCatalog)
                notes.Add("일부 번역을 마치지 못해 원문을 표시합니다.");
            if (notes.Count > 0)
                view.Put(Txt(string.Join(" ", notes), 12.5, Amber, false, true).Space(0, 9));
        }
        view.Put(Txt("파일   " + item.Name, 12, Dim).Hint(item.FilePath).Space(0, 16));
    }
}
