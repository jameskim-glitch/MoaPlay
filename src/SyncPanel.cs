using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Viewer
{
    (string File, double Offset)? undoSync;
    static string SignedDelay(double value) => value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "초";

    internal void AutoSync()
    {
        if (engine?.Loaded != true || HasPrompt) return;
        EnsureCaptionData();
        if (!CommitFields()) return;
        if (cues.Count < 2 || audioIds.Count == 0)
        {
            ShowMessage("말소리가 있는 영상과 두 줄 이상의 SRT 또는 VTT 자막을 열어 주세요.", true);
            return;
        }
        if (dirty || newTrack)
        {
            ShowMessage("편집한 자막을 먼저 저장한 뒤 싱크를 맞춰 주세요.", true);
            return;
        }
        var movie = Movie;
        string trackPath = movie.Subtitle;
        var source = cues.ToArray();
        int audio = Math.Max(0, audioChoices.SelectedIndex);
        double delay = movie.SubDelay, duration = movie.Duration;
        var ui = new AnalysisPanel(this, "자막 싱크 자동 보정",
            $"음성 {audio + 1}의 말소리와 자막 {source.Length:N0}줄을 대조해 앞뒤 60초 안에서 가장 잘 맞는 시차를 찾습니다. 원본 파일은 바꾸지 않습니다.");
        var w = ui.Window;
        void Set(double offset)
        {
            if (movie != Movie || Movie.Subtitle != trackPath || loadedPath != trackPath || !source.SequenceEqual(cues) ||
                Movie.SubDelay != delay || Movie != Db.FindMovie(movie.Key))
            {
                w.Warn("분석 중 영상이나 자막이 변경됐습니다. 다시 열어 주세요.");
                return;
            }
            try
            {
                var copy = Movie.Copy();
                copy.SubDelay = offset;
                Db.Save(copy);
                undoSync = (trackPath, delay);
                Movie.SubDelay = loadedDelay = offset;
                delayValue.Text = SignedDelay(offset);
                engine?.Set("sub-delay", Media.Num(offset));
                if (dual) engine?.Set("secondary-sub-delay", Media.Num(offset));
                w.Finish();
                Tell("자막 싱크   " + SignedDelay(offset));
            }
            catch (Exception ex) { w.Warn("자막 싱크를 저장하지 못했습니다. " + ex.Message); }
        }
        if (undoSync is { } before && before.File == trackPath && before.Offset != delay)
            w.Option($"이전 값 {SignedDelay(before.Offset)}", () => Set(before.Offset));
        double recommended = delay;
        var apply = w.Option("추천값 적용", () => Set(recommended), true);
        apply.IsEnabled = false;
        bool playing = !engine.Paused;
        engine.Paused = true;
        w.Loaded += async (_, _) =>
        {
            await ui.Run("말소리 분석 중", (p, token) => AudioSync.Analyze(movie.FilePath, duration, source, audio, delay, p, token),
                result =>
                {
                    bool same = Math.Abs(result.Delay - delay) < .05;
                    ui.State.Text = result.Reliable ? same ? "현재 싱크가 잘 맞습니다." : $"말소리 구간 {result.Segments:N0}개 분석 완료" :
                        "여러 시차가 비슷하거나 말소리와 자막이 충분히 일치하지 않습니다.";
                    ui.State.Foreground = Paint(result.Reliable ? Green : Amber);
                    var values = GridOf("* a *");
                    values.Put(Col(Txt("현재 싱크", 12, Soft), Head(SignedDelay(delay), 20).Space(0, 4)));
                    values.Put(Txt("→", 18, Dim).Space(0, 0, 24), 1);
                    values.Put(Col(Txt(result.Reliable ? "추천 싱크" : "현재 값 유지", 12, Soft),
                        Head(SignedDelay(result.Reliable ? result.Delay : delay), 20).Space(0, 4)), 2);
                    ui.Result.Put(Box(values, Card, 9, Line, 15));
                    string advice = result.Reliable && !same
                        ? $"자막 전체를 {Math.Abs(result.Delay - delay):0.0}초 " + (result.Delay > delay ? "늦춥니다." : "앞당깁니다.") +
                            " 자동 싱크를 다시 열면 이전 값으로 되돌릴 수 있습니다."
                        : "세부 조정은 자막 작업실의 − / + 버튼으로 할 수 있습니다.";
                    ui.Result.Put(Txt(advice, 13, Soft, false, true).Space(0, 12)).LineHeight = 20;
                    recommended = result.Delay;
                    apply.IsEnabled = result.Reliable && !same;
                });
        };
        w.ShowForm();
        if (playing && engine?.Loaded == true) engine.Paused = false;
    }
}
