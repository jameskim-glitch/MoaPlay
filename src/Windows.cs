using System.Windows;
using System.Windows.Shell;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using System.ComponentModel;
using System.Runtime.InteropServices;
using static MoaPlay.Ui;

namespace MoaPlay;

public class FrameWindow : Window
{
    protected readonly Grid Frame = GridOf("*", "a *");
    protected readonly Border Caption;
    protected readonly Grid Header;
    protected readonly Grid Stage = new();
    protected readonly Grid HeaderContent = new();
    protected readonly StackPanel SystemButtons = Row();
    protected bool IsTheater;
    WindowState previousState;
    FrameWindow? prompt;
    internal bool HasPrompt => prompt != null;
    bool accepted;

    internal void BringBack()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = previousState;
        if (prompt != null)
            prompt.BringBack();
        else if (IsVisible && ShowActivated)
            Activate();
    }

    // WPF ShowDialog disables every top-level window on the dispatcher. A
    // decision here concerns only its immediate owner. Leave the other windows
    // and the owner's native minimize, restore and move controls available.
    internal bool ShowForm()
    {
        if (PrivacyScreen.Hidden) return false;
        if (Owner is not FrameWindow parent)
            throw new InvalidOperationException("대상 창이 필요합니다.");
        if (parent.prompt != null) { parent.BringBack(); return false; }
        var loop = new DispatcherFrame();
        bool wasEnabled = parent.Stage.IsEnabled, header = parent.HeaderContent.IsEnabled;
        void Release(object? sender, EventArgs args)
        {
            Closed -= Release;
            if (parent.prompt == this)
            {
                parent.prompt = null;
                parent.Stage.IsEnabled = wasEnabled;
                parent.HeaderContent.IsEnabled = header;
            }
            loop.Continue = false;
        }
        parent.prompt = this;
        parent.Stage.IsEnabled = parent.HeaderContent.IsEnabled = false;
        Closed += Release;
        try
        {
            Show();
            if (IsVisible) Dispatcher.PushFrame(loop);
            return accepted;
        }
        finally { Release(null, EventArgs.Empty); }
    }
    protected void AcceptForm() { accepted = true; Close(); }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (prompt != null && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            prompt.BringBack();
            return;
        }
        base.OnClosing(e);
    }
    protected FrameWindow(string title, bool dialog = false)
    {
        Title = title;
        PreviewKeyDown += PrivacyScreen.KeyDownPreview;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        FontFamily = (FontFamily)Application.Current.FindResource("AppFont");
        ResizeMode = dialog ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowStartupLocation = dialog ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(dialog ? 0 : 6), CornerRadius = new(0), UseAeroCaptionButtons = false });
        Header = GridOf("* a");
        Caption = Box(Header, Bar, 0);
        Caption.Height = dialog ? 54 : 41;
        Header.Put(HeaderContent);
        Header.Put(SystemButtons, 1);
        Header.Background = Paint("Transparent");
        Header.MouseLeftButtonDown += (_, e) =>
        {
            if (IsTheater || e.Handled || e.LeftButton != MouseButtonState.Pressed)
                return;
            if (e.ClickCount >= 2 && !dialog)
            {
                ToggleMaximize();
                return;
            }
            try
            {
                DragMove();
            }
            catch (InvalidOperationException) { }
        };
        Button SystemButton(string name, string tooltip, Action act)
        {
            var b = IconBtn(name, tooltip, act, 32, Soft, 16);
            b.Width = 42;
            SystemButtons.Put(b);
            return b;
        }
        if (!dialog)
        {
            SystemButton("minus", "최소화", () => WindowState = WindowState.Minimized);
            var maximize = SystemButton("max", "최대화 / 복원", ToggleMaximize);
            StateChanged += (_, _) =>
            {
                if (WindowState != WindowState.Minimized) previousState = WindowState;
                maximize.Content = Ui.Icon(WindowState == WindowState.Maximized ? "restore" : "max", 16);
                SetMargin();
            };
            Loaded += (_, _) => { if (WindowState != WindowState.Minimized) previousState = WindowState; };
        }
        var close = SystemButton("close", "닫기", Close);
        close.MouseEnter += (_, _) => close.Background = Paint("#972E42");
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        SystemButtons.VerticalAlignment = VerticalAlignment.Center;
        SystemButtons.Margin = new(0, 0, 6, 0);
        Frame.Put(Caption);
        Frame.Put(Stage, 0, 1);
        Content = Frame;
        if (dialog)
        {
            HeaderContent.Put(Head(title, 18).Space(23, 0, 0, 0));
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled && !HasPrompt) { Close(); e.Handled = true; } };
            ShowInTaskbar = false;
        }
    }
    protected void SetMargin() => Frame.Margin = new(WindowState == WindowState.Maximized && !IsTheater ? 7 : 0);
    void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
}
public sealed class Sheet : FrameWindow
{
    public readonly StackPanel Body = Col();
    public readonly StackPanel Commands = Row();
    public readonly TextBlock Warning = Txt("", 13, Rose, false, true);
    public Sheet(Window parent, string title, double width = 510) : base(title, true)
    {
        Owner = parent;
#if AUDIT
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT")))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -8400;
            Top = -8000;
            ShowActivated = false;
        }
#endif
        Width = width;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(430, SystemParameters.WorkArea.Height - 48);
        Background = Paint(Bar);
        var content = Stage.Put(GridOf("*", "a a a"));
        content.Background = Paint(Bar);
        var scroll = content.Put(Scroll(Body));
        scroll.MaxHeight = MaxHeight - 190;
        Body.Margin = new(23, 12, 23, 15);
        Warning.Margin = new(23, 3, 23, 9);
        Warning.Visibility = Visibility.Collapsed;
        content.Put(Warning, 0, 1);
        Commands.HorizontalAlignment = HorizontalAlignment.Right;
        Commands.Margin = new(23, 8, 23, 21);
        content.Put(Commands, 0, 2);
    }
    public Button Option(string name, Action? action = null, bool primary = false, string? style = null)
    {
        return Commands.Put(Btn(name, action ?? Close, style ?? (primary ? "primary" : ""), null, 38).Space(8));
    }
    public void Warn(string text)
    {
        Warning.Text = text;
        Warning.ShowIf(text != "");
    }
    public void Finish() => AcceptForm();
    public static bool Confirm(Window owner, string title, string text, string accept = "확인", bool danger = false)
    {
        var w = new Sheet(owner, title, 468);
        var p = w.Body.Put(Txt(text, 15, Soft, false, true));
        p.LineHeight = 23;
        w.Option("취소");
        w.Option(accept, w.Finish, true, danger ? "danger" : null);
        return w.ShowForm() == true;
    }
    public static void Info(Window owner, string title, string text)
    {
        var w = new Sheet(owner, title, 466);
        var t = w.Body.Put(Txt(text, 15, Soft, false, true));
        t.LineHeight = 23;
        w.Option("확인", null, true).IsDefault = true;
        w.ShowForm();
    }
}
public class Stars : StackPanel
{
    public int Value
    {
        get; private set;
    }
    readonly List<Button> elements = [];
    readonly double unit; readonly Action<int> changed;
    public Stars(int value, Action<int> action, double size = 20)
    {
        unit = size;
        Value = value;
        changed = action;
        Orientation = Orientation.Horizontal;
        for (int i = 1; i <= 5; i++)
        {
            int x = i;
            var b = IconBtn("star", $"{i}점  ·  같은 별 다시 눌러 해제", () => Set(x), size, Dim, size - 3);
            b.MouseEnter += (_, _) => Draw(x);
            elements.Add(b);
            Children.Add(b);
        }
        MouseLeave += (_, _) => Draw(Value);
        Draw(value);
    }
    internal void Sync(int n)
    {
        if (Value == n) return;
        Value = n;
        Draw(n);
    }
    void Set(int n)
    {
        Value = Value == n ? 0 : n;
        Draw(Value);
        changed(Value);
    }
    void Draw(int n)
    {
        for (int i = 0; i < elements.Count; i++)
            elements[i].Content = Ui.Icon("star", unit - 3, i < n ? Amber : "#5B677B", i < n);
    }
}

public static class Editing
{
    public static bool Metadata(Window owner, Library db, Movie movie)
    {
        var w = new Sheet(owner, "영상 정보 편집", 565);
        string initialTitle = movie.DisplayTitle, initialCode = movie.Code, initialStudio = movie.DisplayStudio, initialPlot = movie.DisplayPlot;
        string[] initialCast = movie.CastNames;
        var title = Input(initialTitle);
        var code = Input(initialCode);
        var studio = Input(initialStudio);
        string initialRelease = movie.CatalogDate;
        var released = Input(initialRelease);
        released.MaxLength = 10;
        var actors = Input(string.Join(", ", initialCast));
        var description = Input(initialPlot, 88);
        description.AcceptsReturn = true;
        description.TextWrapping = TextWrapping.Wrap;
        description.VerticalContentAlignment = VerticalAlignment.Top;
        description.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        description.Padding = new Thickness(11, 8, 11, 8);
        var initialTags = movie.TagNames;
        var tags = Input(string.Join(", ", initialTags));
        w.Body.Put(Field("제목", title));
        var two = w.Body.Put(GridOf("* *").Space(0, 15));
        two.Put(Field("품번", code).Space(0, 0, 7));
        two.Put(Field("제작사", studio).Space(7), 1);
        w.Body.Put(Field("배우", actors.Placeholder("배우 이름을 쉼표로 구분")).Space(0, 15));
        w.Body.Put(Field("태그", tags.Placeholder("예: 여행, 다큐멘터리")).Space(0, 15));
        if (movie.GenreGroups().Any())
            w.Body.Put(Txt("FANZA 장르도 포함됩니다. 지운 장르는 이 영상에서만 숨기며, 작품 정보에서 복원할 수 있습니다.", 12.5, Soft, false, true).Space(0, 8));
        var choices = w.Body.Put(new WrapPanel().Space(0, 8));
        foreach (string label in db.Items.SelectMany(x => x.TagNames).GroupBy(s => s, GenreTerms.TagEquality).OrderByDescending(g => g.Count()).Take(10).Select(g => g.Key))
        {
            var btn = Btn("# " + label, () =>
            {
                var all = Times.Names(tags.Text).ToList();
                if (!all.Remove(label))
                    all.Add(label);
                tags.Text = string.Join(", ", all);
            }, "chip", null, 27);
            btn.FontSize = 12;
            btn.Padding = new(9, 4, 9, 4);
            btn.MaxWidth = 145;
            choices.Put(btn.Space(0, 0, 6, 6));
        }
        w.Body.Put(Field("영상 소개", description.Placeholder("직접 입력하면 조회한 소개보다 먼저 표시합니다")).Space(0, 10));
        var ratings = w.Body.Put(GridOf("* a").Space(0, 13));
        var stars = new Stars(movie.Rating, _ => { }, 29);
        ratings.Put(Field("내 별점", stars));
        var favorite = ratings.Put(Check("즐겨찾기", movie.Favorite).Space(0, 20), 1);
        w.Body.Put(Rule().Space(0, 18, 0, 13));
        w.Body.Put(Txt(movie.FilePath, 12.5, Dim, false, true));
        w.Body.Put(Field("출시일  ·  연도 또는 날짜", released.Placeholder("2026 또는 2026-01-31")).Space(0, 14));
        w.Option("취소");
        w.Option("저장", () =>
        {
            if (released.Text.Trim() != initialRelease && released.Text.Trim() != "" && AdvancedRules.ParseDate(released.Text.Trim(), false) == null)
            { w.Warn("출시일을 연도 또는 연-월-일로 입력하세요."); return; }
            if (title.Text.Trim() == "")
            {
                w.Warn("제목을 입력하세요.");
                return;
            }
            var cast = Times.Names(actors.Text);
            bool changedCode = initialCode != code.Text.Trim();
            bool modified = released.Text.Trim() != initialRelease || initialTitle != title.Text.Trim() || changedCode || initialStudio != studio.Text.Trim() || initialPlot != description.Text.Trim() ||
                          !initialCast.SequenceEqual(cast) || !initialTags.SequenceEqual(Times.Names(tags.Text));
            var copy = movie.Copy();
            copy.Edited |= modified;
            if (modified)
            {
                if (initialTitle != title.Text.Trim())
                {
                    copy.Title = title.Text.Trim();
                    copy.TitleFixed = true;
                }
                if (!initialTags.SequenceEqual(Times.Names(tags.Text)))
                    copy.EditTags(Times.Names(tags.Text), initialTags);
                if (changedCode)
                {
                    var parsed = ProductIds.Input(code.Text);
                    if (copy.Online != null && (parsed == null || !ProductIds.Matches(parsed, copy.Online.ProductId)))
                        copy.DropInfo();
                    copy.Code = parsed?.Text ?? code.Text.Trim();
                    copy.CodeFixed = true;
                    copy.MatchNote = "";
                }
                if (initialRelease != released.Text.Trim()) copy.ReleaseDate = released.Text.Trim();
                if (initialStudio != studio.Text.Trim())
                    copy.Studio = studio.Text.Trim();
                if (initialPlot != description.Text.Trim())
                    copy.Description = description.Text.Trim();
                if (!initialCast.SequenceEqual(cast))
                    copy.EditCast(cast, initialCast);
            }
            copy.Rated |= movie.Rating != stars.Value;
            copy.Rating = stars.Value;
            copy.Favorite = favorite.IsChecked == true;
            try
            {
                db.Save(copy);
            }
            catch (Exception e) { w.Warn("저장하지 못했습니다. " + e.Message); return; }
            movie.Title = copy.Title;
            if (movie.Online != copy.Online)
                movie.InvalidateCover();
            movie.CopyInfo(copy);
            movie.Studio = copy.Studio;
            movie.ReleaseDate = copy.ReleaseDate;
            movie.Edited = copy.Edited;
            movie.Actors = copy.Actors;
            movie.Tags = copy.Tags;
            movie.Rating = copy.Rating;
            movie.Rated = copy.Rated;
            movie.Favorite = copy.Favorite;
            w.Finish();
        }, true);
        return w.ShowForm() == true;
    }
}

