using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal static class ProfileLoad
{
    internal sealed record Result(int Stored, int Unavailable, int MissingPhotos, string Error)
    {
        public string Text => (Error != "" ? Error + "  " : "") + (Stored > 0 ? $"배우 프로필 {Stored:N0}건 저장" : "") +
            (Unavailable > 0 ? (Stored > 0 ? "   ·   " : "") + $"확인하지 못한 번호 {Unavailable:N0}건" : "") +
            (MissingPhotos > 0 ? $"   ·   사진 없음 {MissingPhotos:N0}건" : "");
    }
    public static async Task<Result> Run(Library db, IProfileSource client, IEnumerable<string> target, Action<int, int> progress, CancellationToken ct)
    {
        var valid = db.ActorsIndex.ActiveIds;
        var ids = target.Where(valid.Contains).Distinct().ToArray();
        var original = db.Book.Profiles;
        var received = new Dictionary<string, Credit>();
        int checkedIds = 0, stored = 0, unverified = 0, missing = 0;
        bool withPhotos = db.Settings.CatalogPhotos;
        string error = "";
        void Apply()
        {
            if (received.Count == 0)
                return;
            int saved = db.UpdateProfiles(received.Keys.ToArray(), received, original);
            stored += saved;
            unverified += received.Count - saved;
            received.Clear();
        }
        try
        {
            foreach (var block in ids.Chunk(5))
            {
                ct.ThrowIfCancellationRequested();
                progress(checkedIds, ids.Length);
                var result = await client.FetchProfiles(block, withPhotos, ct);
                ct.ThrowIfCancellationRequested();
                foreach (var id in block)
                {
                    if (result.TryGetValue(id, out var row) && row.Valid() && row.Id == id)
                    {
                        received.Add(id, row);
                        if (withPhotos && row.PhotoKey == "" && db.ActorsIndex.Find("f:" + id)?.Members.FirstOrDefault(x => x.Id == id)?.Picture == "")
                            missing++;
                    }
                    else
                        unverified++;
                }
                checkedIds += block.Length;
                progress(checkedIds, ids.Length);
                if (received.Count >= 200)
                    Apply();
            }
        }
        catch (LookupProblem e) { error = e.Message; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { error = "조회를 중지했습니다."; }
        // An individually closed profile must not write a late result.
        if (ids.Length > 5 || !ct.IsCancellationRequested)
            Apply();
        return new(stored, unverified, missing, error);
    }

    internal static void Open(Shell home)
    {
        if (home.importing != null || home.CatalogJobs.Busy)
        {
            home.Toast("스캔과 작품 조회가 끝난 뒤에 보완할 수 있습니다.");
            return;
        }
        if (home.CatalogJobs.Profiles is not { } source)
            return;
        var index = home.Db.ActorsIndex;
        var missing = index.All.SelectMany(p => p.Pending(home.Db.Settings.CatalogPhotos)).Distinct().ToArray();
        var all = index.ActiveIds.ToArray();
        var s = new Sheet(home, "배우 프로필 보완", 526);
        var choice = Combo(["빠진 정보만 받기", "전체 배우 새로 조회"]);
        s.Body.Put(Field("라이브러리 전체", choice));
        var headline = s.Body.Put(Txt("", 16, Green, true, true).Space(0, 16));
        var prompt = s.Body.Put(Txt("FANZA 배우 번호가 있는 항목만 조회합니다. 직접 편집한 프로필과 활동명 연결, 작품 정보는 그대로 둡니다.", 13.5, Soft, false, true).Space(0, 10));
        prompt.LineHeight = 21;
        s.Body.Put(Txt(home.Db.Settings.CatalogPhotos ? "같은 번호는 한 번만 조회합니다. 제공되는 사진도 함께 받습니다." : "배우 사진 받기가 꺼져 있어 프로필 정보만 조회합니다.", 13, Dim, false, true).Space(0, 8));
        var bar = s.Body.Put(new ProgressBar { Height = 5, Minimum = 0, Maximum = 1, Foreground = Paint(Green), Background = Paint(Line), BorderThickness = new(0) }.Space(0, 16));
        bar.ShowIf(false);
        var status = s.Body.Put(Txt("", 13.5, Green, true, true).Space(0, 10));
        status.ShowIf(false);
        CancellationTokenSource? job = null;
        bool changed = false;
        var close = s.Option("닫기", () => { if (job != null) job.Cancel(); else s.Close(); });
        Button go = null!;
        go = s.Option("조회 시작", () => _ = Load(), true);
        string[] Selected() => choice.SelectedIndex == 0 ? missing : all;
        void Count()
        {
            headline.Text = Selected().Length == 0 ? "추가로 받을 배우 정보가 없습니다" : $"배우 번호 {Selected().Length:N0}개";
            go.IsEnabled = Selected().Length > 0;
        }
        Count();
        choice.SelectionChanged += (_, _) => Count();
        s.Closing += (_, e) => { if (job != null) { job.Cancel(); e.Cancel = true; } };
        async Task Load()
        {
            if (job != null)
                return;
            using var token = job = new CancellationTokenSource();
            go.ShowIf(false);
            choice.IsEnabled = false;
            bar.ShowIf(true);
            status.ShowIf(true);
            close.Content = "조회 중지";
            try
            {
                var result = await Run(home.Db, source, Selected(), (n, total) =>
                {
                    status.Text = $"프로필 조회 중    {n:N0} / {total:N0}";
                    bar.Value = (double)n / Math.Max(total, 1);
                }, token.Token);
                status.Text = result.Text;
                changed = result.Stored > 0;
            }
            catch (Exception e) { Paths.Log("profiles", e); s.Warn("프로필을 저장하지 못했습니다. 데이터 폴더를 확인하세요."); changed = true; status.ShowIf(false); }
            finally { job = null; close.Content = "닫기"; bar.ShowIf(false); }
        }
        s.ShowDialog();
        if (changed)
            home.Refresh(false);
    }
}
