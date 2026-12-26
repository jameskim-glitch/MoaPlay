#if AUDIT
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void FilmsRun(App app, bool live)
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
            if (live)
                await LiveFilmography();
            else
            {
                var dir = Directory.CreateDirectory(Path.Combine(outdir, "PRIVATE")).FullName;
                byte[][] images = Enumerable.Range(0, 8).Select(i =>
                {
                    string art = Path.Combine(dir, i + ".jpg");
                    MakeCover(art, i);
                    return File.ReadAllBytes(art);
                }).ToArray();
                var http = new FilmHttp(images);
                using var client = new HttpClient(http);
                var api = new Fanza(client);
                var cache = new FilmCache();
                using var db = new Library();
                await ExerciseLookup(api, http, cache);
                LinkTests(db, cache, dir);
                try
                {
                    await BrowseTests(db, api, http, cache, dir, images);
                }
                finally
                {
                    foreach (var w in app.Windows.OfType<Shell>().ToArray())
                        if (w.IsVisible)
                            w.Close();
                }
            }
            Log("PASS");
            app.Shutdown(0);
        }
        catch (Exception ex) { Log("FAILED " + ex); app.Shutdown(1); }
    }
    static async Task BrowseTests(Library db, Fanza api, FilmHttp http, FilmCache cache, string dir, byte[][] images)
    {
        string demo = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
        var who = NamesJP.Convert("301", "森はな", "もりはな") with
        {
            PhotoKey = Artwork.Save(ExampleFace(0), avatar: true)
        };
        var other = NamesJP.Convert("302", "森なつ", "もりなつ");
        db.Settings.AutoCatalog = db.Settings.AutoProfiles = db.Settings.LocalizeCatalog = false;
        db.Settings.Muted = true;
        db.Settings.Preview = false;
        Movie Stored(int i, string part = "", bool linked = true)
        {
            string code = $"MOA-{17 + i:000}";
            string path = Path.Combine(dir, code + part + ".mp4");
            File.Copy(demo, path);
            return new Movie
            {
                FilePath = path,
                Code = code,
                CodeFixed = !linked,
                Plays = 2,
                Rating = 4,
                Duration = 10,
                Height = 720,
                Size = new FileInfo(path).Length,
                Online = linked ? ExampleListing(i).AsWork() with { SourceCode = code, ImageKey = Artwork.Save(images[i % 8]), Cast = [i == 49 ? other : who] } : null
            };
        }
        var first = Stored(0, "-A");
        var second = Stored(0, "-B");
        var original = Stored(2, "", false);
        var file = Stored(5);
        var past = Stored(49);
        var manual = Stored(69, "", false);
        manual.Actors = ["여름별"];
        db.Import([first, second, original, file, past, manual]);
        Performer Actor() => db.ActorsIndex.Find("f:301")!;
        db.JoinPeople(Actor(), db.ActorsIndex.Find("f:302")!, true, true);
        Check(Actor().FilmIds.SequenceEqual(["301", "302"]), "merged profile enumerates all public actor IDs");
        string before = JsonSerializer.Serialize(db.Items);
        string backup = Path.Combine(outdir, "synthetic-backup.zip");
        var shell = new Shell(db, api);
        Hide(shell);
        shell.Show();
        await Task.Delay(320);
        int initial = http.Posts;
        var profile = new ActorPanel(shell, shell, Actor(), true);
        HideSheet(profile.Sheet);
        profile.Sheet.Show();
        await Task.Delay(160);
        var open = Children<Button>(profile.Sheet).Single(b => (b.ToolTip as string) == "보유한 영상과 아직 없는 작품을 함께 보기");
        Check(initial == http.Posts && open.IsVisible, "profile offers filmography without silently contacting the store");
        Snap(profile.Sheet, "30-profile");
        var window = new FilmWindow(shell, profile.Sheet, Actor(), api, true);
        Hide(window, 1128, 775);
        window.Show();
        await Until(() => !window.Busy && window.Films.Length == 58, "loaded merged cast with counted release cards");
        await Until(() => Children<Image>(window).Count(x => x.Source != null) >= 9, "visible cached and public artwork decoded", 15000);
        await Task.Delay(300);
        Check(window.Results.Length == 58 && window.Shown.Length == 8 && window.Message == "" && window.Films.Count(x => x.Owned) == 4, "four works including unlinked file found across whole library");
        Check(http.Posts == initial && window.Films.Single(x => x.Entry.Id == FilmId(0)).Files.Length == 2 && http.Gets < 12, "same work split into two, only current covers requested");
        Snap(window, "31-films");
        await InteractFilms(window, db, http, cache, original, first);
        window.Close();
        profile.Sheet.Close();
        Check(before == JsonSerializer.Serialize(db.Items), "film window, local translations, cancellation and filtering do not change user data");
        await ActorLaunch(shell, Actor(), http, first, second, manual);
        Check(before == JsonSerializer.Serialize(db.Items), "profile navigation returns a film without changing play counts");
        var manualOnly = db.ActorsIndex.Find(ActorKey.Local("여름별"))!;
        Check(manualOnly.NumberConflict(Actor()) == false && manualOnly.FilmIds.SequenceEqual(["302"]), "verified local link is part of the grouped source set");
        Archive.Save(db, backup);
        using (var z = System.IO.Compression.ZipFile.OpenRead(backup))
            Check(z.Entries.All(e => !e.FullName.Contains("filmography") && !e.FullName.Contains(FilmId(12))), "remote cache excluded from library backup");
        var loaded = Archive.Load(backup, false);
        Check(loaded.People.Edits[ActorKey.Local("여름별")].BrowseId == "302", "manual lookup number included in personal backup");
        db.SplitPerson(Actor(), "f:302");
        Check(Actor().FilmIds.SequenceEqual(["301"]) && db.ActorsIndex.Find("f:302")!.FilmIds.SequenceEqual(["302"]), "undo grouping restores distinct IDs");
        var test = new FilmWindow(shell, shell, Actor(), api, false);
        Hide(test, 918, 660);
        test.Show();
        await Until(() => !test.Busy && test.Films.Length == 50, "separate actor reuses own list only");
        Check(test.Films.All(f => f.Actors.SequenceEqual(["301"])) && !Children<Button>(test).Any(x => (x.ToolTip as string)?.Contains("재생") == true), "no stale group credits and no nested playback for viewer");
        int start = http.Posts;
        http.Slow = 600;
        var late = test.Load(true);
        await Until(() => http.Posts > start, "in-flight refresh started", 3500);
        test.Close();
        await late;
        Check(test.Chosen == null && !test.IsVisible && cache.ListFor("301")!.Entries.Length == 50, "closing cancels refresh and prevents late UI changes");
        cache.Clear();
        Check(cache.ListFor("301") == null && cache.Cover(FilmUrl(1)) == null && db.Items.Count == 6 && first.Online!.HasImage, "cache clear leaves library, official and local posters intact");
        shell.Close();
    }
}
#endif

