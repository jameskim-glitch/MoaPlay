using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record SyncAnchor(double Time, double Offset);
internal static class DriftSync
{
    internal static void Validate(SyncAnchor[] points)
    {
        if (points.Length < 2 || points.Any(p => !double.IsFinite(p.Time) || !double.IsFinite(p.Offset) ||
            p.Time is < 0 or >= 3600000 || Math.Abs(p.Offset) > 60))
            throw new InvalidDataException("원문 시각과 ±60초 이내의 시차를 입력하세요.");
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            if (b.Time <= a.Time || b.Time + b.Offset <= a.Time + a.Offset)
                throw new InvalidDataException("보정 전후 모두 앞 구간의 시각이 먼저여야 합니다.");
        }
    }

    internal static Cue[] Adjust(Cue[] source, SyncAnchor[] points)
    {
        Validate(points);
        double Map(double t)
        {
            int i = Array.FindIndex(points, p => p.Time >= t);
            double offset = i switch
            {
                -1 => points[^1].Offset,
                0 => points[0].Offset,
                _ => points[i - 1].Offset + (points[i].Offset - points[i - 1].Offset) *
                    (t - points[i - 1].Time) / (points[i].Time - points[i - 1].Time)
            };
            return Math.Round(Math.Max(0, t + offset), 3);
        }
        var result = source.Select(c => c with { Start = Map(c.Start), End = Map(c.End) }).ToArray();
        if (result.Any(c => c.Start >= c.End || c.End >= 3600000))
            throw new InvalidDataException("보정 후 사라지거나 뒤집히는 대사가 있습니다. 시차를 줄여 주세요.");
        return result;
    }

    internal static async Task<SyncEstimate?[]> Analyze(string file, Cue[] cues, double duration,
        SyncAnchor[] points, int audio, IProgress<double> progress, CancellationToken ct)
    {
        Validate(points);
        if (duration <= 0 || points.Any(p => p.Time > duration + 60))
            throw new InvalidDataException("영상 길이 안에서 세 기준 시각을 지정하세요.");
        var windows = new List<(double Start, double Length)>();
        for (int i = 0; i < points.Length; i++)
        {
            double middle = points[i].Time;
            double from = Math.Max(0, Math.Max(middle - 100, i == 0 ? 0 : (middle + points[i - 1].Time) / 2));
            double to = Math.Min(duration, Math.Min(middle + 100, i == points.Length - 1 ? duration : (middle + points[i + 1].Time) / 2));
            if (to <= from) throw new InvalidDataException("말소리를 분석할 수 있는 영상 안의 시각을 지정하세요.");
            windows.Add((from, to - from));
        }
        var data = await AudioSync.Detect(file, [.. windows], audio, progress, ct);
        var results = new SyncEstimate?[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var window = data.FirstOrDefault(w => Math.Abs(w.Start - windows[i].Start) < .001);
            if (window == null) continue;
            try { results[i] = AudioSync.Estimate(cues, [window], points[i].Offset, ct); }
            catch (InvalidDataException) { /* No convincing spoken reference here. Keep the manual value. */ }
        }
        progress.Report(1);
        return results;
    }
}

public partial class Viewer
{
    internal void SectionSync()
    {
        EnsureCaptionData();
        if (!CommitFields() || dirty || newTrack || cues.Count < 2 || engine?.Loaded != true)
        { Tell("먼저 두 줄 이상의 SRT 또는 VTT 자막을 저장하고 열어 주세요."); return; }
        engine.Paused = true;
        var film = Movie;
        double delay = film.SubDelay, duration = film.Duration;
        string path = loadedPath;
        string? link = LinkedOriginal;
        var active = cues.ToArray();
        var original = link == null ? active : sourceLines.ToArray();
        if (!CaptionTasks.SameTimes(active, original))
        { Tell("연결 원문과 시각이 달라 구간 보정을 적용할 수 없습니다."); return; }
        int audio = Math.Max(0, audioChoices.SelectedIndex);
        var ui = new AnalysisPanel(this, "구간별 자막 싱크",
            "기준 시각 사이의 시차는 서서히 바뀝니다. 양수는 늦게, 음수는 일찍 표시합니다. 현재 시차를 포함한 최종값을 입력하세요. 연결 원문과 번역은 같은 시각으로 새로 저장합니다.", 654);
        var w = ui.Window;
        TextBox[] times = new TextBox[3], offsets = new TextBox[3];
        TextBlock[] match = new TextBlock[3];
        string[] names = ["시작", "중간", "끝"];
        var panel = Col().Space(0, 15);
        double[] positions = [active[0].Start, (active[0].Start + active[^1].End) / 2, active[^1].End];
        string Value(double seconds) => seconds.ToString("+0.###;-0.###;0", CultureInfo.InvariantCulture);
        var head = panel.Put(GridOf("65 155 125 *"));
        head.Put(Txt("기준", 13, Soft, true));
        head.Put(Txt("자막 시각", 13, Soft, true), 1);
        head.Put(Txt("시차  ·  초", 13, Soft, true), 2);
        head.Put(Txt("자동 분석", 13, Soft, true), 3);
        for (int i = 0; i < 3; i++)
        {
            var row = panel.Put(GridOf("65 155 125 *").Space(0, 9));
            row.Put(Txt(names[i], 14, White, true));
            times[i] = row.Put(Input(Subs.Stamp(positions[i]), 34).Space(0, 0, 9), 1);
            offsets[i] = row.Put(Input(Value(delay), 34).Space(0, 0, 9), 2);
            match[i] = row.Put(Txt("수동 지정", 13, Soft, false, true), 3);
        }
        w.Body.Children.Insert(1, panel);
        SyncAnchor[] Read()
        {
            List<SyncAnchor> values = [];
            for (int i = 0; i < 3; i++)
            {
                if (!Subs.Seconds(times[i].Text, out double time) || !double.TryParse(offsets[i].Text.Replace(',', '.'),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var offset))
                    throw new InvalidDataException("시각과 보정할 초를 숫자로 입력하세요.");
                values.Add(new(time, offset));
            }
            var result = values.ToArray();
            DriftSync.Validate(result);
            return result;
        }
        ui.State.Text = $"현재 시차 {SignedDelay(delay)}    ·    자동 분석은 신뢰할 수 있는 값만 채웁니다.";
        var apply = w.Option("보정 사본 저장", () =>
        {
            if (ui.Busy) return;
            try
            {
                if (film != Movie || loadedPath != path || film.Subtitle != path || film.SubDelay != delay ||
                    Db.FindMovie(film.Key) != film || !active.SequenceEqual(Subs.Read(path)) ||
                    link != null && !original.SequenceEqual(Subs.Read(link)))
                    throw new InvalidDataException("작업하는 동안 자막이 바뀌었습니다. 다시 열어 주세요.");
                var points = Read();
                var source = DriftSync.Adjust(original, points);
                var korean = link != null ? DriftSync.Adjust(active, points) : null;
                PublishPair(film, source, korean, "구간 싱크 보정", false, "edit");
                undoSync = null;
                w.Finish();
                Tell("구간별 싱크를 반영한 새 자막을 적용했습니다.");
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        w.Option("세 구간 자동 분석", async () =>
        {
            if (ui.Busy) return;
            try
            {
                w.Warn("");
                var points = Read();
                apply.IsEnabled = panel.IsEnabled = false;
                await ui.Run("시작·중간·끝 말소리 분석", (progress, token) =>
                    DriftSync.Analyze(film.FilePath, active, duration, points, audio, progress, token), values =>
                    {
                        int confident = 0;
                        for (int i = 0; i < 3; i++)
                        {
                            if (values[i] is { Reliable: true } estimate)
                            {
                                offsets[i].Text = Value(estimate.Delay);
                                match[i].Text = $"추천 {SignedDelay(estimate.Delay)}";
                                match[i].Foreground = Paint(Green);
                                confident++;
                            }
                            else { match[i].Text = "판단 보류 · 값 유지"; match[i].Foreground = Paint(Amber); }
                        }
                        ui.State.Text = $"세 구간 중 {confident}개 구간에 추천값을 채웠습니다. 저장 전 값을 확인하세요.";
                    });
            }
            catch (Exception ex) { w.Warn(ex.Message); }
            finally { apply.IsEnabled = panel.IsEnabled = true; }
        });
        w.ShowForm();
    }
}
