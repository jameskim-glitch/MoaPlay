using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class ActorPanel
{
    internal void BrowseFilms()
    {
        if (preview || closed || home.CatalogJobs.Films is not { } source)
            return;
        if (!ReferenceEquals(db.ActorsIndex.Find(Person.Key), Person))
            Sync(Person.Key);
        if (closed || Person.FilmIds.Length == 0 && !SetFilmSource())
            return;
        if (closed || Person.FilmIds.Length == 0)
            return;
        var window = new FilmWindow(home, Sheet, Person, source, canGo);
        window.ShowDialog();
        if (closed)
            return;
        if (canGo && window.Chosen != null)
        {
            Play = window.Chosen;
            Sheet.Close();
        }
        else if (!ReferenceEquals(db.ActorsIndex.Find(Person.Key), Person))
            Sync(Person.Key);
    }

    // A locally entered name carries no reliable FANZA identity. Let the user verify
    // a number instead of linking every homonym returned by a name search.
    internal bool SetFilmSource()
    {
        if (preview || closed || Person.Primary.Id != "" || home.CatalogJobs.Profiles is not { } client)
            return false;
        if (loading != null)
        {
            Status("배우 프로필 조회가 끝나면 번호를 연결할 수 있습니다.", Amber);
            return false;
        }
        var current = Person;
        string saved = current.Primary.Edit.BrowseId;
        var s = new Sheet(Sheet, "출연작용 배우 번호", 510);
        s.Body.Put(Head(current.Name, 21));
        s.Body.Put(Txt("직접 등록한 배우입니다. FANZA 배우 페이지에서 확인한 숫자 번호를 입력한 뒤 활동명을 대조해 주세요.", 13.5, Soft, false, true).Space(0, 9));
        var row = s.Body.Put(GridOf("* a").Space(0, 16));
        var box = Input(saved);
        box.MaxLength = 16;
        row.Put(box.Placeholder("FANZA 배우 번호"));
        var query = row.Put(Btn("번호 확인", null, "active").Space(9), 1);
        var result = s.Body.Put(Txt("", 15, Green, true, true).Space(0, 13));
        s.Body.Put(Txt("연결한 번호는 출연작 조회에만 사용합니다. 보관함에 저장한 이름과 영상 정보는 그대로 유지됩니다.", 13, Dim, false, true).Space(0, 10));
        string verified = "";
        bool done = false;
        CancellationTokenSource? request = null;
        void Save(string value)
        {
            try
            {
                if (request != null || value != "" && value != verified)
                    return;
                db.EditPerson(current, current.Primary.Edit with
                {
                    BrowseId = value
                });
                s.Finish();
            }
            catch (Exception ex) { s.Warn(ex.Message); }
        }
        var unlink = s.Option("연결 해제", () => Save(""), false, "ghost");
        unlink.ShowIf(saved != "");
        s.Option("취소");
        var choose = s.Option("이 배우로 연결", () => { if (verified != "") Save(verified); }, true);
        choose.IsEnabled = false;
        box.TextChanged += (_, _) => { verified = ""; result.Text = ""; choose.IsEnabled = false; s.Warn(""); };
        async Task Verify()
        {
            string id = box.Text.Trim();
            if (request != null)
                return;
            if (!ActorKey.ValidId(id))
            {
                s.Warn("FANZA 배우 번호를 숫자로 입력하세요.");
                return;
            }
            s.Warn("");
            using var job = request = new();
            query.IsEnabled = box.IsEnabled = unlink.IsEnabled = choose.IsEnabled = false;
            verified = "";
            result.Text = "배우 정보를 확인하고 있습니다…";
            try
            {
                var found = await client.FetchProfiles([id], false, job.Token);
                if (done)
                    return;
                if (!found.TryGetValue(id, out var credit) || credit.Id != id || !credit.Valid())
                    throw new LookupProblem("번호와 일치하는 배우를 확인할 수 없습니다.");
                verified = id;
                result.Text = string.Join("    ·    ", new[] { credit.Display, credit.Original, credit.Ruby }.Where(x => x != "").Distinct());
                choose.IsEnabled = true;
            }
            catch (Exception ex)
            {
                if (!done)
                {
                    result.Text = "";
                    s.Warn(ex is LookupProblem ? ex.Message : "배우를 확인하지 못했습니다. 잠시 후 다시 시도하세요.");
                }
            }
            finally
            {
                request = null;
                if (!done)
                    query.IsEnabled = box.IsEnabled = unlink.IsEnabled = true;
            }
        }
        query.Click += (_, _) => _ = Verify();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Verify(); } };
        s.Closed += (_, _) => { done = true; request?.Cancel(); };
        if (s.ShowDialog() != true)
            return false;
        Sync(current.Key);
        return !closed && Person.FilmIds.Length > 0;
    }
}

