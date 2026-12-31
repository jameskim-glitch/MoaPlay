using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Viewer
{
    internal void SubtitleTools()
    {
        if (HasPrompt) return;
        var w = new Sheet(this, "자막 도구", 448);
        Action? chosen = null;
        void Add(string label, string help, Action action)
        {
            w.Body.Put(Btn(label, () => { chosen = action; w.Finish(); }, "active", null, 37));
            w.Body.Put(Txt(help, 13, Soft, false, true).Space(1, 5, 0, 14));
        }
        Add("자막 표시 설정", "글꼴, 색상, 테두리와 위치를 조절합니다.", SubtitleSettings);
        Add(dual ? "이중 자막 끄기" : "이중 자막 켜기", "원문과 번역을 함께 표시합니다.   Alt+R", ToggleDual);
        Add("번역 선호 설정", "선택 통계와 공통·영상별·배우별 사전을 관리합니다.", () => TranslationPreferences.Show(this, Db, Movie));
        Add("부분 재인식", "원문을 다시 듣고 바뀐 줄만 번역합니다.", Recheck);
        Add("구간별 싱크 보정", "시작·중간·끝의 시차를 따로 분석해 사본을 만듭니다.", SectionSync);
        Add("전체 싱크 자동 보정", "말소리를 분석해 전체 시차를 맞춥니다.", AutoSync);
        w.Option("닫기");
        if (w.ShowForm()) chosen?.Invoke();
    }

    void Recheck()
    {
        EnsureCaptionData();
        if (Jobs.Busy || dirty || newTrack || cues.Count == 0 || engine == null)
        { Tell("진행 중인 작업과 편집을 마치고 원문 또는 연결된 번역을 열어 주세요."); return; }
        var movie = Movie;
        engine.Paused = true;
        string active = loadedPath, path = LinkedOriginal ?? loadedPath;
        var current = cues.ToArray();
        var original = LinkedOriginal == null ? current : sourceLines.ToArray();
        if (original.Length == 0 || !CaptionTasks.SameTimes(original, current))
        { Tell("원문과 번역의 시각이 일치해야 합니다."); return; }
        bool paired = path != active;
        int audio = Math.Max(0, audioChoices.SelectedIndex), selected = editing;
        double delay = movie.SubDelay;
        var ui = new AnalysisPanel(this, "음성 구간 재인식",
            "앞뒤 2초를 더 듣고 음성을 보정해 후보를 만듭니다. 선택한 대사만 새 원문에 반영하며 기존 자막은 모두 남깁니다.", 730);
        var w = ui.Window;
        var settings = GridOf("* * *").Space(0, 14);
        var lang = Combo(Speech.LanguageLabels, Math.Max(0, Array.IndexOf(Speech.Languages, Pref.Lang)));
        settings.Put(Field("원본 언어", lang));
        var model = Combo(["Whisper large-v3", "Whisper turbo 정밀"], CaptionModels.Large.Installed ? 0 : 1);
        settings.Put(Field("재인식 모델", model).Space(8), 1);
        var translator = Combo(CaptionModels.CompareModes.Select(CaptionModels.Name).ToArray(),
            Math.Max(0, Array.IndexOf(CaptionModels.CompareModes, Pref.Translation)));
        settings.Put(Field("바뀐 줄 번역", translator).Space(8), 2).ShowIf(paired);
        w.Body.Children.Insert(1, settings);
        var single = Check("선택한 줄만 다시 듣기" + (selected >= 0 ? $"   ·   {selected + 1:N0}번째" : ""), false);
        single.IsEnabled = selected >= 0;
        w.Body.Children.Insert(2, single.Space(0, 10));
        SpeechRecheck? scan = null;
        SpeechJob? job = null;
        HashSet<SpeechChange> chosen = [];
        int limit = 20;
        var save = w.Option("새 사본 저장", () => { }, true);
        ui.State.Text = "구간 검사를 누르면 원문과 재인식 후보를 비교할 수 있습니다.";
        save.IsEnabled = false;
        void Choose()
        {
            save.IsEnabled = chosen.Count > 0;
            save.Content = chosen.Count == 0 ? "새 사본 저장" : $"{chosen.Count:N0}줄 저장";
        }
        void Draw()
        {
            ui.Result.Children.Clear();
            if (scan == null) return;
            ui.State.Text = $"확인 구간 {scan.Spots.Length:N0}개   ·   새 후보 {scan.Choices.Length:N0}줄   ·   체크한 줄만 반영";
            if (scan.Choices.Length == 0)
            {
                ui.Result.Put(Txt("인식 결과를 바꿀 만한 새 대사가 없습니다.", 14, Soft));
                return;
            }
            var list = Col();
            ui.Result.Put(Scroll(list)).MaxHeight = 350;
            foreach (var item in scan.Choices.Take(limit))
            {
                var box = Col();
                int i = item.Spot.Index;
                var select = box.Put(Check(item.Proposal.StartLabel + "   ·   " + item.Spot.Reason, chosen.Contains(item)));
                select.Click += (_, _) => { if (select.IsChecked == true) chosen.Add(item); else chosen.Remove(item); Choose(); };
                box.Put(Txt("이전    " + (i < 0 ? "자막 없음" : original[i].Text), 13, Soft, false, true).Space(24, 6));
                box.Put(Txt("후보    " + item.Proposal.Text, 14, Green, true, true).Space(24, 5));
                list.Put(Box(box, Card, 9, Line, 12).Space(0, 0, 7, 7));
            }
            if (scan.Choices.Length > limit) list.Put(Btn("후보 더 보기", () => { limit += 30; Draw(); }));
            Choose();
        }
        var analyze = w.Option("구간 검사", async () =>
        {
            if (ui.Busy) return;
            save.IsEnabled = false;
            chosen.Clear();
            scan = null;
            w.Warn("");
            Choose();
            limit = 20;
            string language = Speech.Languages[lang.SelectedIndex];
            int line = single.IsChecked == true ? selected : -1;
            bool large = model.SelectedIndex == 0;
            job = new(movie.FilePath, language, Pref.Cpu, Audio: audio, ContextRadius: Pref.ContextRadius);
            lang.IsEnabled = model.IsEnabled = single.IsEnabled = false;
            await ui.Run("부분 재인식", (p, token) => SpeechRecheck.Analyze(job, original, delay, large, p, token, Speech.Run, selected: line),
                result =>
                {
                    scan = result;
                    chosen = SpeechRepair.Suggested(original, result.Choices);
                    Draw();
                });
            model.IsEnabled = lang.IsEnabled = true;
            single.IsEnabled = selected >= 0;
        });
        void Invalidate()
        {
            if (scan == null) return;
            scan = null;
            ui.State.Text = "설정이 바뀌었습니다. 구간을 다시 검사하세요.";
            ui.Result.Children.Clear();
            save.IsEnabled = false;
        }
        lang.SelectionChanged += (_, _) => Invalidate();
        model.SelectionChanged += (_, _) => Invalidate();
        single.Click += (_, _) => Invalidate();
        save.Click += async (_, _) =>
        {
            if (job == null || scan == null || chosen.Count == 0 || ui.Busy) return;
            try
            {
                var result = SpeechRepair.Apply(original, chosen);
                var mode = CaptionModels.CompareModes[translator.SelectedIndex];
                var ko = paired ? result.Source.Select((r, i) => r with { Text = result.OldRows[i] < 0 ? "" : current[result.OldRows[i]].Text }).ToArray() : null;
                if (ko != null && result.Changed.Length > 0)
                {
                    if (!CaptionModels.Supports(mode, job.Language) || !CaptionModels.Ready(mode, Db))
                    { w.Warn("원문 언어와 설치한 번역 모델을 확인하세요."); return; }
                    var part = CaptionTasks.Sparse(job with { Style = Db.Profile().Style }, result.Source, result.Changed,
                        mode, Db.ResolveTranslation(mode));
                    bool ready = false;
                    settings.IsEnabled = single.IsEnabled = save.IsEnabled = analyze.IsEnabled = false;
                    await ui.Run("바뀐 대사 번역", (p, ct) => Speech.Run(part, new Progress<SpeechStatus>(s => p.Report(s.Percent / 100d)), ct),
                        values =>
                        {
                            if (!CaptionTasks.SameTimes(part.TranslateLines!, values)) throw new InvalidDataException("번역 후보의 표시 시각이 원문과 다릅니다.");
                            for (int i = 0; i < values.Count; i++) ko[result.Changed[i]] = values[i];
                            ready = true;
                        });
                    settings.IsEnabled = save.IsEnabled = analyze.IsEnabled = true;
                    single.IsEnabled = selected >= 0;
                    if (!ready)
                    {
                        if (w.IsVisible) { string error = ui.State.Text; Draw(); w.Warn(error); }
                        return;
                    }
                }
                if (!w.IsVisible || movie != Movie || Db.FindMovie(movie.Key) != movie || movie.Subtitle != active ||
                    delay != movie.SubDelay || !original.SequenceEqual(Subs.Read(path)) || !current.SequenceEqual(Subs.Read(active)))
                    throw new InvalidDataException("작업 중 자막이 바뀌었습니다. 다시 열어 주세요.");
                PublishPair(movie, result.Source, ko, "부분 재인식", true, job.Language);
                w.Finish();
                ShowMessage($"재인식 {result.Details.Length:N0}줄을 새 자막에 반영했습니다.");
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        };
        w.ShowForm();
    }

    void PublishPair(Movie movie, Cue[] source, Cue[]? korean, string label, bool preserveDelay, string lang)
    {
        if (korean != null && !CaptionTasks.SameTimes(source, korean)) throw new InvalidDataException("자막 시각을 다시 확인하세요.");
        string stamp = $"{label}   ·   {DateTime.Now:MM/dd HH:mm}";
        string path = Db.SaveCaptionCopy(movie, source, lang);
        if (korean == null)
            Db.CommitCaption(movie, stamp, path, null, true, null, null, preserveDelay);
        else
        {
            string file = Db.SaveCaptionCopy(movie, korean, "ko");
            Db.CommitCaption(movie, "한국어 번역 · " + stamp, file, path, true, null, null, preserveDelay,
                priorOriginal: new("원문 · " + stamp, path));
        }
        RefreshTracks();
        LoadSelected();
        ApplyTrack();
    }
}
