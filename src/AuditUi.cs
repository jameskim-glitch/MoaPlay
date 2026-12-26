#if AUDIT
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Globalization;
using System.Diagnostics;
using System.Text;
using static MoaPlay.Ui;
namespace MoaPlay;

public static partial class UiAudit
{
    static string baseline = "", outdir = "";
    public static void Configure(string[] args)
    {
        if (Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT") is not { } path)
            return;
        outdir = path;
        baseline = Path.GetFullPath(Path.Combine(outdir, "..", ".."));
        Paths.Root = Path.Combine(outdir, "profile");
        if (!File.Exists(Paths.Ffmpeg))
            Paths.Tools = Path.Combine(baseline, "deps");
        Directory.CreateDirectory(outdir);
    }
    static void Log(string msg) => File.AppendAllText(Path.Combine(outdir, "audit.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine);
    static void Check(bool val, string tag)
    {
        if (!val)
            throw new InvalidOperationException("FAIL " + tag);
        Log("OK " + tag);
    }
    static async Task Until(Func<bool> condition, string message, int ms = 10000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.ElapsedMilliseconds < ms)
            await Task.Delay(100);
        Check(condition(), message);
    }
    static void Snap(FrameworkElement view, string label)
    {
        view.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(view);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(outdir, label + ".png"));
        enc.Save(fs);
        Log("shot " + label + " " + bmp.PixelWidth + "x" + bmp.PixelHeight);
    }
    static void Hide(Window w, double width = 1310, double height = 820)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Left = -8400;
        w.Top = -8000;
        w.Width = width;
        w.Height = height;
        w.WindowState = WindowState.Normal;
    }
    static void MakeCover(string dest, int k)
    {
        static Color Col(string code) => (Color)ColorConverter.ConvertFromString(code);
        var scheme = new (string sky, string sky2, string water, string dark, string front)[]{
            ("#675C8E","#FFBC8D","#DD847E","#4C456D","#282844"),("#104B68","#A6DEC6","#3E959B","#24526A","#0D293F"),
            ("#6A8EB7","#F3EBDC","#7696AE","#5B788D","#2D455F"),("#16173A","#53386D","#674C86","#232049","#12132B"),
            ("#192B35","#AD9583","#817572","#4C4542","#1B2229"),("#7B4E57","#F6AA7C","#DE856F","#82454A","#422A38"),
            ("#285672","#88CEC9","#4F9AA5","#346472","#163342"),("#271B3A","#BE6596","#A44877","#5C2B58","#271B39")};
        var p = scheme[k % scheme.Length];
        var rng = new Random(k * 77 + 61);
        var drawing = new DrawingVisual();
        using (var d = drawing.RenderOpen())
        {
            d.DrawRectangle(new LinearGradientBrush(Col(p.sky), Col(p.sky2), 90), null, new Rect(0, 0, 800, 450));
            for (int i = 0; i < 125; i++)
                d.DrawEllipse(Paint("#A2FFFFFC"), null, new Point(rng.Next(800), rng.Next(200)), .78, .78);
            int x = rng.Next(130, 620);
            d.DrawEllipse(Paint("#F2FFF1CD"), null, new Point(x, rng.Next(115, 175)), 36 + k * 3, 36 + k * 3);
            for (int layer = 0; layer < 3; layer++)
            {
                var g = new StreamGeometry();
                using var c = g.Open();
                c.BeginFigure(new Point(0, 340), true, true);
                for (int i = 0; i <= 20; i++)
                {
                    var pt = new Point(i * 40, 190 + layer * 35 + Math.Sin(i * .45 + k * 2 + layer) * 43 + rng.Next(-26, 26));
                    c.LineTo(pt, true, false);
                }
                c.LineTo(new Point(800, 370), true, false);
                c.Close();
                d.PushOpacity(.36 + .31 * layer);
                d.DrawGeometry(Paint(p.dark), null, g);
                d.Pop();
            }
            d.DrawRectangle(new LinearGradientBrush(Col(p.water), Col(p.dark), 90), null, new Rect(0, 303, 800, 147));
            for (int i = 0; i < 400; i++)
            {
                double left = rng.Next(800), y = rng.Next(304, 450);
                d.DrawLine(new Pen(Paint(Math.Abs(x - left) < 60 ? "#6FFFF6D0" : "#29E9FFFF"), 1), new Point(left, y), new Point(left + rng.Next(2, 51), y));
            }
            d.DrawGeometry(Paint(p.front), null, Geometry.Parse($"M0,{rng.Next(280, 390)} L190,415 L520,450 H0Z M530,450 L800,{rng.Next(310, 400)} V450Z"));
            if (k % 2 == 1)
                for (int n = 0; n < 55; n++)
                {
                    double px = rng.Next(0, 172), y = 350 + Math.Sqrt(px) * 6;
                    d.DrawGeometry(Paint(p.front), null, Geometry.Parse($"M{px.ToString(CultureInfo.InvariantCulture)},{(int)y - rng.Next(22, 164)} l-20,139 h40 Z"));
                }
        }
        var bitmap = new RenderTargetBitmap(800, 450, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var enc = new JpegBitmapEncoder { QualityLevel = 94 };
        enc.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(dest);
        enc.Save(file);
    }
    static void CreateIcon()
    {
        var layers = new List<(int size, byte[] bytes)>();
        foreach (int size in new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 })
        {
            var icon = Box(Logo(size * .8), Bar, size * .235);
            icon.Measure(new Size(size, size));
            icon.Arrange(new Rect(0, 0, size, size));
            icon.UpdateLayout();
            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(icon);
            var codec = new PngBitmapEncoder();
            codec.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            codec.Save(ms);
            layers.Add((size, ms.ToArray()));
        }
        using var bw = new BinaryWriter(File.Create(Path.Combine(outdir, "MoaPlay.ico")));
        bw.Write((short)0);
        bw.Write((short)1);
        bw.Write((short)layers.Count);
        int offset = 6 + 16 * layers.Count;
        foreach (var (size, data) in layers)
        {
            bw.Write((byte)size);
            bw.Write((byte)size);
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((short)1);
            bw.Write((short)32);
            bw.Write(data.Length);
            bw.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in layers)
            bw.Write(data);
    }
    public static async void Run(App app)
    {
        if (string.IsNullOrEmpty(outdir))
        {
            app.Shutdown(2);
            return;
        }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        try
        {
            Log("start " + Paths.Tools);
            Paths.Init();
            CreateIcon();
            using var db = new Library();
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await Task.Delay(550);
            Snap(shell, "01-empty");
            var sample = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
            var source = File.Exists(sample) ? sample : Path.Combine(baseline, "qa", "media", "電車の旅 일어.mp4");
            string[] names = ["창가에 비친 여름", "파도가 머문 자리", "겨울 산책", "밤 기차의 창문", "고요한 오후", "붉은 노을 아래", "섬으로 가는 길", "새벽의 정원", "하루의 끝", "마지막 역", "낯선 거리의 풍경", "달빛 아래"];
            string[] people = ["윤서진", "한하늘", "박시우", "고은별", "이해솔", "윤서진, 이지안", "서수연", "오지훈"];
            var folder = Path.Combine(outdir, "시험 영상");
            Directory.CreateDirectory(folder);
            for (int i = 0; i < names.Length; i++)
            {
                var file = Path.Combine(folder, names[i] + ".mp4");
                File.Copy(source, file, true);
                MakeCover(Path.ChangeExtension(file, "jpg"), i);
                if (i % 3 == 1)
                    Subs.Export(Path.ChangeExtension(file, "ko.srt"), [new Cue(0, 9, "한글 테스트")], true);
                if (i == 1)
                    Subs.Export(Path.ChangeExtension(file, "ja.srt"), [new Cue(0, 9, "こんにちは。")], true);
            }
            File.WriteAllText(Path.Combine(folder, names[0] + ".nfo"), "<movie><title>창가에 비친 여름</title><actor><name>윤서진</name></actor><tag>예술</tag></movie>");
            shell.Add([folder]);
            await Until(() => shell.importing == null, "scan");
            Check(db.Items.Count == 12 && db.Items.Count(x => x.Captioned) == 4 && db.Items.Any(m => m.Tags.Contains("예술")), "sidecars, titles and count");
            var all = db.Items.OrderBy(v => Array.IndexOf(names, v.Name)).ToArray();
            Check(all[1].Tracks.Count == 2 && all[1].Subtitle.EndsWith(".ko.srt"), "multiple sidecars and language priority");
            for (int i = 0; i < all.Length; i++)
            {
                var v = all[i];
                v.Actors = people[i % 8].Split(", ");
                v.Tags = i % 2 == 0 ? ["여행", "하늘"] : ["다큐멘터리"];
                v.Plays = i % 3 == 0 ? 0 : i + 2;
                v.Rating = i % 4 == 0 ? 5 : i % 5;
                v.Favorite = i % 3 == 0;
                v.Added = DateTime.UtcNow.AddDays(-i);
                if (i % 3 == 1)
                    v.Resume = 4.2;
                db.Save(v);
            }
            shell.Refresh();
            await Task.Delay(3750);
            Snap(shell, "02-library");
            for (int i = 0; i < 6; i++)
            {
                all[i].Code = $"MOA-{i + 17:000}";
                all[i].CodeFixed = true;
                if (i < 4)
                    all[i].Online = new WorkInfo { ProductId = $"moa{i + 17:00000}", SourceCode = all[i].Code, TitleJa = all[i].Name };
            }
            var bulk = shell.BuildStorePanel(4);
            HideSheet(bulk);
            bulk.Show();
            await Task.Delay(300);
            Snap(bulk, "09-bulk");
            bulk.Close();
            for (int i = 0; i < 6; i++)
            {
                all[i].Code = "";
                all[i].CodeFixed = false;
                all[i].Online = null;
            }
            Check(shell.Tiles.Children[3].TranslatePoint(new Point(0, 0), shell.Tiles).Y < 5, "aligned four column tiles");
            Check(db.AddNames(all.Skip(3).Take(5), ["추가 출연자"], ["공통"]) == 5, "multi edit");
            Check(db.AddNames(all.Skip(3).Take(5), ["추가 출연자"], ["공통"]) == 0 && new Filter(Actor: "추가 출연자", Tag: "공통").Apply(db.Items).Count == 5, "no duplicate metadata");
            shell.ToggleFilter();
            shell.ActorBox.Text = "윤서진";
            shell.TagBox.Text = "여행";
            shell.MinBox.Text = "0";
            shell.MaxBox.Text = "0";
            shell.RatingBox.SelectedIndex = 4;
            await Task.Delay(450);
            Check(shell.VisibleItems.Count == 1, "actor+tag+plays+stars");
            Snap(shell, "03-filter");
            shell.ToggleFilter();
            shell.ClearFilters();
            shell.ChooseIndex("배우", "윤서진");
            Check(shell.VisibleItems.Count == 3, "actor directory");
            shell.Navigate(Section.All);
            shell.ChangeMode(true);
            await Task.Delay(350);
            Snap(shell, "04-list");
            shell.ChangeMode(false);
            shell.Width = 984;
            shell.Height = 642;
            await Task.Delay(480);
            Snap(shell, "05-narrow");
            var item = all[0];
            shell.SetRating(item, 4);
            shell.Add([folder], true);
            await Until(() => shell.importing == null, "rescan");
            item = db.Items.First(v => v.Key == item.Key);
            Check(db.Items.Count == 12 && item.Rating == 4 && item.Plays == 0 && item.Actors[0] == "윤서진", "rescan preserves edits and no preview count");
            await HistoryTests(shell, all.Select(m => m.Key).ToArray(), folder);
            item = db.FindMovie(item.Key)!;
            if (Environment.GetEnvironmentVariable("MOAPLAY_SHORT") == "1")
            {
                shell.Close();
                app.Shutdown(0);
                return;
            }
            var viewer = new Viewer(shell, item, true) { TestQuiet = true };
            Hide(viewer);
            viewer.Show();
            await Until(() => viewer.engine?.Loaded == true && viewer.engine.Duration > 9, "visible video loaded", 15000);
            await Task.Delay(700);
            Snap(viewer, "06-viewer");
            var p = viewer.engine!;
            Check(p.Paused, "caption panel pauses");
            var screenfile = Path.Combine(outdir, "mpv.jpg");
            Check(p.Command("screenshot-to-file", screenfile, "video") && File.Exists(screenfile), "real decoded frame");
            p.Paused = false;
            await Until(() => item.Plays == 1, "actual play increments after threshold", 12000);
            p.Paused = true;
            double resume = p.Time;
            await Task.Delay(400);
            Check(item.Plays == 1 && resume >= 3, "pause counted once");
            viewer.Go(1.3);
            await Task.Delay(300);
            viewer.AddLine();
            viewer.words.Text = "일본어 원문과 대조할 수 있는 한글 자막";
            viewer.fromBox.Text = "00:00:01.000";
            viewer.toBox.Text = "4.5";
            viewer.SaveEditor();
            await Task.Delay(650);
            Check(File.Exists(item.Subtitle) && Subs.Read(item.Subtitle).Count == 1, "edit and save");
            Log("SID " + p.Get("sid") + " text=" + p.Get("sub-text"));
            Check(p.Get("sub-text").Contains("한글"), "mpv Korean captions");
            var backupPath = Path.Combine(outdir, "export.zip");
            Check(p.Set("speed", "2.5") && p.Number("speed") == 2.5, "2.5x speed");
            Archive.Save(db, backupPath);
            Check(Archive.Load(backupPath).Movies.Count == db.Items.Count, "archive snapshot");
            await shell.Jobs.Start(item, new SpeechJob(source, "ja", false), true);
            await Task.Delay(650);
            Log("Job title: " + item.Tracks.Last().Label);
            Check(item.Tracks.Count >= 3 && item.Tracks.Last().Label.StartsWith("한국어"), "auto subtitles+translation");
            var ko = Subs.Read(item.Subtitle);
            foreach (var sub in ko)
                Log(sub.Range + " " + sub.Text);
            Check(ko.Count >= 3 && ko.Any(s => s.Text.Contains("역")), "Korean output verified");
            var station = ko.First(c => c.Text.Contains("역"));
            viewer.Go((station.Start + station.End) * .5);
            await Task.Delay(470);
            Check(p.Get("sub-text").Contains("역"), "rendered translated Korean in mpv");
            Check(p.Command("screenshot-to-file", Path.Combine(outdir, "translated.png"), "subtitles"), "Korean frame");
            viewer.SetEditor(ko.IndexOf(station));
            Snap(viewer, "07-translated");
            viewer.Width = 960;
            viewer.Height = 630;
            await Task.Delay(440);
            Snap(viewer, "08-narrow");
            viewer.Close();
            shell.Close();
            using var reopened = new Library();
            var stored = reopened.Items.First(x => x.Key == item.Key);
            Check(stored.Rating == 4 && stored.Plays == 1 && stored.Tracks.Count >= 3, "saved state on reopen");
            var restored = Archive.Load(backupPath, true);
            db.Restore(restored);
            Check(db.Items.Count == 12 && db.Items.Any(x => x.Key == item.Key && File.Exists(x.Subtitle)), "standalone backup restore");
            Log("PASS");
            app.Shutdown(0);
        }
        catch (Exception e) { Log("FAILED " + e); app.Shutdown(1); }
    }
}
#endif

