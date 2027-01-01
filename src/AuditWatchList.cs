#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void WatchListRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            using var db = new Library();
            var pref = db.Settings;
            pref.AutoUpdates = pref.AutoCatalog = pref.AutoProfiles = pref.Preview = pref.FolderTag = false;
            pref.Resume = pref.Muted = true;
            string art = Path.Combine(outdir, "포스터.jpg");
            MakeCover(art, 1);
            var http = new FilmHttp([File.ReadAllBytes(art)]);
            using var client = new System.Net.Http.HttpClient(http);
            var api = new Fanza(client);
            var cache = new FilmCache();
            var one = DemoClip("아침 산책", outdir, 1);
            var two = DemoClip("여행 이야기", outdir, 2);
            one.Online = ExampleListing(0).AsWork() with { Cast = [NamesJP.Convert("301", "森はな", "もりはな")] };
            two.Online = ExampleListing(49, "302").AsWork() with { Cast = [NamesJP.Convert("302", "森なつ", "もりなつ")] };
            db.Import([one, two]);
            Performer Actor(string id = "301") => db.ActorsIndex.Find("f:" + id)!;
            var shell = new Shell(db, api);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 2, "watch library ready");
                var profile = await OpenTestSheet(shell, "배우 프로필", () => shell.OpenActor("f:301"));
                Press(BatchButton(profile, "관심 배우 등록"));
                Check(db.Follows("f:301") && db.WatchDays == 0 && http.Posts == 0, "registration does not initiate external requests");
                profile.Close();
                db.Follow(Actor("302"));
                db.JoinPeople(Actor(), Actor("302"), true, true);
                Check(db.Follows().Length == 1 && db.Follows("f:302") && db.DueWatches(DateTime.UtcNow, true).Length == 2 &&
                    db.DueWatches(DateTime.UtcNow).Length == 0, "linked names share a single subscription and default to manual");
                var date = DateTime.UtcNow.AddDays(-8);
                var first = new FilmShelf("301", date, Enumerable.Range(2, 48).Select(i => ExampleListing(i)).ToArray());
                var other = new FilmShelf("302", date, Enumerable.Range(48, 9).Select(i => ExampleListing(i, "302")).ToArray());
                cache.Store(first, default);
                cache.Store(other, default);
                db.ObserveShelf(first);
                db.ObserveShelf(other);
                Check(db.UnreadCount() == 0, "no false new releases on first complete snapshots");
                var initial = await WatchView.Read(db, default);
                Check(initial.Rows.Length == 55 && initial.Actors.Length == 1 && initial.Cached == 2 && http.Posts == 0, "offline roster deduplicates across actor IDs");
                db.SetWatchDays(7);
                Check(db.DueWatches(date.AddDays(6)).Length == 0 && db.DueWatches(DateTime.UtcNow).Length == 2, "saved interval and due calculations");
                await shell.CheckWatches(false, null, default);
                Check(db.DueWatches(DateTime.UtcNow).Length == 0 && http.Posts == 3 && db.UnreadCount() == 3 && http.Gets == 0,
                    "complete two-source refresh without downloading covers, exactly three new films");
                db.ObserveShelf(first);
                Check(db.UnreadCount() == 3, "out of order shelf cannot regress baseline");
                var update = await WatchView.Read(db, default);
                Check(update.Rows.Length == 58 && update.NewIds.SetEquals([FilmId(0), FilmId(1), FilmId(57)]) &&
                    update.Rows.Count(x => x.Owned) == 2, "newly observed and owned rows are independent");
                string C(int n) => ProductIds.DisplayCode(FilmId(n));
                var films = new FilmWindow(shell, shell, Actor(), api, true);
                Hide(films);
                films.Show();
                await Until(() => films.Films.Length == 58 && !films.Busy, "real filmography ready for wishlist");
                var wish = FindSceneButton(films, C(1) + " 찜하기");
                Press(wish);
                Check(db.Wished(FilmId(1)) && db.Settings.Wishes.Count == 1 && db.Items.Count == 2, "save unowned movie from film card without creating fake library record");
                var details = films.Detail(films.Films.Single(r => r.Entry.Id == FilmId(1)));
                HideSheet(details); details.Show();
                Press(BatchButton(details, "찜 해제"));
                Check(!db.Wished(FilmId(1)), "remove wishlist item from detail");
                Press(BatchButton(details, "찜하기"));
                details.Close(); films.Close();
                int posts = http.Posts;
                var panel = await OpenTestSheet(shell, "관심 배우·찜", () => Press(BatchButton(shell, "관심 배우·찜")));
                await Until(() => Children<Button>(panel).Any(b => (b.ToolTip as string) == C(1) + " 찜 해제"), "saved wishlist status on new tab");
                Snap(panel, "watchlist");
                Check(http.Posts == posts, "opening interest page uses offline snapshots");
                Press(BatchButton(panel, "찜한 작품"));
                Check(Children<TextBlock>(panel).Any(x => x.Text == "미보유"), "unowned badge");
                var detail = await OpenTestSheet(panel, "작품 정보", () => Press(FindSceneButton(panel, C(1) + " 작품 정보")));
                Check(Children<TextBlock>(detail).Any(x => x.Text.Contains(FilmTitle(1))), "work details from saved information");
                detail.Close();
                Press(BatchButton(panel, "새 출연작 1편 확인 완료"));
                Check(db.UnreadCount() == 2 && db.Wished(FilmId(1)), "mark just the filtered results read");
                Press(BatchButton(panel, "새 출연작"));
                var seen = await OpenTestSheet(panel, "새 출연작 확인", () => Press(BatchButton(panel, "새 출연작 2편 확인 완료")));
                Press(BatchButton(seen, "확인 완료"));
                await Until(() => db.UnreadCount() == 0, "dismiss remaining new releases");
                var period = Children<ComboBox>(panel).First();
                period.SelectedIndex = 2;
                Check(db.WatchDays == 3, "select refresh interval");
                panel.Close();
                var newItem = DemoClip("보관함에 추가한 작품", outdir, 3);
                newItem.Online = ExampleListing(1).AsWork();
                db.Import([newItem]);
                var transition = await WatchView.Read(db, default);
                Check(transition.Rows.Single(r => r.Entry.Id == FilmId(1)) is { Owned: true, Offline: false } row &&
                    row.Files.Single().Movie.Key == newItem.Key && db.Wished(FilmId(1)), "import moves wish to owned without deleting the saved choice");
                panel = await OpenTestSheet(shell, "관심 배우·찜", shell.ShowWatchList);
                await Until(() => Children<Button>(panel).Any(b => b.ToolTip as string == C(1) + " 바로 재생"), "play available after ownership changes");
                Press(FindSceneButton(panel, C(1) + " 바로 재생"));
                await Until(() => shell.PlayerWindow is { engine.Loaded: true } p && p.Movie == newItem, "play the actual acquired file");
                shell.PlayerWindow!.Close();
                http.Kind = "malformed";
                await shell.CheckWatches(true, null, default);
                Check(db.UnreadCount() == 0 && (await WatchView.Read(db, default)).Rows.Length == 58, "partial data does not change unread state or prior listings");
                http.Kind = "";
                http.Slow = 600;
                using (var cancel = new CancellationTokenSource(90))
                {
                    string result = await shell.CheckWatches(true, null, cancel.Token);
                    Check(result.Contains("중지") && db.UnreadCount() == 0, "cancel refresh preserves completed snapshots");
                }
                var future = ExampleListing(90) with { Date = DateTime.Today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
                db.Wish(future, true);
                Check((await WatchView.Read(db, default)).Rows.Count(update.Upcoming) == 1, "future releases are recognized even without cache");
                using (var again = new Library())
                    Check(again.WatchDays == 3 && again.Follows().Single().Ids.Length == 2 && again.Settings.Wishes.Count == 2 &&
                        again.UnreadCount() == 0, "wishes, links, seen status and local schedule persist");
                var zip = Path.Combine(outdir, "관심.zip");
                Archive.Save(db, zip);
                db.Unfollow("f:302");
                Check(db.Follows().Length == 0 && db.Settings.Wishes.Count == 2 && db.WatchDays == 0 && db.Digests().Length == 0,
                    "unfollow every alias and erase baselines, preserving wishes");
                db.Restore(Archive.Load(zip, db));
                Check(db.WatchDays == 0 && db.Settings.Wishes.Count == 2 && db.Follows().Length == 1, "restore selections but never enable network checks from a backup");
                db.RemoveCatalog();
                Check(db.Settings.Followed.Count == 0 && db.Settings.Wishes.Count == 0 && db.Items.Count == 3, "clear catalog also removes watch metadata while keeping media");
            }
            finally { shell.PlayerWindow?.Close(); shell.Close(); }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif
