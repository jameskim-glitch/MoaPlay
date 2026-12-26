#if AUDIT
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Threading;
namespace MoaPlay;

public static partial class UiAudit
{
    static IEnumerable<T> Children<T>(DependencyObject element) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var item = VisualTreeHelper.GetChild(element, i);
            if (item is T match)
                yield return match;
            foreach (var row in Children<T>(item))
                yield return row;
        }
    }
    static void Press(Button btn) => btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Refused(Action action, string note)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException) { Check(true, note); return; }
        throw new InvalidOperationException("expected refusal " + note);
    }
    static void AdditionalPeopleChecks(Library db, Movie a, Movie b, Movie c, Movie d, Movie e)
    {
        var index = db.ActorsIndex;
        var one = index.Find("f:301")!;
        var two = index.Find("f:303")!;
        db.JoinPeople(one, two, true, true);
        var combined = index.Find("f:301")!;
        Check(combined.Films.Length == 5 && combined.Ids.Length == 2 && combined.Members.Length == 3 &&
            combined.Plays == new[] { a, b, c, d, e }.Sum(movie => movie.Plays), "manual different IDs with two confirmations preserve both sources");
        db.SplitPerson(combined, "f:303");
        Check(index.Find("f:301")!.Films.Length == 3 && index.Find("f:303")!.Films.Length == 2, "different-ID grouping can be undone");
        var main = index.Find("f:301")!;
        var next = index.Find("f:302")!;
        db.JoinPeople(main, next, true, true);
        var both = index.Find("f:302")!;
        Check(both.Films.Length == 4 && b.ActorLines().Length == 1 && b.ActorLines()[0].Sources.Length == 2 && b.CastNames.Length == 1 &&
            both.Plays == a.Plays + b.Plays + c.Plays + e.Plays, "two linked credits on the same video counted once");
        db.SplitPerson(both, "f:302");
        var extra = new Movie { FilePath = Path.Combine(outdir, "sample new.mp4"), Actors = ["새 활동명"], Tags = ["사진"] };
        db.Import([extra]);
        var key = ActorKey.Local("새 활동명");
        db.JoinPeople(index.Find(key)!, index.Find("f:301")!, true);
        db.Remove(extra);
        Check(index.Find(key)!.Name == "새 활동명" && new Filter(Actor: "새활동명").Apply(db.Items).Count == 3, "linked name remembered after removing the only file credited to the primary");
        db.MakePrimary(index.Find(key)!, "f:301");
        db.SplitPerson(index.Find("f:301")!, key);
        Check(index.Find(key) == null && new Filter(Actor: "새활동명").Apply(db.Items).Count == 0, "separating a dormant name removes that alias");
        var later = new Movie { FilePath = Path.Combine(outdir, "new appearance.mp4"), Actors = ["모리 나츠"] };
        db.Import([later]);
        Check(index.Find("f:301")!.Films.Contains(later) && later.CastNames.Single() == "모리 하나" && later.Actors.Single() == "모리 나츠", "subsequent imports inherit confirmed name links");
        db.Remove(later);
        string photo = Artwork.Save(ExampleFace(3), avatar: true, validateOnly: true);
        Check(!File.Exists(Artwork.PathFor(photo)), "personal photo preview does not write a file");
    }
    public static async void PeopleRun(App app)
    {
        if (outdir == "")
        {
            app.Shutdown(2);
            return;
        }
        app.DispatcherUnhandledException += (_, e) => { Log("unhandled " + e.Exception); e.Handled = true; app.Shutdown(4); };
        try
        {
            Paths.Init();
            WordingCases();
            var image = ExampleFace(0);
            string otherPhoto = Artwork.Save(ExampleFace(1), avatar: true);
            var handler = new ProfileHttp(image, ExampleFace(2));
            using var client = new HttpClient(handler);
            var api = new Fanza(client);
            await ValidateProfiles(api, handler);
            string demo = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
            string folder = Directory.CreateDirectory(Path.Combine(outdir, "PRIVATE")).FullName;
            var db = new Library();
            var multilingual = NamesJP.Convert("777", "森はな（森なつ／なな）（ゆき）", "もりはな");
            Check(multilingual.Display == "모리 하나" && multilingual.OtherNames.Contains("森なつ") && multilingual.OtherNames.Contains("유키") &&
                multilingual.OtherNames.Contains("나나"), "several former-name groups and an incomplete reading");
            var current = NamesJP.Convert("301", "森はな", "もりはな");
            var old = NamesJP.Convert("301", "森なつ", "もりなつ");
            var same = NamesJP.Convert("303", "森はな", "もりはな");
            var unrelated = NamesJP.Convert("302", "青井なな", "あおいなな");
            var firstInfo = new WorkInfo
            {
                ProductId = "moa00017",
                SourceCode = "MOA-017",
                TitleJa = "海へ向かう列車",
                TitleKo = "바다로 가는 기차",
                Released = "2026-08-02",
                PlotJa = "海辺の町を走る列車。",
                PlotKo = "바닷가 마을을 달리는 기차.",
                Maker = "모아 스튜디오",
                Cast = [current],
                SavedUtc = new DateTime(2026, 8, 5, 0, 0, 0, DateTimeKind.Utc),
                Genres = [GenreTerms.FromSource("4114", "ドラマ")!]
            };
            Movie Film(int i, string title, Credit[] cast, string[]? actors = null)
            {
                string path = Path.Combine(folder, title + ".mp4");
                File.Copy(demo, path);
                string cover = Path.ChangeExtension(path, ".jpg");
                MakeCover(cover, i);
                var work = firstInfo with
                {
                    ImageKey = Artwork.Save(File.ReadAllBytes(cover)),
                    ProductId = $"moa{17 + i:00000}",
                    SourceCode = $"MOA-{17 + i:000}",
                    TitleKo = title,
                    Cast = cast,
                    Released = $"202{6 - i}-04-05",
                    SavedUtc = firstInfo.SavedUtc.AddDays(-i)
                };
                return new Movie { FilePath = path, Cover = cover, Code = work.SourceCode, Title = "", Online = work, Actors = actors ?? [], Rating = 5 - i % 3, Favorite = i == 0, Plays = 5 - i % 4, Duration = 10, Tags = ["여행"] };
            }
            var a = Film(0, "바다로 가는 기차", [current]);
            var b = Film(1, "호수의 아침", [old, unrelated]);
            var c = Film(2, "우리의 여름", [], ["모리 나츠"]);
            c.Aliases["모리 나츠"] = ["Natsu Mori", "숲의 여름"];
            var d = Film(3, "저녁 산책", [same]);
            var e = Film(4, "함께한 날들", [unrelated, same]);
            var lists = new[] { a, b, c, d, e };
            db.Import(lists);
            var index = db.ActorsIndex;
            Performer Main() => index.Find("f:301")!;
            Performer Other() => index.Find(ActorKey.Local("모리 나츠"))!;
            Check(index.All.Count == 4 && Main().Films.Length == 2 && Main().Names.Contains("모리 나츠") && Main().Names.Contains("Natsu Mori"), "automatic links for previous names by FANZA ID and reversed romanization");
            Check(new Filter(PersonKey: "f:301").Apply(lists).Count == 2 && index.Find("f:303")!.Films.Length == 2 && new Filter(Actor: "Natsu Mori").Apply(lists).Count == 3, "exact identity filter separates homonyms, alias search across titles");
            Check(index.Pairs().Any(p => p.Shared.Contains("모리") || p.Shared.Contains("森")) && index.Suggestions(Main()).ContainsKey(Other().Key), "review suggestions from aliases");
            var duplicate = Film(5, "수평선", [same, current], ["모리 하나"]);
            Check(duplicate.ActorLines().Length == 3 && duplicate.CastNames.Distinct().Count() == 3, "ambiguous local name cannot absorb two official credits");
            var renew = firstInfo.FillFrom(firstInfo with
            {
                Cast = [old with { PhotoKey = otherPhoto }]
            });
            Check(renew.Cast[0].Names().Contains("森なつ") && renew.Cast[0].PhotoKey == otherPhoto, "same-ID refresh retains earlier spelling and photo");
            var never = firstInfo.FillFrom(firstInfo with
            {
                Cast = [same with { PhotoKey = otherPhoto }]
            });
            Check(never.Cast[0].PhotoKey == "", "no profile copying by equal spelling");
            var personal = new PersonEdit { Name = "모리 나츠", Aliases = ["여름별"], Photo = otherPhoto, Birthday = "1991-07-09", Origin = "교토", Bio = "여행 단편에서 사용한 활동명." };
            db.EditPerson(Other(), personal);
            Refused(() => db.JoinPeople(Main(), Other(), false), "confirmation required");
            Refused(() => db.JoinPeople(Main(), index.Find("f:303")!, true), "distinct numbers require separate confirmation");
            Refused(() => new ActorBook { Links = new() { { "f:1", "f:2" }, { "f:2", "f:1" } } }.Check(), "link cycles blocked");
            Refused(() => new ActorBook { Edits = new() { { "f:1", new() { Photo = "../file" } } } }.Check(), "profile path injection blocked");
            var shell = new Shell(db, api);
            Hide(shell);
            shell.Show();
            await Task.Delay(480);
            var panel = new ActorPanel(shell, shell, Main(), true);
            HideSheet(panel.Sheet);
            panel.Sheet.Show();
            await Until(() => db.Book.Profiles.ContainsKey("301"), "legacy profile opens and fills only missing details", 10000);
            await Task.Delay(140);
            Check(Main().Facts?.Height == "165" && Main().Picture != "" && handler.Gets == 1 && Main().Names.Contains("もりなつ") && ReferenceEquals(a.Online!.Cast[0], current), "profile photo and fields without rewriting any movie");
            panel.Sheet.Close();
            int count = handler.Posts;
            var secondPanel = new ActorPanel(shell, shell, Main(), true);
            HideSheet(secondPanel.Sheet);
            secondPanel.Sheet.Show();
            await Task.Delay(200);
            Check(count == handler.Posts, "opening cached actor is local");
            secondPanel.Sheet.Close();
            db.Settings.AutoProfiles = false;
            var third = new ActorPanel(shell, shell, index.Find("f:303")!, true);
            HideSheet(third.Sheet);
            third.Sheet.Show();
            await Task.Delay(130);
            third.Sheet.Close();
            Check(count == handler.Posts, "automatic profile fetch opt-out");
            var rev = db.Book.Profiles;
            using (var cancel = new CancellationTokenSource(25))
            {
                var outcome = await ProfileLoad.Run(db, api, ["302"], (_, _) => { }, cancel.Token);
                Check(ReferenceEquals(db.Book.Profiles, rev) && outcome.Stored == 0, "profile refresh cancellation");
            }
            count = handler.Posts;
            var missing = await ProfileLoad.Run(db, api, ["302", "302"], (_, _) => { }, default);
            Check(missing.Stored == 1 && index.Find("f:302")!.Picture != "" && handler.Posts == count + 1, "repeated actor number loads once");
            Check(db.UpdateProfiles(["302"], new Dictionary<string, Credit> { { "302", unrelated } }, rev) == 0, "stale response rejected");
            db.EditPerson(Main(), new()
            {
                Birthday = "1990-05-18"
            });
            Refused(() => db.JoinPeople(Main(), Other(), true), "conflicting birth dates blocked");
            db.EditPerson(Main(), new()
            {
                Birthday = "1991-07-09",
                Origin = "교토",
                Bio = "여행과 일상을 담은 단편에 출연한 가상 배우입니다."
            });
            var before = JsonSerializer.Serialize(lists);
            var previous = Main();
            await ActorInteraction(shell, a, b, c);
            Check(JsonSerializer.Serialize(lists) == before, "grouping changes no original film, tag, title, caption, photo or playback data");
            Check(new Filter(Actor: "여름별").Apply(lists).Count == 3 && new Filter(Query: "Natsu Mori").Apply(lists).Count == 3 &&
                new Filter(Query: "숲의 여름").Apply(lists).Count == 3 && Main().Films.Length == 3, "all manual aliases searchable on every linked film");
            Refused(() => db.EditPerson(previous, new()), "stale profile edits ignored");
            Check(db.AddNames([a, b, c], ["모리 나츠"], []) == 0, "bulk edit avoids adding a second entry for an existing alias");
            Check(ReferenceEquals(a.Online!.Cast[0], current) && a.Plays == 5 && a.Rating == 5, "original credits and statistics intact after bulk operation");
            await WordingTests(shell, a, handler);
            db.SaveSettings();
            var zip = Path.Combine(outdir, "people.zip");
            Archive.Save(db, zip);
            Check(Archive.Load(zip).People.Links.Count == 1, "group and full profile archive");
            shell.Close();
            var priorRoot = Paths.Root;
            using (var sameDb = new Library())
            {
                var p = sameDb.ActorsIndex.Find("f:301")!;
                Check(p.Films.Length == 3 && p.Birthday == "1991-07-09" && File.Exists(p.Picture) && sameDb.Items.Where(i => i.IncludesPerson(p.Key)).All(i => i.SearchText().Contains("여름별")), "reopen identity, notes, photo and alias search");
            }
            Paths.Root = Path.Combine(outdir, "restored");
            Paths.Init();
            using (var restored = new Library())
            {
                restored.Restore(Archive.Load(zip, restored));
                var p = restored.ActorsIndex.Find("f:301")!;
                Check(restored.Words.Clean("여O길") == "여행길" && restored.Words.Clean("列●旅") == "列車旅", "personal rules restored from backup");
                Check(File.Exists(p.Picture) && File.Exists(Artwork.PathFor(otherPhoto)) && p.Members.Length == 2 && p.Films.Length == 3, "restore portrait, local photo, previous identities and linked videos");
                string separate = ActorKey.Local("모리 나츠");
                restored.MakePrimary(p, separate);
                var alt = restored.ActorsIndex.Find("f:301")!;
                Check(alt.Name == "모리 나츠" && alt.Primary.Edit.Photo == otherPhoto && alt.Films.Length == 3, "switch primary actor and picture without losing credits");
                restored.MakePrimary(alt, "f:301");
                restored.SplitPerson(restored.ActorsIndex.Find("f:301")!, separate);
                Check(restored.ActorsIndex.Find("f:301")!.Films.Length == 2 && restored.ActorsIndex.Find(separate)!.Primary.Edit.Photo == otherPhoto &&
                    new Filter(Actor: "여름별").Apply(restored.Items).Count == 1, "reversible split restores per-name photos and alias search");
            }
            Paths.Root = priorRoot;
            AdditionalPeopleChecks(db, a, b, c, d, e);
            WatchScale(db, folder, firstInfo);
            db.Dispose();
            Log("PASS");
            app.Shutdown(0);
        }
        catch (Exception ex) { Log("FAILED " + ex); app.Shutdown(1); }
    }
}
#endif
