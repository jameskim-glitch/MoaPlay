#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void QueueRun(App app)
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
            Movie[] films = new[] {"첫 번째 승강장", "창가에 앉아서", "기차와 바다", "여름 이야기", "다시 만난 풍경", "오늘의 산책" }
                .Select((name, i) => DemoClip(name, outdir, i + 1)).ToArray();
            db.Import(films);
            var entries = films.Select(m => new ShelfItem(m.Key)).ToArray();
            var order = new ListPlayback("기차 여행", entries, 2);
            Check(!db.RememberQueue && !db.StoreQueue(order, 3, true), "private by default");
            for (int i = 0; i < 100; i++)
            {
                var mixed = order.ToggleMix();
                var restored = mixed.ToggleMix();
                var later = (mixed with { Index = 3 }).ToggleMix();
                if (mixed.Index != 2 || !mixed.Entries.Take(3).SequenceEqual(entries.Take(3)) ||
                    !restored.Entries.SequenceEqual(entries) || restored.Shuffle || !later.Entries.Take(4).SequenceEqual(mixed.Entries.Take(4)) ||
                    later.Entries.Skip(4).Any(x => mixed.Entries.Take(4).Contains(x))) throw new Exception("reshuffled history");
            }
            Check(true, "100 shuffles respect history, previous and unshuffle after advancing");
            var move = order.Edit(5, 3);
            Check(move.Entries[3] == entries[5] && move.Edit(3, 1) == move && move.Edit(2, -1) == move, "drag upcoming only and protect current");
            var next = order.ToggleMix().NextUp([entries[5], entries[3]]).Edit(0, -1).ToggleMix();
            Check(next.Index == 1 && next.Current == order.Current && next.Entries[2] == entries[5] && next.Entries.Length == 5,
                "insert and exclude survive unshuffle");
            Check(new SceneSlice(0, 7200).Split() is { Length: 20 } slices && slices[1].From == 360 && slices[^1].Until == 7200 &&
                slices[2].Split().All(x => x.From >= 720 && x.Until <= 1080), "two hours and zoom boundaries");
            Check(new SceneSlice(1, 1.01).Split().Length == 1 && new SceneSlice(0, 12).Split([new(3, null, "A"), new(3, null, "B"), new(12, null, "C")]).Length == 2,
                "very short range, duplicate chapters and duration boundary");

            db.SetQueueChoice(true);
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await Until(() => shell.VisibleItems.Count == films.Length, "queue library ready");
            try
            {
                shell.StartOrder("기차 여행", entries, 2);
                await Until(() => shell.PlayerWindow?.engine?.Loaded == true, "open item 3");
                var p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                SendSeekKey(p, Key.Q);
                await Until(() => p.QueueOpen && Children<ListBox>(p.queueDrawer).Single().Items.Count == 6, "open drawer from keyboard");
                Press(BatchButton(p, "순서 섞기"));
                Check(FindSceneButton(p, "이전 영상").IsEnabled && p.PlayingList?.Index == 2, "previous remains available in shuffle");
                Press(BatchButton(p, "섞기 해제"));
                Check(p.PlayingList!.Entries.SequenceEqual(entries), "order restored by button");
                var list = Children<ListBox>(p.queueDrawer).Single();
                list.SelectedIndex = 5;
                Press(BatchButton(p.queueDrawer, "바로 다음"));
                Check(p.PlayingList.Entries[3] == entries[5], "queue selection is next");
                var save = await OpenTestSheet(p, "현재 순서 저장", () => Press(BatchButton(p.queueDrawer, "컬렉션으로 저장")));
                Children<TextBox>(save).Single().Text = "다시 볼 기차 여행";
                Press(BatchButton(save, "저장"));
                await Until(() => pref.Shelves.Count == 1, "save visible order to shelf");
                Check(pref.Shelves[0].Items.SequenceEqual(p.PlayingList.Entries), "shelf in visible order");
                var picker = await OpenTestSheet(p, "영상 선택", () => Press(BatchButton(p.queueDrawer, "다음 영상 추가")));
                var options = Children<ListBox>(picker).Single();
                options.SelectedItem = options.Items.OfType<ShelfRow>().Single(r => r.Entry == entries[5]);
                Press(BatchButton(picker, "바로 다음에 추가"));
                await Until(() => !picker.IsVisible && p.PlayingList!.Entries[3] == entries[5], "add video directly in drawer");
                Check(p.PlayingList!.Entries.Length == 6 && p.PlayingList!.Index == 2, "existing upcoming video inserted only once");
                p.Go(3);
                await Until(() => p.engine.Time > 2.9, "cursor at 3");
                Snap(p, "queue");
                p.Close();
                using (var reopened = new Library())
                    Check(reopened.ReadQueue() is { Order.Index: 2, Position: > 2.8 and < 3.3 } s && s.Order.Entries[3] == entries[5],
                        "reopen from disk with exact order and position");
                var dialog = await OpenTestSheet(shell, "지난 재생 대기열", () => Press(BatchButton(shell, "대기열 이어보기")));
                Press(BatchButton(dialog, "이어보기"));
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, PlayingList.Index: 2 }, "restore button opens player");
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                Check(p.StartAt is > 2.8 and < 3.3, "resume current playing entry");
                var board = await OpenTestSheet(p, "장면 한눈에 보기", () => SendSeekKey(p, Key.T));
                await Until(() => Children<SceneFrame>(board).Count(t => t.Picture.Source != null) == 20, "twenty real decoded frames", 30000);
                Snap(board, "overview");
                var tile = Children<Button>(board).First(b => b.ToolTip is string s && s.Contains("부터 재생"));
                tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseUpEvent });
                Check(p.Movie.Scenes.Length == 1 && p.Movie.Scenes[0].Start == 0, "save bookmark on overview by right click");
                Press(FindSceneButton(board, "이 구간을 더 자세히"));
                await Until(() => Children<SceneFrame>(board).Count() < 20, "zoom to a subsecond interval");
                Press(FindSceneButton(board, "이전 범위"));
                await Until(() => Children<SceneFrame>(board).Count() == 20, "back to full range");
                Press(Children<Button>(board).Where(b => b.ToolTip is string s && s.Contains("부터 재생")).ElementAt(10));
                await Until(() => !p.engine.Paused && p.engine.Time >= p.Movie.Duration * .49, "click frame to play from half");
                p.engine.Paused = true;
                p.Close();
                db.ChangeHistory([films[2]], WatchChange.Clear);
                Check(db.ReadQueue() == null && !db.HasQueue, "clear history removes related session");
                var mark = new SceneMark(1, 7, "바다");
                db.StoreScenes(films[0], [mark]);
                shell.StartOrder("저녁 여행", [ShelfItem.From(films[0], mark)]);
                await Until(() => shell.PlayerWindow?.engine?.Loaded == true, "start scene for restore");
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                p.Go(3.5);
                await Until(() => p.engine.Time > 3.4, "scene checkpoint");
                p.Close();
                Check(db.ReadQueue() is { Order.Scenes: true, Position: > 3.4 and < 3.7 } && films[0].Resume == 0, "scene session never writes film history");
                films[4].Plays = 5;
                db.Save(films[4]);
                db.ChangeHistory([films[4]], WatchChange.Clear);
                Check(db.ReadQueue()?.Order.Current.Key == films[0].Key, "clearing unrelated history leaves queue available");
                db.SetQueueChoice(false);
                Check(!db.HasQueue && db.Local<ListPlayback>("queue") == null && db.Local<QueueCursor>("queue-cursor") == null, "opt-out deletes checkpoints");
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
