#if AUDIT
using System.Text.RegularExpressions;
namespace MoaPlay;

internal static class AuditStore
{
    public static async void Run(App app)
    {
        var folder = Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT");
        if (string.IsNullOrEmpty(folder))
        {
            app.Shutdown(4);
            return;
        }
        Paths.Init();
        void Log(string value) => File.AppendAllText(Path.Combine(folder, "live.log"), value + Environment.NewLine);
        try
        {
            var api = new Fanza();
            using var cancel = new CancellationTokenSource(210_000);
            string demo = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
            string videos = Directory.CreateDirectory(Path.Combine(folder, "media")).FullName;
            foreach (var name in new[] { "ADN-414-A", "ADN-414-B", "SONE-458", "IMG_20251216" })
                File.Copy(demo, Path.Combine(videos, name + ".mp4"), true);
            using (var store = new Library())
            {
                var scan = Scanner.Collect([videos], cancel.Token);
                store.Import(scan.Movies);
                var work = new CatalogTasks(store, api);
                int planned = work.Submit(store.Items, translate: true);
                if (planned != 2)
                    throw new Exception("incorrect product grouping");
                using var interrupt = cancel.Token.Register(work.Cancel);
                await work.Completion.WaitAsync(cancel.Token);
                Log(work.Summary);
                if (work.Updated != 3 || work.Failed > 0 || store.Items.Single(m => m.Name.StartsWith("IMG")).HasMatch)
                    throw new Exception("incorrect matching");
            }
            using (var reopened = new Library())
            {
                foreach (string input in new[] { "ADN-414", "SONE-458" })
                {
                    var n = ProductIds.Input(input)!;
                    var group = reopened.Items.Where(m => m.Name.StartsWith(input)).ToArray();
                    var record = group[0].Online!;
                    if (group.Any(m => m.Online?.ImageKey != record.ImageKey || m.Online.PlotKo != record.PlotKo || !m.UseJacket))
                        throw new Exception("incomplete data on library reload");
                    if (record.Genres.Length == 0 || group.Any(m => m.NeedsGenres || m.TagNames.Length == 0 || m.TagNames.Any(WorkInfo.Japanese)))
                        throw new Exception("missing or untranslated genre");
                    var first = record.Genres[0];
                    if (!new Filter(Tag: first.Original).Apply(reopened.Items).Contains(group[0]) ||
                       !new Filter(ExactTag: first.Korean).Apply(reopened.Items).Contains(group[0]))
                        throw new Exception("genre search");
                    Log($"#{input} genre count {record.Genres.Length}, translated labels {group[0].TagNames.Length}, original and Korean search OK");
                    var img = Artwork.Display(record.ImagePath, 720);
                    Log($"#{input} {record.ProductId}, title={record.TitleJa.Length}, description={record.PlotJa.Length}, cast={record.Cast.Length}, portraits={record.Cast.Count(c => File.Exists(c.Portrait))}, localized cast={record.Cast.Count(c => Regex.IsMatch(c.Display, @"[가-힣]"))}, image bytes={(record.HasImage ? new FileInfo(record.ImagePath).Length : 0)} / {img?.PixelWidth}x{img?.PixelHeight}");
                    if (!record.HasImage || img == null || !record.Cast.Any() || record.PlotJa.Length < 10 || record.TitleJa.Length < 1 || !ProductIds.Matches(n, record.ProductId))
                        throw new Exception("incomplete product");
                    Log($"#{record.ProductId} translated title length={record.TitleKo.Length}, translated description length={record.PlotKo.Length}");
                    if (record.NeedsTranslation || record.MissingPhotos || !record.Cast.Any(c => File.Exists(c.Portrait)))
                        throw new Exception("incomplete localization or portrait");
                    if (!new Filter(Actor: record.Cast[0].Original).Apply(reopened.Items).Contains(group[0]))
                        throw new Exception("name search");
                }
            }
            using (var people = new Library())
            {
                var actors = people.ActorsIndex.All.Where(p => p.Ids.Length > 0).ToArray();
                var ids = people.ActorsIndex.ActiveIds.Take(5).ToArray();
                if (actors.Length < 1 || ids.Length == 0 || actors.All(p => p.Films.Length < 2) || actors.Any(p => p.Facts?.Height is not { Length: > 0 } || !File.Exists(p.Picture)))
                    throw new Exception("incomplete official actor profile on product");
                var before = people.Items.Select(m => m.Online).ToArray();
                var result = await ProfileLoad.Run(people, api, ids, (_, _) => { }, cancel.Token);
                if (result.Stored != ids.Length || result.Error != "" || result.MissingPhotos > 0 || !people.Items.Select(m => m.Online).SequenceEqual(before))
                    throw new Exception("narrow actor profile refresh changed movie");
                foreach (string id in ids)
                {
                    var fresh = people.Book.Profiles[id].Credit;
                    var linked = people.ActorsIndex.Find("f:" + id)!;
                    if (fresh.Id != id || !File.Exists(fresh.Portrait) || fresh.Facts?.Height == "" || !linked.Names.Contains(fresh.Original) || linked.Films.Length != new Filter(PersonKey: linked.Key).Apply(people.Items).Count)
                        throw new Exception("profile exact lookup or person association");
                }
                Log($"Official profiles {result.Stored}: same IDs across split files, names, full image files, measurements and unchanged movie records OK");
            }
            using (var upgrade = new Library())
            {
                var split = upgrade.Items.Where(x => x.HasMatch).ToArray();
                var before = split.ToDictionary(m => m.Key, m => m.Online!);
                foreach (var m in split)
                    upgrade.ModifyInfo(m, x => x.Online = x.Online! with { Genres = [] });
                var repair = new CatalogTasks(upgrade, api);
                if (repair.Submit(upgrade.Items, genreOnly: true) != 2)
                    throw new Exception("wrong backfill plans");
                await repair.Completion.WaitAsync(cancel.Token);
                if (repair.Updated != 3 || split.Any(m => m.NeedsGenres || !m.Online!.Genres.SequenceEqual(before[m.Key].Genres) ||
                    m.Online.ImageKey != before[m.Key].ImageKey || m.Online.PlotKo != before[m.Key].PlotKo || m.Online.SavedUtc != before[m.Key].SavedUtc))
                    throw new Exception("genre-only backfill failed");
                Log("two distinct IDs in one narrow genre backfill, three files, unchanged artwork and synopsis OK");
            }
            var index = await api.Search(ProductIds.Input("ADN-414")!, cancel.Token);
            if (index?.Info.ProductId != "adn00414" || index.Value.Info.PlotJa.Length == 0)
                throw new Exception("secondary index");
            Log("direct + exact search, split files, persistence and local translation OK");
            Log("PASS");
            app.Shutdown(0);
        }
        catch (Exception ex) { Log(ex.ToString()); app.Shutdown(3); }
    }
}
#endif
