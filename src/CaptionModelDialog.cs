using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class CaptionModelDialog
{
    readonly Sheet window;
#if AUDIT
    internal Sheet View => window;
#endif
    readonly Library? db;
    readonly Button builtIn, external;
    readonly List<(TranslationMode Mode, Button Choose, Button Clear, TextBlock State, TextBlock Path)> links = [];
    readonly List<(CaptionModel Model, Button Action, TextBlock State)> rows = [];
    readonly Button cancel, close, archive;
    readonly TextBlock activity;
    readonly ProgressBar meter;
    readonly ModelDownload downloader;
    CancellationTokenSource? active;
    bool closing;

    internal static void Show(Window owner, bool linked = false) => new CaptionModelDialog(owner, new(), linked).window.ShowForm();

    internal static Library? Database(Window? owner)
    {
        while (owner != null)
        {
            if (owner is Shell shell) return shell.Db;
            if (owner is Viewer viewer) return viewer.Db;
            owner = owner.Owner;
        }
        return null;
    }

    internal CaptionModelDialog(Window owner, ModelDownload downloader, bool linked = false)
    {
        this.downloader = downloader;
        db = Database(owner);
        window = new Sheet(owner, "자막 모델 관리", 580);
        var sections = window.Body.Put(GridOf("* *").Space(0, 0, 0, 16));
        builtIn = sections.Put(Btn("앱에서 받기", null, "chip").Space(0, 0, 4));
        external = sections.Put(Btn("외부 모델 연결", null, "chip").Space(4), 1);
        var internalPage = window.Body.Put(Col());
        var externalPage = window.Body.Put(Col());
        void Switch(bool showLinks)
        {
            internalPage.ShowIf(!showLinks);
            externalPage.ShowIf(showLinks);
            builtIn.Background = Paint(showLinks ? Card : Deep);
            builtIn.Foreground = Paint(showLinks ? Soft : Green);
            external.Background = Paint(!showLinks ? Card : Deep);
            external.Foreground = Paint(!showLinks ? Soft : Green);
            window.Warn("");
        }
        builtIn.Click += (_, _) => Switch(false);
        external.Click += (_, _) => Switch(true);
        Switch(linked);
        internalPage.Put(Txt("사용할 모델만 선택해 받으세요", 17, White, true));
        internalPage.Put(Txt("기본 음성 인식용 Whisper turbo는 앱에 포함되어 있습니다.",
            13, Soft, false, true).Space(0, 7, 0, 5)).LineHeight = 21;
        foreach (var model in new[] { CaptionModels.Tri, CaptionModels.Large, CaptionModels.Hy })
        {
            var row = GridOf("* a");
            var info = row.Put(Col().Space(0, 0, 9));
            info.Put(Txt(model.Name, 15, White, true));
            info.Put(Txt(model.Description, 13, Soft, false, true).Space(0, 5));
            var state = info.Put(Txt("", 13, Dim, false, true).Space(0, 6));
            var action = row.Put(Btn("받기", async () => await Run(model), "active", 84, 35), 1);
            rows.Add((model, action, state));
            internalPage.Put(Box(row, Card, 11, Line, 15).Space(0, 10));
        }
        archive = internalPage.Put(Btn("GitHub 공개본에서 Tri 받기", async () => await Run(CaptionModels.Tri, true),
            "chip", null, 34).Space(0, 12)).Hint("모아플레이 1.13.0의 동일한 모델을 검증해서 설치합니다.");
        internalPage.Put(Txt("‘받기’는 Hugging Face를 사용합니다. Tri는 GitHub에서도 받을 수 있습니다.",
            13, Soft, false, true).Space(0, 13)).LineHeight = 20;
        externalPage.Put(Txt("직접 받은 GGUF 파일을 연결하세요", 17, White, true));
        externalPage.Put(Txt("두 모델은 앱에 포함되지 않습니다. 파일을 옮긴 뒤에는 새 위치를 다시 선택하세요.",
            13, Soft, false, true).Space(0, 7)).LineHeight = 20;
        MakeLink(externalPage, TranslationMode.Anis);
        MakeLink(externalPage, TranslationMode.Hy7);
        externalPage.Put(Txt("이 PC에 경로만 저장합니다. 연결을 해제해도 원본 모델 파일은 그대로 남습니다.",
            13, Soft, false, true).Space(0, 13)).LineHeight = 20;
        meter = window.Body.Put(new ProgressBar { Minimum = 0, Maximum = 1, Height = 5,
            Foreground = Paint(Green), Background = Paint(Line), BorderThickness = new(0) }.Space(0, 18));
        activity = window.Body.Put(Txt("", 13, Green, true, true).Space(0, 10));
        cancel = window.Option("중지", () => active?.Cancel());
        close = window.Option("닫기");
        window.Closing += (_, e) =>
        {
            if (active == null) return;
            closing = e.Cancel = true;
            active.Cancel();
        };
        Refresh();
    }

    void MakeLink(StackPanel page, TranslationMode mode)
    {
        string name = CaptionModels.Name(mode);
        var info = Col();
        var head = info.Put(GridOf("* a"));
        head.Put(Txt(name + (mode == TranslationMode.Anis ? "    ·    일 → 한" : "    ·    일·영·중 → 한"), 15, White, true));
        var state = head.Put(Txt("", 13, Green, true), 1);
        info.Put(Txt(CaptionLink.Instructions(mode), 13, Soft, false, true).Space(0, 6)).LineHeight = 20;
        var path = info.Put(Txt("", 12.5, Dim).Space(0, 7));
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        var buttons = info.Put(GridOf("a a * a").Space(0, 12));
        buttons.Put(Btn("공식 다운로드 안내 ↗", () =>
        {
            try { Process.Start(new ProcessStartInfo(CaptionLink.Guide(mode)) { UseShellExecute = true }); }
            catch { window.Warn("브라우저에서 " + CaptionLink.Guide(mode) + " 주소를 열어 주세요."); }
        }, "", null, 33).Hint(CaptionLink.Guide(mode)));
        var choose = buttons.Put(Btn("파일 연결", async () =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = name + (mode == TranslationMode.Anis ? " · 한 파일 또는 00001 파일 선택" : " · GGUF 선택"),
                Filter = "GGUF 모델 파일|*.gguf", CheckFileExists = true, Multiselect = false, RestoreDirectory = true
            };
            if (picker.ShowDialog(window) == true) await Connect(mode, picker.FileName);
        }, "active", null, 33).Space(8), 1);
        var clear = buttons.Put(Btn("연결 해제", () =>
        {
            try
            {
                db?.SetLinkedModel(mode, null);
                window.Warn("");
                activity.Text = name + " 연결을 해제했습니다. 파일은 원래 위치에 있습니다.";
                Refresh();
            }
            catch { window.Warn("연결 정보를 변경하지 못했습니다. 잠시 후 다시 시도하세요."); }
        }, "ghost", null, 33), 3);
        links.Add((mode, choose, clear, state, path));
        page.Put(Box(info, Card, 11, Line, 15).Space(0, 11));
    }

    internal async Task Connect(TranslationMode mode, string path)
    {
        if (active != null || db == null) return;
        using var op = new CancellationTokenSource();
        active = op;
        window.Warn("");
        meter.Value = 0;
        meter.IsIndeterminate = false;
        string name = CaptionModels.Name(mode);
        activity.Text = name + " 파일 확인 중";
        Refresh();
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (active != op || op.IsCancellationRequested) return;
                meter.Value = value;
                activity.Text = $"{name} 파일 확인 중   ·   {value:P0}";
            });
            var link = await Task.Run(() => CaptionLink.Verify(mode, path, progress, op.Token), op.Token);
            op.Token.ThrowIfCancellationRequested();
            db.SetLinkedModel(mode, link);
            activity.Text = name + " 연결 완료   ·   자동 자막과 번역 비교에서 선택하세요.";
        }
        catch (OperationCanceledException) { activity.Text = "파일 확인을 중지했습니다."; }
        catch (Exception ex)
        {
            activity.Text = "";
            window.Warn(ex is InvalidDataException ? ex.Message : "모델 파일을 읽거나 경로를 저장할 수 없습니다. 위치와 읽기 권한을 확인하세요.");
        }
        finally
        {
            active = null;
            Refresh();
            if (closing) window.Close();
        }
    }

    void Refresh()
    {
        foreach (var (model, action, state) in rows)
        {
            bool ready = model.Installed, exists = File.Exists(model.Local);
            state.Text = $"{model.DisplaySize}   ·   " + (ready ? "설치됨" : exists ? "기존 파일의 크기가 다릅니다" : "설치 안 됨");
            state.Foreground = Paint(ready ? Green : exists ? Amber : Dim);
            action.Content = exists ? "검증" : "받기";
            action.Hint(model.Name + " " + action.Content);
            action.IsEnabled = active == null;
        }
        archive.ShowIf(!File.Exists(CaptionModels.Tri.Local));
        archive.IsEnabled = builtIn.IsEnabled = external.IsEnabled = active == null;
        foreach (var (mode, choose, clear, state, path) in links)
        {
            var link = db?.LinkedModel(mode);
            bool valid = link?.Available(mode) == true;
            state.Text = valid ? "연결됨   ·   " + link!.Variant : link == null ? "연결 안 됨" : "다시 연결 필요";
            state.Foreground = Paint(valid ? Green : link == null ? Dim : Amber);
            path.ShowIf(link != null);
            path.Text = Path.GetFileName(link?.FileName) ?? "";
            path.ToolTip = link?.FileName;
            choose.Content = link == null ? "파일 연결" : "파일 변경";
            choose.Hint(CaptionModels.Name(mode) + " " + choose.Content);
            clear.ShowIf(link != null);
            choose.IsEnabled = clear.IsEnabled = db != null && active == null;
        }
        meter.ShowIf(active != null);
        cancel.ShowIf(active != null);
        close.ShowIf(active == null);
        activity.ShowIf(activity.Text.Length > 0);
    }

    async Task Run(CaptionModel model, bool shared = false)
    {
        if (active != null) return;
        bool verify = File.Exists(model.Local);
        using var op = new CancellationTokenSource();
        active = op;
        window.Warn("");
        meter.Value = 0;
        meter.IsIndeterminate = true;
        activity.Text = model.Name + (verify ? " 검증 중" : " 다운로드 준비 중");
        Refresh();
        try
        {
            if (verify)
                await ModelDownload.Verify(model, Paths.Tools, op.Token);
            else
            {
                var progress = new Progress<long>(n =>
                {
                    if (active != op || op.IsCancellationRequested) return;
                    meter.IsIndeterminate = false;
                    meter.Value = (double)n / model.Size;
                    activity.Text = $"{model.Name}   ·   {n / 1e9:0.00} / {model.DisplaySize}   ·   {meter.Value:P0}";
                });
                if (shared) await new UpdateFeed().SharedTri(Paths.Tools, progress, op.Token);
                else await downloader.Fetch(model, Paths.Tools, progress, op.Token);
            }
            activity.Text = model.Name + (verify ? " 파일이 배포본과 일치합니다." : " 설치 완료   ·   자동 자막에서 선택할 수 있습니다.");
        }
        catch (Exception ex)
        {
            activity.Text = "";
            if (op.IsCancellationRequested) activity.Text = verify ? "검증을 중지했습니다." : "다운로드를 중지했습니다.";
            else window.Warn(ex switch
            {
                InvalidDataException data => data.Message,
                OperationCanceledException or HttpRequestException or HttpIOException or EndOfStreamException =>
                    "모델을 받지 못했습니다. 인터넷 연결을 확인하고 다시 시도하세요.",
                UnauthorizedAccessException => "앱 폴더에 쓸 권한이 없습니다. 쓰기 가능한 폴더에서 실행해 주세요.",
                _ => "파일의 위치와 사용 가능한 디스크 공간을 확인해 주세요."
            });
        }
        finally
        {
            active = null;
            Refresh();
            if (closing) window.Close();
        }
    }
}
