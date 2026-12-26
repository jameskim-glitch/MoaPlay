using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Collections.ObjectModel;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Viewer
{
    internal readonly ObservableCollection<Cue> cues = [];
    internal readonly ComboBox track = new() { Height = 36, MinWidth = 60 };
    readonly ListBox cueList = new() { Background = Paint("#10151B"), BorderThickness = new(0), Padding = new(2) };
    internal readonly TextBox fromBox = Input("", 32), toBox = Input("", 32), words = Input("", 61);
    readonly TextBlock panelMessage = Txt("", 12.5, Soft, false, true), total = Txt("0줄", 13, Soft, true);
    internal readonly TextBlock reference = Txt("", 12.5, Dim, false, true);
    readonly TextBlock empty = Txt("음성을 인식하거나 자막 파일을 열어 보세요.\n‘줄 추가’로 직접 입력할 수도 있습니다.", 13.5, Dim, false, true);
    readonly TextBlock delayValue = Txt("0.0초", 12.5, Soft);
    readonly Button convert = ActionBtn("spark", "자동 자막", null, "primary", 36);
    readonly Button cancelTask = IconBtn("x", "자막 작업 취소", null, 30, Rose);
    readonly ProgressBar jobbar = new() { Height = 3, Minimum = 0, Maximum = 100, Foreground = Paint(Green), Background = Paint(Line), BorderThickness = new(0) };
    readonly List<SubtitleTrack> available = [];
    List<Cue> sourceLines = [];
    bool changing, dirty, fieldChanged;
    int editing = -1;
    string loadedPath = "";
    bool editorLoaded, loadedHidden, newTrack;
    double loadedDelay;
    void EnsureCaptionData()
    {
        if (editorLoaded)
            return;
        RefreshTracks();
        LoadSelected();
    }
    internal void BuildCaptions()
    {
        var root = right.Put(GridOf("*", "a a a a a a * a").Space(16, 11, 16, 14));
        var caption = root.Put(GridOf("* a"));
        caption.Put(Head("자막 작업실", 18));
        caption.Put(IconBtn("x", "자막 패널 닫기", TogglePanel, 30), 1);
        var top = root.Put(GridOf("* a a").Space(0, 10, 0, 8), 0, 1);
        convert.Click += (_, _) => GenerateDialog();
        convert.Padding = new(7, 4, 7, 4);
        top.Put(convert);
        top.Put(Btn("열기", OpenSubtitle, "", null, 36).Space(7), 1);
        top.Put(Btn("내보내기", ExportSubtitles, "", null, 36).Space(7), 2);
        var messages = root.Put(GridOf("* a", "a a"), 0, 2);
        panelMessage.MaxHeight = 53;
        messages.Put(panelMessage);
        cancelTask.Click += (_, _) => Jobs.Cancel();
        messages.Put(cancelTask, 1);
        messages.Put(jobbar.Space(0, 4, 0, 4), 0, 1, 2);
        var choice = root.Put(GridOf("* a").Space(0, 6, 0, 3), 0, 3);
        choice.Put(track);
        choice.Put(IconBtn("cc", "자막 표시 전환   V", ToggleSubtitles, 34, Green).Space(4), 1);
        track.SelectionChanged += (_, _) => SelectTrack();
        var editBar = root.Put(GridOf("* a a a a").Space(0, 1, 0, 4), 0, 4);
        editBar.Put(total);
        editBar.Put(Txt("싱크", 12, Dim).Space(3, 0, 4), 1);
        editBar.Put(IconBtn("minus", "자막을 0.1초 앞당기기", () => AdjustDelay(-.1), 27, Soft, 15), 2);
        editBar.Put(delayValue.At(HorizontalAlignment.Center).Space(3, 0, 3), 3);
        editBar.Put(IconBtn("plus", "자막을 0.1초 늦추기", () => AdjustDelay(.1), 27, Soft, 15), 4);
        var listArea = root.Put(GridOf(), 0, 6);
        cueList.ItemTemplate = (DataTemplate)Application.Current.FindResource("CaptionTemplate");
        cueList.ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow");
        ScrollViewer.SetHorizontalScrollBarVisibility(cueList, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(cueList, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(cueList, true);
        VirtualizingPanel.SetVirtualizationMode(cueList, VirtualizationMode.Recycling);
        cueList.ItemsSource = cues;
        cueList.SelectionChanged += (_, _) =>
        {
            if (changing || cueList.SelectedIndex < 0)
                return;
            int next = cueList.SelectedIndex;
            if (!CommitFields())
            {
                changing = true;
                cueList.SelectedIndex = editing;
                changing = false;
                return;
            }
            SetEditor(next, false);
            if (engine?.Loaded == true)
            {
                engine.Paused = true;
                Go(cues[next].Start + Movie.SubDelay);
            }
        };
        cueList.MouseDoubleClick += (_, _) => { if (editing >= 0 && editing < cues.Count && engine != null) { Go(cues[editing].Start + Movie.SubDelay); engine.Paused = false; } };
        listArea.Put(Box(cueList, "#10151B", 7, Line, 3));
        empty.TextAlignment = TextAlignment.Center;
        empty.LineHeight = 22;
        empty.IsHitTestVisible = false;
        listArea.Put(empty.At(HorizontalAlignment.Center));
        var editor = root.Put(Col().Space(0, 9), 0, 7);
        var lineBar = editor.Put(GridOf("* a a a a"));
        lineBar.Put(Txt("구간 편집", 13, Soft, true));
        lineBar.Put(IconBtn("play", "선택한 줄부터 재생", () => { if (engine != null && editing >= 0 && Subs.Seconds(fromBox.Text, out var s)) { Go(s + Movie.SubDelay); engine.Paused = false; } }, 28, Soft, 15), 1);
        lineBar.Put(IconBtn("loop", "선택한 자막 한 줄 반복   Ctrl+R", () => RepeatCaption(true), 28, Green, 16), 2);
        lineBar.Put(Btn("+ 줄 추가", AddLine, "active", null, 28).Space(5), 3).Padding = new(9, 2, 9, 2);
        lineBar.Put(IconBtn("trash", "선택한 줄 삭제", RemoveLine, 28, Rose, 16).Space(6), 4);
        var timing = editor.Put(GridOf("* a *").Space(0, 7, 0, 6));
        void TimeField(TextBox field, int column, string caption)
        {
            var area = timing.Put(GridOf("* a"), column);
            field.Padding = new(7, 4, 6, 4);
            field.FontSize = 13;
            area.Put(field.Hint(caption + "  ·  시:분:초.밀리초 또는 초"));
            area.Put(IconBtn("clock", "현재 재생 위치를 " + caption + " 시각으로 지정", () => field.Text = Subs.Stamp(Math.Max(0, (engine?.Time ?? 0) - Movie.SubDelay)), 28, Soft, 15), 1);
        }
        TimeField(fromBox, 0, "시작");
        TimeField(toBox, 2, "종료");
        timing.Put(Txt("–", 13, Dim).Space(0, 0, 8), 1);
        reference.MaxHeight = 37;
        reference.Margin = new(0, 0, 0, 5);
        editor.Put(reference);
        words.TextWrapping = TextWrapping.Wrap;
        words.AcceptsReturn = true;
        words.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        words.VerticalContentAlignment = VerticalAlignment.Top;
        words.Padding = new(10, 7, 10, 6);
        editor.Put(words.Placeholder("선택한 줄의 자막을 입력하세요"));
        var footer = editor.Put(GridOf("a *").Space(0, 8));
        footer.Put(Btn("새 자막", Blank, "", null, 34).Space(0, 0, 7));
        footer.Put(ActionBtn("save", "저장 및 적용", SaveEditor, "active", 34).Hint("자막 사본 저장 및 재생에 적용   Ctrl+S"), 1);
        foreach (var input in new[] { fromBox, toBox, words })
            input.TextChanged += (_, _) => { if (!changing && editing >= 0) { dirty = fieldChanged = true; UpdateCount(); } };
        // libmpv loads the selected subtitle for playback. Parse for editing
        // only when opening the panel, even for very long transcripts.
        if (captionAtOpen)
            EnsureCaptionData();
    }
    void ShowMessage(string text, bool error = false)
    {
        panelMessage.Text = text;
        panelMessage.Foreground = Paint(error ? Rose : Soft);
        panelMessage.ToolTip = text;
        panelMessage.ShowIf(text != "");
    }
    void RefreshTracks()
    {
        changing = true;
        available.Clear();
        available.AddRange(Movie.Tracks.Where(x => File.Exists(x.File)).Reverse());
        if (File.Exists(Movie.Subtitle) && !available.Any(t => t.File == Movie.Subtitle))
            available.Add(new("외부 자막  ·  " + Path.GetFileName(Movie.Subtitle), Movie.Subtitle));
        track.ItemsSource = available.Count == 0 ? new[] { "불러온 자막 없음" } : available.Select(t => t.Label).ToArray();
        track.SelectedIndex = available.Count == 0 ? 0 : available.FindIndex(x => x.File == Movie.Subtitle);
        track.IsEnabled = available.Count > 0;
        changing = false;
        delayValue.Text = Movie.SubDelay.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "초";
    }
    void SelectTrack()
    {
        if (changing || available.Count == 0 || track.SelectedIndex < 0)
            return;
        var selected = available[track.SelectedIndex];
        if (!GuardEditor())
        {
            RefreshTracks();
            return;
        }
        Movie.Subtitle = selected.File;
        Movie.SubHidden = false;
        Movie.SubDelay = 0;
        Db.Save(Movie);
        RefreshTracks();
        LoadSelected();
        ApplyTrack();
    }
    internal void LoadSelected()
    {
        editorLoaded = true;
        newTrack = false;
        loadedHidden = Movie.SubHidden;
        loadedDelay = Movie.SubDelay;
        changing = true;
        cueList.ItemsSource = null;
        cues.Clear();
        sourceLines = [];
        loadedPath = Movie.Subtitle;
        try
        {
            if (File.Exists(loadedPath))
            {
                string ext = Path.GetExtension(loadedPath).ToLowerInvariant();
                if (ext is ".srt" or ".vtt")
                {
                    foreach (var c in Subs.Read(loadedPath))
                        cues.Add(c);
                    if (cues.Count == 0)
                        ShowMessage("읽을 수 있는 자막 구간을 찾지 못했습니다.", true);
                    else
                        ShowMessage("");
                    if (Movie.Tracks.FirstOrDefault(t => t.File == loadedPath)?.SourceFile is string referencePath && File.Exists(referencePath))
                    {
                        sourceLines = Subs.Read(referencePath);
                    }
                }
                else
                    ShowMessage("이 형식은 재생만 가능합니다. 편집은 SRT와 VTT를 지원합니다.");
            }
            else if (loadedPath != "")
                ShowMessage("연결한 자막을 찾지 못했습니다. ‘열기’에서 다시 선택하세요.", true);
            else
                ShowMessage("");
        }
        catch (Exception ex) { ShowMessage(ex.Message, true); }
        cueList.ItemsSource = cues;
        changing = false;
        dirty = false;
        double current = (engine?.Time ?? start) - Movie.SubDelay;
        int selected = cues.TakeWhile(c => c.Start <= current).Count() - 1;
        SetEditor(cues.Count == 0 ? -1 : Math.Max(0, selected));
    }
    internal void SetEditor(int index, bool scroll = true)
    {
        changing = true;
        editing = index;
        cueList.SelectedIndex = index;
        Cue? c = index >= 0 && index < cues.Count ? cues[index] : null;
        fromBox.Text = c?.StartLabel ?? "";
        toBox.Text = c?.EndLabel ?? "";
        words.Text = c?.Text ?? "";
        bool enable = c != null;
        fromBox.IsEnabled = toBox.IsEnabled = words.IsEnabled = enable;
        var other = c != null ? SourceFor(c, index) : null;
        reference.Text = other?.Text ?? "";
        reference.ToolTip = reference.Text;
        reference.ShowIf(other != null);
        if (scroll && c != null)
            cueList.ScrollIntoView(c);
        fieldChanged = false;
        changing = false;
        UpdateCount();
    }
    Cue? SourceFor(Cue current, int index)
    {
        // Inserted or deleted Korean lines shift indices, not Japanese timecodes.
        if (index >= 0 && index < sourceLines.Count && Math.Abs(sourceLines[index].Start - current.Start) < .001)
            return sourceLines[index];
        int low = 0, high = sourceLines.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (sourceLines[mid].Start < current.Start)
                low = mid + 1;
            else
                high = mid;
        }
        Cue? best = low < sourceLines.Count ? sourceLines[low] : null;
        if (low > 0 && (best == null || current.Start - sourceLines[low - 1].Start < best.Start - current.Start))
            best = sourceLines[low - 1];
        return best != null && Math.Abs(best.Start - current.Start) < .3 ? best : null;
    }
    void UpdateCount()
    {
        total.Text = $"{cues.Count:N0}줄" + (dirty ? "  ·  수정 중" : "");
        empty.ShowIf(cues.Count == 0);
    }
    internal bool CommitFields()
    {
        if (!fieldChanged || editing < 0 || editing >= cues.Count)
            return true;
        if (!Subs.Seconds(fromBox.Text, out var a) || !Subs.Seconds(toBox.Text, out var b) || b <= a)
        {
            ShowMessage("종료 시각은 시작 시각보다 늦어야 합니다.", true);
            return false;
        }
        if (string.IsNullOrWhiteSpace(words.Text))
        {
            ShowMessage("자막을 입력하거나 빈 줄을 삭제하세요.", true);
            return false;
        }
        changing = true;
        cues[editing] = new(a, b, words.Text.Trim());
        cueList.SelectedIndex = editing;
        changing = false;
        fieldChanged = false;
        return true;
    }
    void FollowCaption(double time)
    {
        if (cues.Count == 0 || dirty || right.Visibility != Visibility.Visible || engine?.Paused != false || words.IsKeyboardFocusWithin || fromBox.IsKeyboardFocused || toBox.IsKeyboardFocused || cueList.IsMouseOver)
            return;
        double now = time - Movie.SubDelay;
        int low = 0, high = cues.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (cues[middle].Start <= now)
                low = middle + 1;
            else
                high = middle - 1;
        }
        if (high >= 0 && high != editing && now <= cues[high].End)
            SetEditor(high);
    }
    internal void AddLine()
    {
        if (!CommitFields())
            return;
        if (engine != null)
            engine.Paused = true;
        double a = Math.Round(Math.Max(0, (engine?.Time ?? 0) - Movie.SubDelay), 3);
        int index = 0;
        while (index < cues.Count && cues[index].Start <= a)
            index++;
        double end = a + 3;
        if (index < cues.Count && cues[index].Start > a + .05)
            end = Math.Min(end, cues[index].Start);
        changing = true;
        cues.Insert(index, new(a, end, ""));
        changing = false;
        dirty = true;
        SetEditor(index);
        fieldChanged = true;
        words.Focus();
        ShowMessage("시작과 종료 시간을 맞춘 뒤 대사를 입력하세요.");
    }
    internal void RemoveLine()
    {
        if (editing < 0 || editing >= cues.Count)
            return;
        int index = editing;
        changing = true;
        cues.RemoveAt(index);
        changing = false;
        dirty = true;
        SetEditor(Math.Min(index, cues.Count - 1));
        ShowMessage("선택한 줄을 삭제했습니다. 저장 전까지 기존 파일은 유지됩니다.");
    }
    void Blank()
    {
        if (!GuardEditor())
            return;
        changing = true;
        cues.Clear();
        sourceLines = [];
        newTrack = true;
        track.SelectedIndex = -1;
        changing = false;
        SetEditor(-1);
        AddLine();
    }
    bool GuardEditor()
    {
        if (!dirty || TestQuiet)
            return true;
        var w = new Sheet(this, "저장하지 않은 자막", 433);
        w.Body.Put(Txt("수정한 자막을 새 사본으로 저장할까요?", 15, Soft, false, true));
        w.Option("취소");
        w.Option("저장 안 함", () => { dirty = false; w.Finish(); });
        w.Option("저장", () => { if (SaveLocal()) w.Finish(); else w.Warn("시간과 대사를 확인해 주세요."); }, true);
        return w.ShowDialog() == true;
    }
    internal void SaveEditor() => SaveLocal();
    bool SaveLocal()
    {
        if (!CommitFields())
            return false;
        if (cues.Count == 0)
        {
            ShowMessage("한 줄 이상 입력해 주세요.", true);
            return false;
        }
        try
        {
            string target = Db.SaveCaptionCopy(Movie, cues, "edit");
            double delay = Movie.SubDelay;
            string? source = newTrack ? null : Movie.Tracks.FirstOrDefault(t => t.File == loadedPath)?.SourceFile;
            Movie.Attach("직접 편집   ·   " + DateTime.Now.ToString("MM/dd HH:mm:ss"), target, source);
            Movie.SubDelay = delay;
            Db.Save(Movie);
            RefreshTracks();
            LoadSelected();
            ApplyTrack();
            ShowMessage("새 자막 사본을 저장해 재생에 적용했습니다.");
            return true;
        }
        catch (Exception ex) { ShowMessage(ex.Message, true); return false; }
    }
    void OpenSubtitle()
    {
        var file = new OpenFileDialog { Title = "자막 열기", Filter = "자막 파일|*.srt;*.vtt;*.ass;*.ssa;*.smi", InitialDirectory = Path.GetDirectoryName(Movie.FilePath) };
        if (file.ShowDialog(this) != true || !GuardEditor())
            return;
        Movie.Attach("외부 자막  ·  " + Path.GetFileName(file.FileName), file.FileName);
        Db.Save(Movie);
        RefreshTracks();
        LoadSelected();
        ApplyTrack();
    }
    void ExportSubtitles()
    {
        if (!CommitFields())
            return;
        if (cues.Count == 0)
        {
            ShowMessage("내보낼 자막이 없습니다.", true);
            return;
        }
        var dlg = new SaveFileDialog { Title = "싱크를 반영해 자막 내보내기", Filter = "SubRip 자막|*.srt|WebVTT 자막|*.vtt", FileName = Movie.Name + (Movie.Tracks.Any(t => t.File == Movie.Subtitle && t.Label.StartsWith("한국어 번역")) ? ".ko" : ".moa"), InitialDirectory = Path.GetDirectoryName(Movie.FilePath), AddExtension = true, OverwritePrompt = true };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            if (dlg.FileName == Movie.FilePath)
                throw new InvalidDataException("영상과 다른 이름을 선택하세요.");
            var copy = cues.Select(c => c with { Start = Math.Max(0, c.Start + Movie.SubDelay), End = Math.Max(0, c.End + Movie.SubDelay) }).Where(c => c.End > c.Start).ToList();
            if (copy.Count == 0)
                throw new InvalidDataException("싱크 조정 후 남는 자막이 없습니다.");
            Subs.Export(dlg.FileName, copy, true);
            ShowMessage($"자막 {copy.Count:N0}줄을 내보냈습니다.  " + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) { ShowMessage(ex.Message, true); }
    }
    void UpdateCc()
    {
        ccButton.Content = Ui.Icon("cc", 20, Movie.SubHidden ? Dim : Movie.Captioned ? Green : Soft);
    }
    void ToggleSubtitles()
    {
        if (engine == null)
            return;
        if (!Movie.Captioned && engine.Get("sid") is "no" or "" or "auto")
        {
            if (right.Visibility != Visibility.Visible)
                TogglePanel();
            ShowMessage("자막을 만들거나 ‘열기’에서 자막 파일을 선택하세요.");
            return;
        }
        Movie.SubHidden = !Movie.SubHidden;
        loadedHidden = Movie.SubHidden;
        engine.Set("sub-visibility", Movie.SubHidden ? "no" : "yes");
        Db.Save(Movie);
        Tell(Movie.SubHidden ? "자막 끔" : "자막 켬");
        UpdateCc();
    }
    void ApplyTrack()
    {
        if (engine?.Loaded == true)
        {
            if (Movie.Captioned && !engine.SelectSubs(Movie.Subtitle, Movie.SubDelay))
                ShowMessage("자막을 열지 못했습니다. 파일 위치를 확인하세요.", true);
            engine.Set("sub-visibility", Movie.SubHidden ? "no" : "yes");
            engine.Set("sub-delay", Media.Num(Movie.SubDelay));
        }
        UpdateCc();
    }
    void AdjustDelay(double value)
    {
        Movie.SubDelay = Math.Round(Math.Clamp(Movie.SubDelay + value, -60, 60), 1);
        loadedDelay = Movie.SubDelay;
        Db.Save(Movie);
        delayValue.Text = Movie.SubDelay.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "초";
        engine?.Set("sub-delay", Media.Num(Movie.SubDelay));
    }
    void GenerateDialog()
    {
        if (Jobs.Busy)
        {
            ShowMessage("진행 중인 자막 작업을 마친 후에 시작하세요.");
            return;
        }
        if (!GuardEditor())
            return;
        if (engine != null)
            engine.Paused = true;
        if (loadedPath == Movie.Subtitle && !dirty)
            LoadSelected();
        var w = new Sheet(this, "자동 자막 만들기", 486);
        var language = Combo(Speech.LanguageLabels, Math.Max(0, Array.IndexOf(Speech.Languages, Pref.Lang)));
        var mode = Combo(cues.Count > 0 ? ["영상 전체 음성 인식", "현재 위치부터 1분만 시험", "현재 자막을 한국어로 번역"] : ["영상 전체 음성 인식", "현재 위치부터 1분만 시험"]);
        var trans = Check("한국어로 번역하고 원문도 보관", Pref.TranslateKorean);
        var detect = Check("말소리 구간만 인식", Pref.Vad);
        var cpu = Check("CPU만 사용", Pref.Cpu);
        w.Body.Put(Field("작업 범위", mode));
        w.Body.Put(Field("원본 언어", language).Space(0, 15));
        var streams = Combo(audioIds.Count > 0 ? audioChoices.Items.Cast<string>().ToArray() : ["기본 오디오"], Math.Max(0, audioChoices.SelectedIndex));
        var chooseAudio = w.Body.Put(Field("인식할 음성 트랙", streams).Space(0, 15));
        w.Body.Put(trans.Space(0, 19));
        w.Body.Put(detect.Space(0, 15));
        w.Body.Put(cpu.Space(0, 15));
        var hint = w.Body.Put(Txt("", 13, Soft, false, true).Space(0, 18, 0, 0));
        hint.LineHeight = 20;
        void Options()
        {
            bool valid = Speech.Languages[language.SelectedIndex] is "ja" or "en" or "zh";
            trans.IsEnabled = valid && mode.SelectedIndex != 2;
            if (mode.SelectedIndex == 2)
                trans.IsChecked = true;
            detect.IsEnabled = mode.SelectedIndex != 2;
            chooseAudio.ShowIf(audioIds.Count > 1 && mode.SelectedIndex != 2);
            hint.Text = valid ? "모든 처리는 이 PC에서 이루어집니다. 작업 중 라이브러리로 돌아가도 계속 진행됩니다. 기존 자막은 유지됩니다." : "원어 자막을 만듭니다. 한국어 번역을 원하시면 원본 언어를 일본어, 영어, 중국어 중 하나로 지정하세요.";
        }
        language.SelectionChanged += (_, _) => Options();
        mode.SelectionChanged += (_, _) => Options();
        Options();
        w.Option("취소");
        w.Option("시작", () =>
        {
            string lang = Speech.Languages[language.SelectedIndex];
            if (mode.SelectedIndex == 2 && lang is not ("ja" or "en" or "zh"))
            {
                w.Warn("번역할 자막의 원본 언어를 지정해 주세요.");
                return;
            }
            w.Finish();
        }, true);
        if (w.ShowDialog() != true)
            return;
        Pref.Lang = Speech.Languages[language.SelectedIndex];
        Pref.Cpu = cpu.IsChecked == true;
        Pref.TranslateKorean = trans.IsChecked == true;
        Pref.Vad = detect.IsChecked == true;
        Db.SaveSettings();
        bool shortTest = mode.SelectedIndex == 1;
        bool translateOnly = mode.SelectedIndex == 2;
        var job = new SpeechJob(Movie.FilePath, Pref.Lang, Pref.Cpu, shortTest ? engine?.Time ?? 0 : 0, shortTest ? 60 : 0, Pref.Vad, translateOnly ? cues.ToArray() : null, Math.Max(0, streams.SelectedIndex));
        _ = Jobs.Start(Movie, job, translateOnly || trans.IsEnabled && Pref.TranslateKorean);
    }
    void OnProgress()
    {
        convert.IsEnabled = !Jobs.Busy;
        cancelTask.ShowIf(Jobs.Applies(Movie));
        jobbar.ShowIf(Jobs.Applies(Movie));
        jobbar.Value = Jobs.Percent;
        if (Jobs.Busy)
            ShowMessage(Jobs.Applies(Movie) ? Jobs.Label : "다른 영상의 자막을 처리하고 있습니다.");
    }
    void OnCompleted(Movie finished, string message)
    {
        if (finished.Key != Movie.Key)
        {
            ShowMessage("");
            return;
        }
        if (dirty)
        {
            Movie.Subtitle = loadedPath;
            Movie.SubDelay = loadedDelay;
            Movie.SubHidden = loadedHidden;
            Db.Save(Movie);
            RefreshTracks();
            ShowMessage(message + " 편집 중인 자막은 유지했습니다.");
            return;
        }
        if (editorLoaded)
        {
            RefreshTracks();
            LoadSelected();
        }
        ApplyTrack();
        ShowMessage(message);
        Tell("자막 작업 종료");
    }
}

