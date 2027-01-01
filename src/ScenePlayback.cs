using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Viewer
{
    internal double? loopStart, loopEnd;
    internal SceneMark[] chapters = [];
    internal SceneMark[] embedded = [], generated = [];
    internal readonly Button sceneButton = Btn(null!, null, "ghost", null, 34);
    internal readonly Button loopButton = Btn("A–B", null, "ghost", 46, 32);
    internal readonly Grid loopPanel = GridOf("* a a");
    readonly TextBlock loopLabel = Txt("", 12.5, Green, true);
    readonly Button saveLoop = Btn("구간 저장", null, "active", null, 28);
    internal readonly TextBlock hoverScene = Txt("", 12.5, Amber, true);
    readonly MarkerStrip markers = new() { IsHitTestVisible = false, ClipToBounds = true };
    bool fineTime;
    bool? wideScene;
    bool? slimCaption;
    bool showScenesOnOpen;
    internal double Here => Math.Clamp(pendingSeek ?? engine?.Time ?? 0, 0, Math.Max(Movie.Duration, 0));
    internal bool Looping => loopStart != null && loopEnd != null;

    void BuildSceneTools(Grid tray)
    {
        tray.Put(markers);
        timeline.SizeChanged += (_, _) => PaintMarks();
        timeline.PreviewMouseRightButtonUp += TimelineOptions;
        loopButton.Padding = new(5, 2, 5, 3);
        loopButton.FontSize = 13;
        loopButton.Click += (_, _) => CycleLoop();
        sceneButton.Click += (_, _) => OpenScenes();
        saveLoop.Click += (_, _) => SaveLoop();
        saveLoop.Padding = new(9, 3, 9, 3);
        saveLoop.FontSize = 12.5;
        loopPanel.Margin = new(2, 3, 0, 8);
        loopPanel.Put(loopLabel.Space(0, 0, 6));
        loopPanel.Put(saveLoop, 1);
        var clear = loopPanel.Put(ActionBtn("x", "해제", () => ClearLoop(), "ghost", 28).Space(5), 2);
        clear.Padding = new(6, 2, 6, 2);
        clear.Hint("구간 반복 해제   Shift+R");
        tray.Put(loopPanel, 0, 2);
        RefreshScenes();
    }
    void SizeSceneTools(double width)
    {
        bool wide = width >= 780;
        if (wideScene != wide)
        {
            wideScene = wide;
            DrawSceneButton();
        }
        bool slim = width < 610;
        if (slimCaption != slim)
        {
            slimCaption = slim;
            editSubs.Content = slim ? Ui.Icon("spark", 17, Green) : Row(Ui.Icon("spark", 17, Green).Space(0, 0, 7), Txt("자막", 14, Green, true));
            editSubs.Padding = slim ? new(7, 4, 7, 4) : new(10, 5, 10, 5);
            position.FontSize = slim ? 12.5 : 13.5;
        }
    }
    void DrawSceneButton()
    {
        int count = Movie.Scenes.Length;
        string ink = count > 0 ? Amber : Soft;
        var glyph = Ui.Icon("bookmark", 17, ink, count > 0);
        sceneButton.Content = wideScene == true ? Row(glyph.Space(0, 0, 6), Txt("북마크" + (count == 0 ? "" : $" {count}"), 13, ink, true)) : glyph;
        sceneButton.Padding = wideScene == true ? new(8, 4, 8, 4) : new(7, 3, 7, 3);
        sceneButton.Hint($"북마크 {count}개 · 챕터 {chapters.Length}개   Ctrl+B\n현재 위치에 바로 추가   B\n구간 반복과 프레임 이동은 재생바 오른쪽 클릭");
    }
    void ReadChapters()
    {
        if (engine?.Loaded != true)
            return;
        int count = (int)Math.Clamp(engine.Number("chapter-list/count"), 0, 10000);
        var rows = new List<SceneMark>(count);
        for (int i = 0; i < count; i++)
        {
            double t = engine.Number($"chapter-list/{i}/time");
            string label = SceneMark.Label(engine.Get($"chapter-list/{i}/title"));
            if (t < 0 || t >= 3600000)
                continue;
            rows.Add(new(t, null, label.Length == 0 ? $"챕터 {i + 1}" : label));
        }
        embedded = rows.OrderBy(x => x.Start).ToArray();
        if (PartsMap != null) Trail.Headers[Movie.Key] = embedded;
        MergeChapters();
    }
    internal void MergeChapters()
    {
        generated = (Movie.AutoChapters ?? []).Where(t => (Movie.Duration <= 0 || t < Movie.Duration) &&
            !embedded.Any(c => Math.Abs(c.Start - t) < .75)).Select((t, i) => new SceneMark(t, null, $"자동 챕터 {i + 1:00}")).ToArray();
        chapters = embedded.Concat(generated).OrderBy(x => x.Start).ToArray();
        RefreshScenes();
    }
    void PaintMarks()
    {
        var track = timeline.Template?.FindName("PART_Track", timeline) as Track;
        markers.Draw(BarMarks, BarChapters, timeline.Maximum, track?.Thumb?.ActualWidth ?? 13,
            loopStart + SpanOffset, loopEnd + SpanOffset, timeline.Minimum, divisions);
    }
    void RefreshScenes()
    {
        MergePartMarks();
        DrawSceneButton();
        PaintMarks();
        bool active = loopStart.HasValue;
        loopPanel.ShowIf(active);
        saveLoop.ShowIf(Looping);
        loopButton.Content = Looping ? "반복" : active ? "A →" : "A–B";
        loopButton.Background = Paint(active ? Deep : "Transparent");
        loopButton.Foreground = Paint(active ? Green : Soft);
        loopButton.Hint((Looping ? "반복 해제" : active ? "여기까지 반복" : "여기서 반복 시작") + "   R");
        if (loopStart is double start)
        {
            loopLabel.Text = "A  " + SceneMark.SceneTime(start) + (loopEnd is double end
                ? "    →    B  " + SceneMark.SceneTime(end) + "    ·    구간 반복"
                : "    ·    끝에서 R을 한 번 더 누르세요");
            loopLabel.ToolTip = loopLabel.Text;
        }
    }
    internal string HoverName(double time)
    {
        static int FloorIndex(SceneMark[] items, double t)
        {
            int l = 0, h = items.Length;
            while (l < h)
            {
                int mid = l + (h - l) / 2;
                if (items[mid].Start <= t)
                    l = mid + 1;
                else
                    h = mid;
            }
            return l - 1;
        }
        var marks = BarMarks;
        var labels = BarChapters;
        int p = FloorIndex(marks, time);
        double tolerance = Math.Max(.04, (timeline.Maximum - timeline.Minimum) * 5 / Math.Max(1, timeline.ActualWidth - 13));
        if (p + 1 < marks.Length && (p < 0 || marks[p + 1].Start - time < time - marks[p].Start))
            p++;
        if (p >= 0 && Math.Abs(marks[p].Start - time) <= tolerance)
            return "북마크  ·  " + marks[p].Name;
        p = FloorIndex(labels, time + .001);
        if (p >= 0 && PartsMap != null && labels[p].Start < Locate(time).Offset) return "";
        return p < 0 ? "" : "챕터  ·  " + labels[p].Name;
    }
    internal void ClearLoop(bool notify = true)
    {
        if (!loopStart.HasValue)
            return;
        if (engine?.Loaded == true && loopEnd.HasValue)
        {
            engine.Set("ab-loop-b", "no");
            engine.Set("ab-loop-a", "no");
        }
        loopStart = loopEnd = null;
        RefreshScenes();
        if (notify)
            Tell("구간 반복 해제");
    }
    internal void BeginLoop(double at)
    {
        if (!CanScrub())
            return;
        ClearLoop(false);
        if (at < 0 || !double.IsFinite(at) || Movie.Duration - at < .25)
        {
            Tell("영상 끝에서 0.25초 이상 앞을 선택하세요.");
            return;
        }
        loopStart = Math.Round(at, 3);
        ResetNotice();
        RefreshScenes();
        ShowControls();
    }
    internal bool PlayLoop(double startAt, double endAt, bool playNow = false)
    {
        if (!CanScrub())
            return false;
        double a = Math.Round(startAt, 3), b = Math.Round(endAt, 3);
        if (!double.IsFinite(a) || !double.IsFinite(b) || a < 0 || b > Movie.Duration + .001 || b - a < .249999)
        {
            Tell("영상 안에서 A보다 0.25초 이상 뒤를 선택하세요.");
            return false;
        }
        var player = engine!;
        ClearLoop(false);
        if (!player.Set("ab-loop-a", Media.Num(a)) || !player.Set("ab-loop-b", Media.Num(b)))
        {
            player.Set("ab-loop-b", "no");
            player.Set("ab-loop-a", "no");
            Tell("이 영상은 반복을 시작할 수 없습니다.");
            return false;
        }
        loopStart = a;
        loopEnd = b;
        if (!SeekTo(a))
        {
            ClearLoop(false);
            return false;
        }
        if (playNow)
            player.Paused = false;
        ResetNotice();
        RefreshScenes();
        return true;
    }
    internal void CycleLoop()
    {
        if (Looping)
        {
            ClearLoop();
            return;
        }
        if (loopStart is double a)
            PlayLoop(a, Here);
        else
            BeginLoop(Here);
    }
    internal void RepeatCaption(bool selected)
    {
        if (!CanScrub())
            return;
        EnsureCaptionData();
        if (!CommitFields())
            return;
        double stamp = Here - Movie.SubDelay;
        var line = selected && editing >= 0 && editing < cues.Count ? cues[editing] :
            cues.LastOrDefault(c => c.Start <= stamp + .02 && stamp < c.End);
        if (line == null)
        {
            Tell("반복할 자막 줄을 선택하세요.");
            return;
        }
        double a = Math.Max(0, line.Start + Movie.SubDelay);
        double b = Math.Min(Movie.Duration, line.End + Movie.SubDelay);
        if (loopStart is double current && loopEnd is double end && SceneMark.SamePoint(a, current) && SceneMark.SamePoint(b, end))
        {
            ClearLoop();
            return;
        }
        PlayLoop(a, b, true);
    }
    internal void StepFrame(bool forward)
    {
        if (!CanScrub())
            return;
        clickTimer.Stop();
        ClearLoop(false);
        HideSeekPreview();
        pendingSeek = null;
        view.Discontinuity();
        engine!.Paused = true;
        if (!engine.Command(forward ? "frame-step" : "frame-back-step"))
        {
            Tell("이 위치에서 프레임 이동을 할 수 없습니다.");
            return;
        }
        fineTime = true;
        Tell(forward ? "다음 프레임" : "이전 프레임");
    }
    internal void JumpMark(bool forward)
    {
        if (!CanScrub())
            return;
        var list = BarMarks.Length == 0 ? BarChapters : BarMarks;
        double at = WorkTime;
        var found = forward ? list.FirstOrDefault(m => m.Start > at + .08 && m.Start < SpanDuration) :
            list.LastOrDefault(m => m.Start < at - .08 && m.Start < SpanDuration);
        if (found == null)
        {
            Tell(forward ? "다음 위치가 없습니다." : "이전 위치가 없습니다.");
            return;
        }
        ClearLoop(false);
        if (JumpGlobal(found.Start) && !closed)
            Tell(found.Name);
    }
    bool SceneKey(Key key, ModifierKeys mod, bool repeat)
    {
        switch (mod, key)
        {
            case (ModifierKeys.None, Key.B):
                if (!repeat)
                    QuickMark(Here);
                break;
            case (ModifierKeys.Control, Key.B):
                if (!repeat)
                    OpenScenes();
                break;
            case (ModifierKeys.Shift, Key.B):
                if (!repeat)
                    SaveLoop();
                break;
            case (ModifierKeys.Control, Key.Left):
                JumpMark(false);
                break;
            case (ModifierKeys.Control, Key.Right):
                JumpMark(true);
                break;
            case (ModifierKeys.None, Key.R):
                if (!repeat)
                    CycleLoop();
                break;
            case (ModifierKeys.Shift, Key.R):
                ClearLoop();
                break;
            case (ModifierKeys.Control, Key.R):
                if (!repeat)
                    RepeatCaption(right.IsVisible);
                break;
            case (ModifierKeys.None, Key.OemComma):
                StepFrame(false);
                break;
            case (ModifierKeys.None, Key.OemPeriod):
                StepFrame(true);
                break;
            default:
                return false;
        }
        return true;
    }
}

