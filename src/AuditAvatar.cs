#if AUDIT
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static MoaPlay.Ui;
namespace MoaPlay;

public static partial class UiAudit
{
    // An original vector illustration for the profile UI fixtures. Never use a downloaded portrait for screenshots.
    static byte[] ExampleFace(int variant)
    {
        var canvas = new DrawingVisual();
        using (var d = canvas.RenderOpen())
        {
            string hair = variant switch
            {
                0 => "#262738",
                1 => "#402737",
                2 => "#773E32",
                _ => "#303945"
            };
            string skin = "#FFD4AC";
            string jacket = variant switch
            {
                0 => "#326F75",
                1 => "#775C9C",
                2 => "#AB5F39",
                _ => "#334985"
            };
            string sun = variant == 0 ? "#FFE7AB" : "#FFE4BF";
            string sky = variant switch
            {
                0 => "#7FB9B2",
                1 => "#D29EA7",
                2 => "#7998C3",
                _ => "#B1C776"
            };
            void Oval(string c, int x, int y, int wr, int hr) => d.DrawEllipse(Paint(c), null, new Point(x, y), wr, hr);
            void Shape(string color, string data) => d.DrawGeometry(Paint(color), null, Geometry.Parse(data));
            void Stroke(string color, double n, string data)
            {
                var pen = new Pen(Paint(color), n) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                d.DrawGeometry(null, pen, Geometry.Parse(data));
            }
            d.DrawRectangle(new LinearGradientBrush(Paint(sky).Color, Paint(sun).Color, 60), null, new Rect(0, 0, 400, 500));
            Oval("#5CFFFBE0", 139, 214, 195, 195);
            Shape("#62FFFBEA", "M324,46L328,58 340,62 328,66 324,79 320,66 308,62 320,58Z M52,293L55,302 64,305 55,308 52,317 49,308 39,305 49,302Z");
            Shape(hair, "M51,400 Q82,339 75,222 C61,67 163,21 264,57 C322,70 351,135 337,230 Q327,311 366,399 Q328,421 294,415 L92,423Z");
            Shape("#151B2A", "M99,180 Q68,364 127,408 H317 Q316,247 277,176Z");
            Shape(jacket, "M11,500 Q17,424 83,398 L158,369 H257 L329,398 Q380,416 392,500Z");
            Shape("#F6B992", "M161,285 H243 L249,379 Q225,431 200,432 Q160,407 153,376Z");
            Shape("#CF806D", "M161,305 L244,309 L245,349 Q180,353 161,318Z");
            Oval("#EEAF91", 109, 230, 20, 30);
            Oval("#EEAF91", 292, 230, 20, 30);
            Shape(skin, "M108,170 Q122,95 196,92 Q292,82 296,184 L286,246 Q274,306 220,329 Q170,350 119,267 Q113,247 108,170Z");
            Shape(hair, "M94,210 Q61,65 188,54 C292,25 343,104 308,229 C274,172 229,171 209,117 C201,145 168,161 135,175 Q113,190 108,244Z");
            Shape(hair, "M179,95 Q165,152 120,175 Q177,171 195,123 L190,157 Q235,127 220,100Z");
            Stroke("#394053", 5, "M113,113 Q151,62 214,68 M247,75 Q289,90 299,120");
            Stroke("#533438", 4, "M138,202 Q158,191 176,202 M222,201 Q240,190 263,199");
            Shape("#FFFAEF", "M137,223 Q154,204 177,221 Q158,235 137,223Z M222,220 Q243,204 262,222 Q241,234 222,220Z");
            Oval("#493032", 157, 220, 8, 9);
            Oval("#493032", 241, 219, 8, 9);
            Oval("#FFFEED", 159, 217, 2, 2);
            Oval("#FFFEED", 243, 216, 2, 2);
            Stroke("#412833", 3.5, "M133,217 Q148,219 151,214 Q163,210 177,220 M222,219 Q242,202 260,218 L266,217");
            if (variant >= 2)
            {
                d.DrawEllipse(Paint("#12ABCDEF"), new Pen(Paint("#2F3642"), 4), new Point(158, 222), 32, 25);
                d.DrawEllipse(Paint("#12ABCDEF"), new Pen(Paint("#2F3642"), 4), new Point(241, 222), 32, 25);
                Stroke("#2F3642", 4, "M190,220 Q201,217 209,220 M126,218 L103,205 M273,218 L296,203");
            }
            Stroke("#D68A71", 3, "M195,227 L189,251 Q194,256 199,254");
            Oval("#42EE887C", 151, 247, 16, 7);
            Oval("#42EE887C", 251, 247, 16, 7);
            Shape("#CE6261", "M175,276 Q187,271 195,273 Q205,269 224,274 Q198,306 175,276Z");
            Stroke("#923F46", 2.5, "M174,275 Q196,282 224,274");
            Oval("#FFE9A7", 105, 257, 6, 6);
            Oval("#FFE9A7", 296, 257, 6, 6);
            Stroke("#F3CA83", 2, "M105,256 V278 M296,256 V278");
            Oval("#FFF6D3", 105, 282, 5, 8);
            Oval("#FFF6D3", 296, 282, 5, 8);
            Shape("#FFF9E7", "M83,397 L150,361 L202,426 L252,360 L321,396 L253,499 H154Z");
            Shape(jacket, "M114,378 L176,500 H37 L73,409Z M281,379 L235,500 H379 L342,411Z");
            Shape("#27001532", "M114,378 L93,420 L130,427 L120,443 L168,500 L176,500Z M281,379 L307,416 L274,427 L287,441 L241,500 H234Z");
            Stroke("#D6A362", 3, "M156,370 Q190,414 246,368");
            Oval("#EAC378", 199, 393, 5, 6);
        }
        var pic = new RenderTargetBitmap(400, 500, 96, 96, PixelFormats.Pbgra32);
        pic.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pic));
        using var file = new MemoryStream();
        encoder.Save(file);
        return file.ToArray();
    }
}
#endif
