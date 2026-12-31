using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Automation;
using System.Windows.Shapes;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Diagnostics;
using ShapePath = System.Windows.Shapes.Path;

namespace MoaPlay;

public static class Ui
{
    public const string Bg = "#0F1218", Bar = "#151920", Card = "#191E27", Surface = "#1E242E", Line = "#303745", White = "#F1F5FA", Soft = "#ABB5C4", Dim = "#858FA1", Green = "#68E3BA", Deep = "#163C34", Amber = "#FFCB65", Rose = "#FF999D";
    static readonly Dictionary<string, SolidColorBrush> colors = new();
    public static SolidColorBrush Paint(string hex)
    {
        if (!colors.TryGetValue(hex, out var b))
        {
            b = new((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            colors[hex] = b;
        }
        return b;
    }
    public static T Space<T>(this T element, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement
    {
        element.Margin = new(l, t, r, b);
        return element;
    }
    public static T At<T>(this T element, HorizontalAlignment h, VerticalAlignment v = VerticalAlignment.Center) where T : FrameworkElement
    {
        element.HorizontalAlignment = h;
        element.VerticalAlignment = v;
        return element;
    }
    public static T Hint<T>(this T element, string text) where T : FrameworkElement
    {
        element.ToolTip = text;
        AutomationProperties.SetName(element, text);
        ToolTipService.SetInitialShowDelay(element, 500);
        return element;
    }
    public static void ShowIf(this UIElement element, bool show) => element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    public static T Put<T>(this Panel panel, T element, int col = 0, int row = 0, int span = 1) where T : UIElement
    {
        Grid.SetColumn(element, col);
        Grid.SetRow(element, row);
        Grid.SetColumnSpan(element, span);
        panel.Children.Add(element);
        return element;
    }
    public static T DockAt<T>(this DockPanel dock, T element, Dock side = Dock.Top) where T : UIElement
    {
        DockPanel.SetDock(element, side);
        dock.Children.Add(element);
        return element;
    }
    public static Grid GridOf(string cols = "*", string rows = "*")
    {
        static GridLength Length(string p) => p == "a" ? GridLength.Auto : p.EndsWith('*') ? new GridLength(p == "*" ? 1 : double.Parse(p[..^1], CultureInfo.InvariantCulture), GridUnitType.Star) : new(double.Parse(p, CultureInfo.InvariantCulture));
        Grid g = new();
        foreach (var c in cols.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            g.ColumnDefinitions.Add(new()
            {
                Width = Length(c)
            });
        foreach (var r in rows.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            g.RowDefinitions.Add(new()
            {
                Height = Length(r)
            });
        return g;
    }
    public static StackPanel Row(params UIElement[] children)
    {
        StackPanel s = new()
        {
            Orientation = Orientation.Horizontal
        };
        foreach (var el in children)
            s.Children.Add(el);
        return s;
    }
    public static StackPanel Col(params UIElement[] children)
    {
        StackPanel s = new();
        foreach (var el in children)
            s.Children.Add(el);
        return s;
    }
    public static Border Box(UIElement? content, string background = Card, double radius = 10, string? stroke = null, double pad = 0)
        => new()
        {
            Background = Paint(background),
            CornerRadius = new(radius),
            BorderBrush = stroke == null ? null : Paint(stroke),
            BorderThickness = new(stroke == null ? 0 : 1),
            Padding = new(pad),
            Child = content
        };
    public static TextBlock Txt(string text, double size = 14, string color = White, bool strong = false, bool wrap = false)
        => new()
        {
            Text = text,
            Foreground = Paint(color),
            FontSize = size,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
    public static TextBlock Head(string text, double size = 23)
    {
        var t = Txt(text, size);
        t.FontWeight = FontWeights.Bold;
        return t;
    }
    public static Border Rule() => new() { Height = 1, Background = Paint(Line) };
    public static ScrollViewer Scroll(UIElement child) => new() { Content = child, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false, PanningMode = PanningMode.VerticalOnly };
    public static Border Badge(string text, string color = White, string back = "#B20B0E13")
    {
        var badge = Box(Txt(text, 11.5, color, true), back, 5);
        badge.Padding = new(6, 3, 6, 3);
        return badge;
    }
    // 24-unit stroke icons. The same shapes are used for compact and large controls.
    static readonly Dictionary<string, string> icons = new()
    {
        ["play"] = "M7,4 L20,12 7,20 Z",
        ["playlist"] = "M3,5 H20 M3,10 H14 M3,15 H10 M14,14 L21,18 L14,22 Z",
        ["copies"] = "M8,8 H21 V21 H8 Z M4,16 H3 V3 H16 V4",
        ["pause"] = "M7,5 H10 V19 H7 Z M14,5 H17 V19 H14 Z",
        ["library"] = "M3,6 Q3,4 5,4 H19 Q21,4 21,6 V18 Q21,20 19,20 H5 Q3,20 3,18 Z M10,9 L15,12 10,15 Z",
        ["grid"] = "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z",
        ["list"] = "M3,5 H5 M9,5 H21 M3,12 H5 M9,12 H21 M3,19 H5 M9,19 H21",
        ["clock"] = "M12,3 A9,9 0 1 0 21,12 A9,9 0 0 0 12,3 M12,7 V12 L15,14",
        ["power"] = "M12,2 V12 M6.4,5.3 A9,9 0 1 0 17.6,5.3",
        ["new"] = "M21,12 A9,9 0 1 1 12,3 M17,5 H23 M20,2 V8",
        ["heart"] = "M12,20 C10,18 3,14 3,8.5 Q3,4 7.5,4 Q10,4 12,7 Q14,4 16.5,4 Q21,4 21,8.5 C21,14 14,18 12,20 Z",
        ["star"] = "M12,2.5 L15,8.8 22,9.6 17,14.3 18.3,21.2 12,17.8 5.7,21.2 7,14.3 2,9.6 9,8.8 Z",
        ["cc"] = "M2,6 Q2,4 4,4 H20 Q22,4 22,6 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M6,11 H8 M11,11 H18 M6,15 H13 M16,15 H18",
        ["person"] = "M12,3 A4,4 0 1 0 16,7 A4,4 0 0 0 12,3 M4,21 Q4,14 12,14 Q20,14 20,21",
        ["tag"] = "M3,4 V12 L12,21 Q13,22 14,21 L21,14 Q22,13 21,12 L12,3 H4 Q3,3 3,4 Z M8,7 A1,1 0 1 0 9,8 A1,1 0 0 0 8,7",
        ["folder"] = "M2,6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M3,10 H21",
        ["plus"] = "M5,12 H19 M12,5 V19",
        ["minus"] = "M5,12 H19",
        ["x"] = "M6,6 L18,18 M6,18 L18,6",
        ["left"] = "M15,5 L8,12 15,19",
        ["right"] = "M9,5 L16,12 9,19",
        ["back"] = "M20,12 H4 M11,5 L4,12 11,19",
        ["down"] = "M5,9 L12,16 19,9",
        ["close"] = "M5,5 L19,19 M19,5 L5,19",
        ["max"] = "M5,5 H19 V19 H5 Z",
        ["restore"] = "M8,8 V4 H20 V16 H16 M4,8 H16 V20 H4 Z",
        ["search"] = "M18,10.5 A7.5,7.5 0 1 1 3,10.5 A7.5,7.5 0 1 1 18,10.5 M16,16 L21,21",
        ["filter"] = "M3,6 H7 M11,6 H21 M3,12 H13 M17,12 H21 M3,18 H7 M11,18 H21 M9,4 A2,2 0 1 1 9,8 A2,2 0 1 1 9,4 M15,10 A2,2 0 1 1 15,14 A2,2 0 1 1 15,10 M9,16 A2,2 0 1 1 9,20 A2,2 0 1 1 9,16",
        ["download"] = "M12,3 V15 M7,10 L12,15 17,10 M3,15 V20 H21 V15",
        ["import"] = "M4,7 C4,2 20,2 20,7 V17 C20,22 4,22 4,17 Z M4,7 C4,12 20,12 20,7 M4,12 C4,17 20,17 20,12",
        ["settings"] = "M10,2 H14 L15,5 17,6 20,5 22,9 20,11 V13 L22,15 20,19 17,18 15,19 14,22 H10 L9,19 7,18 4,19 2,15 4,13 V11 L2,9 4,5 7,6 9,5 Z M12,8.5 A3.5,3.5 0 1 1 12,15.5 A3.5,3.5 0 1 1 12,8.5",
        ["refresh"] = "M20,10 A8,8 0 1 0 19,17 M20,4 V10 H14",
        ["more"] = "M5,11 A1,1 0 1 1 5,13 A1,1 0 1 1 5,11 M12,11 A1,1 0 1 1 12,13 A1,1 0 1 1 12,11 M19,11 A1,1 0 1 1 19,13 A1,1 0 1 1 19,11",
        ["edit"] = "M4,16 L16,4 Q17,3 18,4 L20,6 Q21,7 20,8 L8,20 3,21 Z M14,6 L18,10",
        ["save"] = "M4,3 H16 L21,8 V21 H3 V3 Z M8,3 V9 H16 V3 M7,21 V14 H17 V21",
        ["check"] = "M4,12 L10,18 20,6",
        ["full"] = "M3,9 V3 H9 M15,3 H21 V9 M3,15 V21 H9 M15,21 H21 V15",
        ["shrink"] = "M3,9 H9 V3 M15,3 V9 H21 M3,15 H9 V21 M15,21 V15 H21",
        ["volume"] = "M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9 Q19,12 16,15 M19,6 Q24,12 19,18",
        ["mute"] = "M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9 L22,15 M22,9 L16,15",
        ["forward"] = "M3,6 L11,12 3,18 Z M13,6 L21,12 13,18 Z",
        ["rewind"] = "M21,6 L13,12 21,18 Z M11,6 L3,12 11,18 Z",
        ["info"] = "M12,3 A9,9 0 1 0 21,12 A9,9 0 0 0 12,3 M12,11 V16 M12,7.4 V7.6",
        ["alert"] = "M12,3 L22,20 H2 Z M12,9 V13 M12,16 V16.2",
        ["spark"] = "M10,3 Q10,12 2,12 Q10,12 10,21 Q10,12 18,12 Q10,12 10,3 Z M19,2 V8 M16,5 H22",
        ["panel"] = "M3,4 H21 V20 H3 Z M14,4 V20",
        ["eye"] = "M2,12 Q12,-2 22,12 Q12,26 2,12 Z M12,9 A3,3 0 1 1 12,15 A3,3 0 1 1 12,9",
        ["help"] = "M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 M9,9 C9.4,5.5 15.3,5.9 15,9 C15,11.2 12,11.1 12,13.8 M12,16.6 L12,16.8",
        ["bookmark"] = "M6,4 Q6,3 7,3 H17 Q18,3 18,4 V21 L12,17 L6,21 Z",
        ["bookmarklist"] = "M3,5 H10 M3,10 H10 M3,15 H9 M3,20 H18 M14,4 H21 V15 L17.5,12.5 L14,15 Z",
        ["loop"] = "M3,11 V9 A4,4 0 0 1 7,5 H20 M16,1 L20,5 L16,9 M21,13 V15 A4,4 0 0 1 17,19 H4 M8,15 L4,19 L8,23",
        ["prevframe"] = "M5,5 V19 M19,5 L9,12 19,19 Z",
        ["nextframe"] = "M19,5 V19 M5,5 L15,12 5,19 Z",
        ["history"] = "M3,4 V10 H9 M3,10 C4.2,5.9 7.3,3 12,3 A9,9 0 1 1 4,16 M12,7 V12 L16,14",
        ["trash"] = "M4,6 H20 M9,6 V3 H15 V6 M6,6 L7,21 H17 L18,6 M10,10 V17 M14,10 V17"
    };
    static readonly Dictionary<string, Geometry> iconShapes = new(StringComparer.Ordinal);
    static Geometry ShapeForIcon(string name)
    {
        if (!iconShapes.TryGetValue(name, out var value))
        {
            value = Geometry.Parse(icons[name]);
            value.Freeze();
            iconShapes.Add(name, value);
        }
        return value;
    }
    public static Viewbox Icon(string name, double size = 18, string color = Soft, bool fill = false)
    {
        var c = new Canvas { Width = 24, Height = 24 };
        var brush = Paint(color);
        c.Children.Add(new ShapePath
        {
            Data = ShapeForIcon(name),
            Stroke = brush,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Fill = fill || name is "play" or "pause" or "more" ? brush : null,
            StrokeThickness = name == "star" ? 1.7 : 1.85
        });
        return new()
        {
            Width = size,
            Height = size,
            Child = c,
            VerticalAlignment = VerticalAlignment.Center
        };
    }
    public static Viewbox Logo(double size = 33)
    {
        var c = new Canvas { Width = 40, Height = 40 };
        c.Children.Add(new ShapePath
        {
            Data = Geometry.Parse("M5,10 Q5,1 13,5 L34,16 Q41,20 34,24 L13,35 Q5,39 5,30 Z"),
            Fill = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#79F3CD"), (Color)ColorConverter.ConvertFromString("#34BBAC"), 55)
        });
        c.Children.Add(new ShapePath { Data = Geometry.Parse("M5,15 L14,20 5,25 Z M16,13 L28,20 16,27 Z"), Fill = Paint(Bar) });
        return new Viewbox { Child = c, Width = size, Height = size };
    }
    public static Button Btn(object content, Action? click = null, string style = "", double? width = null, double height = 38)
    {
        var b = new Button { Content = content, Height = height };
        if (width.HasValue)
            b.Width = width.Value;
        if (height <= 30) b.Padding = new(9, 1, 9, 2);
        if (style is "primary" or "ghost" or "active" or "danger" or "chip")
        {
            b.BorderThickness = new(0);
            (string bg, string fg) = style switch
            {
                "primary" => (Green, "#09251F"),
                "active" => (Deep, Green),
                "danger" => ("#45272D", Rose),
                "chip" => ("#26303B", Soft),
                _ => ("Transparent", Soft)
            };
            b.Background = Paint(bg);
            b.Foreground = Paint(fg);
        }
        if (click != null)
            b.Click += (_, _) => click();
        return b;
    }
    public static Button ActionBtn(string icon, string text, Action? click, string style = "", double height = 38)
    {
        string color = style switch
        {
            "primary" => "#0B2F25",
            "active" => Green,
            "danger" => Rose,
            "ghost" => Soft,
            _ => White
        };
        return Btn(Row(Icon(icon, 17, color).Space(0, 0, 7), Txt(text, 14, color, true)), click, style, null, height).Hint(text);
    }
    public static Button IconBtn(string name, string tip, Action? action = null, double size = 34, string color = Soft, double iconSize = 18, bool fill = false)
    {
        var b = Btn(Icon(name, iconSize, color, fill), action, "ghost", size, size).Hint(tip);
        b.Padding = new(0);
        return b;
    }
    public static ComboBox Combo(string[] labels, int index = 0, double width = double.NaN) => new() { ItemsSource = labels, SelectedIndex = Math.Clamp(index, 0, labels.Length - 1), Width = width };
    public static CheckBox Check(string title, bool value) => new() { Content = title, IsChecked = value, VerticalAlignment = VerticalAlignment.Center };
    public static TextBox Input(string initial = "", double height = 38) => new() { Text = initial, Height = height, VerticalContentAlignment = VerticalAlignment.Center };
    public static Grid Placeholder(this TextBox field, string text, bool search = false)
    {
        var g = GridOf();
        g.Put(field);
        if (search)
        {
            field.Padding = new(39, 8, 36, 8);
            var icon = g.Put(Icon("search", 18, Dim).Space(13).At(HorizontalAlignment.Left));
            icon.IsHitTestVisible = false;
        }
        var t = g.Put(Txt(text, 14, Dim).Space(search ? 40 : 13, 0, 10));
        t.IsHitTestVisible = false;
        t.ShowIf(field.Text.Length == 0);
        field.TextChanged += (_, _) => t.ShowIf(field.Text.Length == 0);
        AutomationProperties.SetName(field, text);
        return g;
    }
    public static StackPanel Field(string label, UIElement content) => Col(Txt(label, 13, Soft, true).Space(0, 0, 0, 7), content);
    public static void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex) { Paths.Log("clipboard", ex); }
    }
    public static void Reveal(string file)
    {
        if (!File.Exists(file) && !Directory.Exists(file))
            return;
        var p = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        p.Arguments = (File.Exists(file) ? "/select," : "") + "\"" + file + "\"";
        Process.Start(p);
    }
}

