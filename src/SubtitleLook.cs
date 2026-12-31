using System.Windows.Controls;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record SubtitleLook(string Font = "Malgun Gothic", int Size = 40, string Color = "#FFFFFF",
    double Outline = 2.2, int Opacity = 0, int Position = 100, int Secondary = 0, bool Bold = false, string Edge = "#000000")
{
    internal static bool ValidColor(string value) => value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);
    internal bool Valid => ValidColor(Color) && ValidColor(Edge) && !string.IsNullOrWhiteSpace(Font) && Font.Length <= 120 &&
        Size is >= 15 and <= 96 && Outline is >= 0 and <= 10 && Opacity is >= 0 and <= 100 &&
        Position is >= 0 and <= 100 && Secondary is >= 0 and <= 100;

    internal bool Apply(Player player)
    {
        if (!Valid) return false;
        int a = (int)Math.Round(255 * Opacity / 100d);
        return player.Set("sub-font", Font) & player.Set("sub-font-size", Media.Num(Size)) &
            player.Set("sub-color", Color) & player.Set("sub-outline-size", Media.Num(Outline)) &
            player.Set("sub-outline-color", Edge) & player.Set("sub-bold", Bold ? "yes" : "no") &
            player.Set("sub-back-color", $"#{a:X2}000000") &
            player.Set("sub-border-style", a > 0 ? "background-box" : "outline-and-shadow") &
            player.Set("sub-pos", Media.Num(Position)) & player.Set("secondary-sub-pos", Media.Num(Secondary));
    }
}

public partial class Viewer
{
    bool dual;
    string? SecondPath()
    {
        var source = Movie.Tracks.FirstOrDefault(t => t.File == Movie.Subtitle)?.SourceFile;
        return source ?? Movie.Tracks.LastOrDefault(t => t.SourceFile == Movie.Subtitle && File.Exists(t.File))?.File;
    }
    internal void ToggleDual()
    {
        if (engine?.Loaded != true) return;
        if (!dual && !File.Exists(SecondPath()))
        { Tell("원문과 연결된 한국어 번역 자막을 선택하세요."); return; }
        dual = !dual;
        if (dual && Movie.SubHidden) { Movie.SubHidden = loadedHidden = false; Db.Save(Movie); }
        ApplyTrack();
        Tell(dual ? "이중 자막 켬   ·   원문과 번역" : "이중 자막 끔");
    }
    void ShowSecond()
    {
        if (engine?.Loaded != true) return;
        engine.Set("secondary-sid", "no");
        if (!dual) return;
        var path = SecondPath();
        if (!File.Exists(path) || !engine.AddSecond(path, Movie.SubDelay))
        { dual = false; ShowMessage("이중 자막을 열 수 없습니다. 원문 연결을 확인하세요.", true); return; }
        engine.Set("secondary-sub-visibility", Movie.SubHidden ? "no" : "yes");
    }

    internal static Slider Adjuster(StackPanel panel, string title, double min, double max, double value, double step = 1)
    {
        var line = panel.Put(GridOf("128 * 66").Space(0, 12));
        line.Put(Txt(title, 13.5, Soft, true));
        var slider = line.Put(new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = step,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, SmallChange = step, LargeChange = step * 5 }, 1);
        var text = line.Put(Txt(Media.Num(value), 14, Green, true).Space(14), 2);
        slider.ValueChanged += (_, _) => text.Text = Media.Num(slider.Value);
        return slider;
    }

    internal void SubtitleSettings()
    {
        if (engine?.Loaded != true) return;
        var before = Db.Local<SubtitleLook>("subtitle-style") ?? new();
        var w = new Sheet(this, "자막 표시 설정", 604);
        var area = w.Body;
        area.Put(Txt("변경 사항을 재생 화면에 바로 표시합니다. 위치는 위쪽이 0, 아래쪽이 100입니다.",
            13, Soft, false, true)).LineHeight = 20;
        string[] fonts = Fonts.SystemFontFamilies.Select(f => f.Source).Where(f => f.Length <= 120)
            .Append(before.Font).Append("Malgun Gothic").Distinct().Order().ToArray();
        var font = Combo(fonts, Array.IndexOf(fonts, before.Font));
        var bold = Check("굵게", before.Bold);
        var row = area.Put(GridOf("* a").Space(0, 13));
        row.Put(Field("글꼴", font));
        row.Put(bold.Space(16, 18), 1);
        var colors = area.Put(GridOf("* * a").Space(0, 14));
        var ink = Input(before.Color);
        var edge = Input(before.Edge);
        ink.MaxLength = edge.MaxLength = 7;
        colors.Put(Field("글자 색상  #RRGGBB", ink).Space(0, 0, 7));
        colors.Put(Field("테두리 색상", edge).Space(0, 0, 7), 1);
        var swatches = colors.Put(Row().Space(4, 20), 2);
        foreach (string color in new[] { "#FFFFFF", "#FFDF65", "#8CF5DA", "#9ED4FF" })
        {
            var b = swatches.Put(Btn("", () => ink.Text = color, "chip", 29, 29).Space(3)).Hint("글자 색상 " + color);
            b.Background = Paint(color);
        }
        var size = Adjuster(area, "글자 크기", 15, 96, before.Size);
        var outline = Adjuster(area, "테두리 두께", 0, 10, before.Outline, .1);
        var opacity = Adjuster(area, "배경 불투명도 %", 0, 100, before.Opacity);
        var y = Adjuster(area, "기본 자막 위치", 0, 100, before.Position);
        var y2 = Adjuster(area, "두 번째 자막 위치", 0, 100, before.Secondary);
        var example = Txt("바다로 가는 기차입니다.", 19, White, false, true).Space(10, 9, 10, 9);
        var preview = area.Put(Box(example, Bar, 7, Line).Space(0, 16));
        area.Put(Txt("Alt+R로 원문과 번역을 함께 표시합니다. 자체 서식이 있는 자막은 일부 설정이 다르게 보일 수 있습니다.",
            12.5, Dim, false, true).Space(0, 12));
        SubtitleLook Read() => new((string)font.SelectedItem, (int)size.Value, ink.Text, outline.Value, (int)opacity.Value,
            (int)y.Value, (int)y2.Value, bold.IsChecked == true, edge.Text);
        bool Apply()
        {
            var look = Read();
            if (!look.Valid) { w.Warn("색상은 #과 여섯 자리 16진수로 입력하세요."); return false; }
            if (!look.Apply(engine)) { w.Warn("일부 설정을 적용하지 못했습니다."); return false; }
            w.Warn("");
            example.FontFamily = new FontFamily(look.Font);
            example.Foreground = Paint(look.Color);
            example.FontSize = Math.Clamp(look.Size * .5, 13, 38);
            example.FontWeight = look.Bold ? System.Windows.FontWeights.Bold : System.Windows.FontWeights.Normal;
            preview.Background = new SolidColorBrush(Color.FromRgb((byte)(52 * (1 - opacity.Value / 100)),
                (byte)(66 * (1 - opacity.Value / 100)), (byte)(85 * (1 - opacity.Value / 100))));
            return true;
        }
        foreach (var slider in new[] { size, outline, opacity, y, y2 }) slider.ValueChanged += (_, _) => Apply();
        font.SelectionChanged += (_, _) => Apply();
        ink.TextChanged += (_, _) => Apply();
        edge.TextChanged += (_, _) => Apply();
        bold.Click += (_, _) => Apply();
        w.Option("기본값", () =>
        {
            font.SelectedItem = "Malgun Gothic"; ink.Text = "#FFFFFF"; edge.Text = "#000000";
            size.Value = 40; outline.Value = 2.2; opacity.Value = 0; y.Value = 100; y2.Value = 0;
            bold.IsChecked = false; Apply();
        });
        w.Option("취소");
        w.Option("저장", () => { if (Apply()) { Db.PutLocal("subtitle-style", Read()); w.Finish(); } }, true);
        Apply();
        if (!w.ShowForm()) before.Apply(engine);
    }
}
