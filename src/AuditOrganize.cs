#if AUDIT
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace MoaPlay;

public partial class Shell
{
    internal void AuditRescan() => Rescan();
    internal void AuditNextIndex() => Turn(1);
}

public static partial class UiAudit
{
    public static async void OrganizeRun(App app)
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
            string old = Path.Combine(outdir, "여름");
            string sub = Directory.CreateDirectory(Path.Combine(old, "호수")).FullName;
            string extra = Directory.CreateDirectory(Path.Combine(outdir, "여름날")).FullName;
            string target = Path.Combine(outdir, "새 보관함");
            var a = DemoClip("01 여름 기차", old, 1);
            var b = DemoClip("02 여행", sub, 2);
            var c = DemoClip("03 구름 섬", sub, 3);
            var d = DemoClip("04 연못", extra, 4);
            a.Code = "MOA-017";
            a.Online = new WorkInfo
            {
                ProductId = "moa00017",
                SourceCode = a.Code,
                TitleJa = "夏の列車",
                TitleKo = a.Title,
                Genres = [GenreTerms.FromSource("4114", "ドラマ")!],
                Maker = "바다 스튜디오",
                Released = "2025-01-20"
            };
            a.Rating = 5;
            a.Height = 2160;
            a.Width = 3840;
            a.Duration = 2100;
            a.Actors = ["윤서진", "이하늘"];
            a.Aliases["이하늘"] = ["푸른별"];
            a.Bookmarks = [new(1, 2, "터널"), new(4, 5, "하늘")];
            a.Tags = ["여행", "기차"];
            b.Tags = ["풍경", "예고편"];
            b.Plays = 1;
            b.LastPlayed = DateTime.UtcNow.AddDays(-14);
            b.ReleaseDate = "2024";
            b.Height = 1080;
            b.Duration = 1900;
            c.Tags = ["여행기", "극영화"];
            c.Plays = 2;
            c.LastPlayed = DateTime.UtcNow.AddYears(-2);
            c.Height = 720;
            c.Studio = "바다 스튜디오 2";
            c.Duration = 1800;
            d.Tags = ["여정", "풍경"];
            d.Duration = 0;
            pref.Folders = [old, extra];
            db.Import([a, b, c, d]);
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await Until(() => shell.VisibleItems.Count == 4, "loaded test library");
            try
            {
                SmartList Saved(string name, Filter rule) => new(Guid.NewGuid().ToString("N"), name, rule);
                SmartList Plan(string name) => db.Settings.SmartLists.Single(x => x.Name == name);
                void Films(Filter f, string what, params Movie[] expected)
                {
                    var actual = f.Apply(db.Items);
                    Check(actual.Count == expected.Length && actual.ToHashSet().SetEquals(expected), what);
                }
                void GuidePaths(FrameworkElement control)
                {
                    // The manual shows only the synthetic folder hierarchy.
                    // Never include the machine's user or build path.
                    foreach (var text in Children<TextBlock>(control).Where(t => t.Text.Contains(outdir)))
                        text.Text = text.Text.Replace(outdir, @"D:\영상 보관함");
                }
                shell.Browse("폴더");
                shell.UpdateLayout();
                var root = shell.categories.Single(x => x.Key == old);
                Check(root.Count == 3 && root.Plays == 3 && root.Size == a.Size + b.Size + c.Size &&
                    root.Duration == a.Duration + b.Duration + c.Duration && root.Children.Single().Count == 2,
                    "parent aggregates descendants without matching a sibling with the same prefix");
                Press(FindSceneButton(shell, "하위 폴더 펼치기"));
                Check(shell.categories.Any(x => x.Key == sub && x.Depth == 1), "folder expanded");
                shell.ChooseIndex("폴더", old);
                Check(shell.VisibleItems.Count == root.Count && shell.VisibleItems.Sum(x => x.Plays) == root.Plays,
                    "folder badge and result agree");
                var folder = Saved("여름 모음", shell.SmartCriteria());
                shell.Browse("폴더");
                Press(BatchButton(shell, "하위 폴더 포함"));
                Check(!pref.IncludeSubfolders && shell.categories.Single(x => x.Key == old).Count == 1, "direct-only counts");
                shell.ChooseIndex("폴더", old);
                var direct = Saved("바로 아래", shell.SmartCriteria());
                Check(shell.VisibleItems.Single() == a && direct.Criteria.More.DirectOnly, "direct-only selection");
                pref.PinnedFolders = [old];
                shell.Browse("폴더");
                Press(BatchButton(shell, "이 폴더만"));
                Check(shell.categories[0].Key == old && pref.IncludeSubfolders, "pinned roots sort first");
                shell.UpdateLayout();
                GuidePaths(shell.Tiles);
                Snap(shell, "folder-tree");
                shell.ChooseIndex("폴더", sub);
                var nested = Saved("호수 모음", shell.SmartCriteria());
                shell.Browse("태그");
                shell.ChooseIndex("태그", "드라마");
                var genre = Saved("기차 드라마", shell.SmartCriteria());
                Check(genre.Criteria.TagSources?.Single() == "id:4114" && genre.Movies(db.Items).Single() == a, "index captures FANZA identity");
                var local = Saved("직접 추가한 태그", new Filter(ExactTag: "극영화"));
                var legacy = Saved("예전 호환", new Filter(ExactTag: "드라마"));
                var orphan = Saved("연결할 태그", new Filter(ExactTag: "과거의 장르"));
                var query = Saved("드라마 검색", new Filter(Query: "#드라마"));
                var include = Saved("드라마 포함", new Filter { More = new() { TagsAny = "드라마,임시" } });
                var exclude = Saved("드라마 제외", new Filter { More = new() { TagsNot = "드라마" } });
                pref.SmartLists = [folder, direct, nested, genre, local, legacy, orphan, query, include, exclude];
                db.SaveSettings();
                shell.ApplySmartList(genre);
                db.UpdateTerms(new Dictionary<string, string> { { "ドラマ", "극영화" } });
                shell.Refresh();
                Check(Plan(legacy.Name).Criteria.TagSources?.Single() == "id:4114" && Plan(legacy.Name).Movies(db.Items).Single() == a &&
                    Plan(genre.Name).Criteria.ExactTag == "극영화" && shell.VisibleItems.Single() == a, "genre rename preserves old and new lists");
                Check(Plan(local.Name).Movies(db.Items).Single() == c && Plan(orphan.Name).Criteria.TagSources == null,
                    "an identical manual name stays separate and unmapped historical names are not guessed");
                Check(db.TagIndex().Single(x => x.Name == "극영화").Movies == 2 &&
                    db.TagIndex(1).Single(x => x.Name == "극영화").Movies == 1 && db.TagIndex(2).Single(x => x.Name == "극영화").Plays == 0,
                    "tag manager distinguishes counts per source");
                Check(Plan(query.Name).Movies(db.Items).Single() == a && Plan(include.Name).Movies(db.Items).Single() == a &&
                    Plan(exclude.Name).Movies(db.Items).ToHashSet().SetEquals([b, c, d]) &&
                    Plan(query.Name).Criteria.TagChanges().Contains("극영화"), "saved exact tokens and inclusion/exclusion survive translation");
                shell.ApplySmartList(Plan(query.Name));
                Check(shell.VisibleItems.Single() == a && shell.activeSmart?.Id == query.Id, "active smart filter applies linked names");
                var manual = TagCatalog.Manual("극영화");
                db.StyleTags([manual], null, null, true);
                shell.Browse("태그");
                Check(shell.categories.Single(x => x.Key == "극영화") is { Count: 1, Sub: "FANZA" }, "hidden local tag does not inflate the genre count");
                shell.ChooseIndex("태그", "극영화");
                Check(shell.VisibleItems.Single() == a, "mixed sources respect browser visibility");
                db.StyleTags([manual], "영화", 2, false);
                Check(Plan(local.Name).Movies(db.Items).Single() == c && c.HasTag("영화") && a.HasTag("극영화"), "manual rename is isolated");
                db.StyleTags(["id:4114"], null, 1, true);
                shell.Browse("태그");
                Check(shell.categories.All(x => x.Key != "극영화") && db.TagIndex(3).Single().Hidden && Plan(genre.Name).Movies(db.Items).Single() == a,
                    "hide only affects browsing");
                db.StyleTags(["id:4114"], null, 1, false);
                db.StyleTags([TagCatalog.Manual("여정"), TagCatalog.Manual("풍경")], "풍경", 3, false);
                Check(db.TagIndex().Single(x => x.Name == "풍경") is { Movies: 2, Plays: 1, Color: 3 } &&
                    d.TagNames.Length == 1 && d.Tags.Length == 2, "merged stats count each movie once and retain original names");
                shell.Browse("태그");
                Snap(shell, "tag-browser");
                var manager = await OpenTestSheet(shell, "태그 관리", shell.ManageTags);
                var tags = Children<ListBox>(manager).First(x => x.Items.OfType<ManagedTag>().Any());
                tags.SelectedIndex = 0;
                Snap(manager, "tag-management");
                Children<TextBox>(manager.Body).First().Text = "ドラマ";
                Check(tags.Items.Count == 1, "find by Japanese alias");
                manager.Close();
                await Until(() => !shell.HasPrompt, "manager closes");
                Films(new Filter(Query: "여행"), "ordinary text finds title and partial tags", a, b, c);
                Films(new Filter(Query: "#여행"), "hash requires exact tag", a);
                Films(new Filter(Query: "#ドラマ #여행 터널", Scope: Section.Bookmarks), "exact aliases combine with a scene name", a);
                Check(new Filter(Query: "#여행 터널").ApplyBookmarks(db.Items, out _).Single().Mark.Start == 1, "same exact tags in scene search");
                Films(new Filter(Tag: "여행"), "legacy contains rules still work", a, c);
                Films(new Filter(Tag: "여행") { More = new() { ExactAllTags = true } }, "strict all-tags excludes longer names", a);
                Films(new Filter(Tag: "여행,기차")
                {
                    More = new()
                    {
                        ExactAllTags = true,
                        ActorsAny = "푸른별,바람",
                        ActorsNot = "연못",
                        Studios = "바다 스튜디오",
                        ExactStudio = true,
                        From = "2025",
                        To = "2025-01-20",
                        Quality = "4K",
                        MinutesMin = 35,
                        MinutesMax = 35,
                        MarksMin = 2,
                        MarksMax = 2,
                        SizeMin = 0,
                        SizeMax = 100,
                        State = WatchState.Unseen
                    }
                }, "actor aliases plus inclusive limits with an exact studio", a);
                Films(new Filter() { More = new() { ActorsNot = "푸른별" } }, "actor exclusion uses aliases", b, c, d);
                Films(new Filter() { More = new() { Recency = 2 } }, "last month", b);
                Films(new Filter() { More = new() { Recency = 4 } }, "over a year without a play", c);
                Films(new Filter() { More = new() { Recency = 5 } }, "never played", a, d);
                Films(new Filter() { More = new() { From = "2024-12-30", To = "2024" } }, "year only matches a date interval", b);
                Films(new Filter() { More = new() { MinutesMax = 30 } }, "unknown length is not zero", c);
                Films(new Filter() { More = new() { Studios = "바다 스튜디오", ExactStudio = true } }, "exact studio lookup", a);
                var rules = new AdvancedRules { TagsAny = "여행, 풍경", TagsNot = "예고편", MinutesMin = 30 };
                var mixed = Saved("여행이나 풍경", new Filter { More = rules });
                db.SaveSmartLists([.. pref.SmartLists, mixed]);
                Films(mixed.Criteria, "travel or scenery excluding trailers, at least 30 minutes", a);
                foreach (var invalid in new[] { rules with { MinutesMax = 3 }, rules with { MarksMin = -1 }, rules with { From = "2025-02-30" }, rules with { Quality = "unknown" } })
                {
                    try { invalid.Validate(); throw new Exception("accepted invalid condition"); }
                    catch (InvalidDataException) { Check(true, "invalid advanced condition rejected"); }
                }
                shell.ApplySmartList(mixed);
                var advanced = await OpenTestSheet(shell, "고급 검색", shell.AdvancedSearch);
                Snap(advanced, "advanced-search");
                Press(BatchButton(advanced, "조건 적용"));
                await Until(() => !shell.HasPrompt, "advanced dialog closes");
                Check(shell.SmartCriteria().More == rules && shell.VisibleItems.Single() == a, "advanced editor round trip");
                foreach (var (kind, value) in new[] { ("제작사", "바다 스튜디오"), ("출시 연도", "2025"), ("화질", "4K") })
                {
                    shell.Browse(kind);
                    Check(shell.categories.Single(g => g.Key == value).Count == 1, kind + " grouping");
                    shell.ChooseIndex(kind, value);
                    Check(shell.VisibleItems.Single() == a, kind + " result");
                }

                var searchSheet = await OpenTestSheet(shell, "고급 검색", shell.AdvancedSearch);
                var probe = await OpenTestSheet(searchSheet, "길이·화질 확인", () => Press(BatchButton(searchSheet, "길이·화질 확인")));
                Press(BatchButton(probe, "정보 확인 시작"));
                await Until(() => d.Height > 0 && d.Duration > 0, "read missing media information", 18000);
                Check(a.Height == 2160 && a.Duration == 2100, "file analysis leaves known lengths alone");
                probe.Close();
                searchSheet.Close();
                await Task.Delay(150);
                bool updated = false;
                var editor = await OpenTestSheet(shell, "재생목록 수정", () => updated = shell.EditSmartList(shell, Plan(orphan.Name), Plan(orphan.Name).Criteria));
                var pick = await OpenTestSheet(editor, "목록에 연결할 태그", () => Press(BatchButton(editor, "태그 다시 연결")));
                Children<ComboBox>(pick.Body).First().SelectedIndex = 2;
                Children<ListBox>(pick.Body).First().SelectedIndex = 0;
                Press(BatchButton(pick, "이 태그 연결"));
                await Until(() => !editor.HasPrompt && Children<TextBlock>(editor.Body).Any(t => t.Text.StartsWith("#극영화") && t.Text.Contains("FANZA")), "selected tag shown by editor");
                Press(BatchButton(editor, "목록 저장"));
                await Until(() => updated, "relinked unavailable old label");
                Check(Plan(orphan.Name).Criteria.TagSources?.Single() == "id:4114" && Plan(orphan.Name).Movies(db.Items).Single() == a,
                    "unmapped rule manually rebound to one source");
                string key = a.Key;
                shell.Browse("폴더");
                Directory.Move(old, target);
                var found = LinkRepair.Find(db.Items.ToArray(), target, new Progress<double>(), default).ToArray();
                var moves = db.FolderChanges(found);
                Check(found.Length == 3 && moves.Count == 2 && moves.Single(x => x.Old == old) is { Scan: true, Pinned: true, Count: 3, Lists.Length: 2 } &&
                    moves.Single(x => x.Old == sub).Lists.Single() == nested.Name, "only complete consistent parent and child moves are proposed");
                Check(db.FolderChanges(found.Where(x => x.Key != c.Key).ToArray()).Count == 0 &&
                    db.FolderChanges(found.Select(x => x.Key == c.Key ? x with { Confident = false } : x).ToArray()).Count == 0,
                    "partial and ambiguous moves cannot rewrite paths");
                Check(db.FolderChanges(found.Select(x => x.Key == c.Key ? x with { Target = x.Target! with { PathName = Path.Combine(extra, Path.GetFileName(c.FilePath)) } } : x).ToArray()).Count == 0,
                    "a split destination cannot rewrite a common folder");
                var checkOnly = pref.Snapshot();
                db.RepointFolders(found, moves.Where(m => m.Old == sub).ToArray())(checkOnly);
                Check(checkOnly.Folders.Contains(old) && checkOnly.PinnedFolders.Contains(old) &&
                    checkOnly.SmartLists.Single(x => x.Id == nested.Id).Criteria.Folder == Path.Combine(target, "호수"),
                    "only explicitly approved paths change");
                try
                {
                    db.RelinkMany(found, [moves[0] with { Count = 99 }]);
                    throw new Exception("stale preview accepted");
                }
                catch (InvalidDataException) { Check(a.FilePath.StartsWith(old) && pref.Folders.Contains(old), "stale preview rejected atomically"); }
                FolderMove[]? approved = null;
                var confirm = await OpenTestSheet(shell, "폴더와 영상 연결 복구", () => approved = shell.ConfirmLinkChanges(shell, found));
                Check(Children<CheckBox>(confirm.Body).Count(x => x.IsChecked == true) == 2 && Children<TextBlock>(confirm.Body).Any(t => t.Text.Contains(folder.Name)), "confirmation shows affected saved lists");
                GuidePaths(confirm.Body);
                Snap(confirm, "folder-confirm");
                Press(BatchButton(confirm, "연결 복구"));
                await Until(() => approved != null && !shell.HasPrompt, "folder approvals returned");
                Check(db.RelinkMany(found, approved) == 3 && pref.PinnedFolders.Single() == target && pref.Folders.Contains(target) &&
                    !pref.Folders.Contains(old) && Plan(folder.Name).Movies(db.Items).Count == 3 &&
                    Plan(nested.Name).Movies(db.Items).Count == 2 && Plan(direct.Name).Movies(db.Items).Single() == a &&
                    a.Rating == 5 && a.Scenes.Length == 2, "movie, ratings, bookmarks, folders and saved lists updated together");
                var fresh = DemoClip("새로 추가한 바다", target, 5);
                shell.AuditRescan();
                await Until(() => shell.importing == null && db.Items.Any(x => x.FilePath == fresh.FilePath), "F5 discovers a new sibling without adding a folder");
                Check(Plan(folder.Name).Movies(db.Items).Count == 4 && Plan(direct.Name).Movies(db.Items).Count == 2 &&
                    Plan(nested.Name).Movies(db.Items).Count == 2, "saved directory filters survive F5");
                var after = db.FindMovie(key)!;
                Check(Plan(genre.Name).Movies(db.Items).Single() == after && after.Scenes.Length == 2, "genre and bookmarks survive rescan");
                string archive = Path.Combine(outdir, "catalog.zip");
                Archive.Save(db, archive);
                using (var reopened = new Library())
                {
                    Check(reopened.Settings.PinnedFolders.Single() == target && reopened.Settings.Tags.Rules.Count > 0 &&
                        reopened.Settings.SmartLists.Find(x => x.Id == mixed.Id)?.Criteria.More == rules &&
                        reopened.Settings.SmartLists.Find(x => x.Id == genre.Id)?.Movies(reopened.Items).Single().Key == key,
                        "reopen restores identifiers, search rules and pinned folders");
                }
                int changed = db.RemoveTags([after], ["id:4114", TagCatalog.Manual("여행")]);
                Check(changed == 1 && !after.HasTag("극영화") && after.HiddenGenres.Contains("id:4114") &&
                    after.Online?.Genres.Length == 1 && after.HasTag("기차") && !after.Tags.Contains("여행"), "remove on selected movie preserves original genre");
                db.EmptyLibrary();
                Check(db.Settings.PinnedFolders.Count == 0 && db.Settings.Tags.Rules.Count == 0 && db.Settings.SmartLists.Count == 0 &&
                    File.Exists(after.FilePath), "clearing removes new organizational data only");
                db.Restore(Archive.Load(archive, db));
                Check(db.Settings.PinnedFolders.Single() == target && Plan(genre.Name).Movies(db.Items).Single().Key == key &&
                    Plan(mixed.Name).Criteria.More == rules && db.FindMovie(key)!.HasTag("여행"), "archive restores rules and source identities");
                await MeasureIndex(shell, db);
            }
            finally { shell.Close(); }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static async Task MeasureIndex(Shell shell, Library db)
    {
        shell.Browse("태그");
        var data = Enumerable.Range(0, 1500).Select(i => new Movie { Title = $"작품 {i:D4}", FilePath = Path.Combine(outdir, $"folder-{i:D4}", $"sample-{i:D4}.mp4"), Tags = [$"태그 {i:D4}"] });
        db.Import(data);
        foreach (string name in new[] { "태그", "폴더" })
        {
            var times = new List<long>();
            for (int i = 0; i < 3; i++)
            {
                var sw = Stopwatch.StartNew();
                shell.Browse(name);
                shell.UpdateLayout();
                times.Add(sw.ElapsedMilliseconds);
                await Task.Delay(120);
            }
            int rows = shell.Tiles.Children.Count;
            Log($"INDEX {name} entries={shell.categories.Count} rendered={rows} ms={string.Join(",", times)} median={times.Order().Skip(1).First()}");
            Check(shell.categories.Count >= 1500 && rows is > 0 and <= 120, "bounded visible cards for " + name);
            var first = shell.Tiles.Children[0];
            shell.AuditNextIndex();
            shell.UpdateLayout();
            Check(shell.Tiles.Children.Count == rows && shell.Tiles.Children[0] != first, "pagination for " + name);
        }
        var sample = Enumerable.Range(0, 10000).Select(n => new Movie { Title = $"산책 {n * 3217 % 10000:D4}", FilePath = Path.Combine(outdir, $"film-{n}.mp4"), Actors = ["김하늘"], Tags = ["여행", "테마" + n % 9], Rating = n % 6, Plays = n % 8 }).ToArray();
        var plans = Enumerable.Range(0, 32).Select(n => new SmartList(Guid.NewGuid().ToString("N"), "조건" + n, new Filter(Tag: "여행", Stars: n % 5, Min: n % 4, Sort: Order.Title))).ToArray();
        var durations = new List<long>();
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            var sw = Stopwatch.StartNew();
            count = plans.Sum(p => p.Movies(sample, false).Count);
            if (i != 0) durations.Add(sw.ElapsedMilliseconds);
        }
        Check(count == plans.Sum(p => p.Movies(sample).Count), "sorting skipped for counts only, same results");
        Log($"RULES 10000 x 32 ms={string.Join(",", durations)} median={durations.Order().Skip(1).First()}");
    }
}
#endif
