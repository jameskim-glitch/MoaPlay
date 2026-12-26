using System.Windows;
using System.Windows.Media;
using static MoaPlay.Ui;
namespace MoaPlay;

// Lightweight vector artwork for the empty library, drawn locally without sample media.
public class GalleryArt : FrameworkElement
{
    public GalleryArt()
    {
        Width = 360;
        Height = 188;
        HorizontalAlignment = HorizontalAlignment.Center;
    }
    protected override void OnRender(DrawingContext d)
    {
        static Color C(string s) => (Color)ColorConverter.ConvertFromString(s);
        static Brush Glow(string a, string b) => new LinearGradientBrush(C(a), C(b), 90);
        void CardAt(double x, double y, double angle, int idx)
        {
            d.PushTransform(new TranslateTransform(x, y));
            d.PushTransform(new RotateTransform(angle, 95, 59));
            d.DrawRoundedRectangle(Paint("#46000000"), null, new(0, 6, 190, 120), 14, 14);
            var box = new Rect(0, 0, 190, 116);
            d.PushClip(new RectangleGeometry(box, 13, 13));
            d.DrawRectangle(idx switch
            {
                0 => Glow("#694E86", "#BE7A9C"),
                1 => Glow("#374F90", "#F28F7B"),
                _ => Glow("#12504E", "#A7E5C2")
            }, null, box);
            var rand = new Random(30 + idx);
            for (int i = 0; i < 28; i++)
                d.DrawEllipse(Paint("#90FFFFFF"), null, new(rand.Next(1, 186), rand.Next(3, 58)), .65, .65);
            d.DrawEllipse(Paint(idx == 2 ? "#FCF6CB" : "#FFE6BA"), null, new(idx == 0 ? 36 : 141, 37), 17, 17);
            d.DrawGeometry(Paint(idx switch
            {
                0 => "#503D76",
                1 => "#392E61",
                _ => "#42928A"
            }), null, Geometry.Parse("M0,68 L15,54 22,59 52,32 79,62 105,40 130,59 147,44 170,60 190,47 V116 H0Z"));
            d.DrawGeometry(Paint(idx switch
            {
                0 => "#30244C",
                1 => "#201D40",
                _ => "#235C5C"
            }), null, Geometry.Parse("M0,68 L21,62 33,68 64,53 108,78 118,75 157,57 190,68 V116 H0Z"));
            d.DrawRectangle(Glow("#4DA598", "#196562"), null, new Rect(0, 81, 190, 36));
            for (int i = 0; i < 15; i++)
            {
                double middle = 142 + rand.Next(-11, 11), w = rand.Next(3, 13) * .5;
                d.DrawLine(new Pen(Paint("#9DF1E5C9"), 1), new(middle - w, 82 + i * 2), new(middle + w, 82 + i * 2));
            }
            d.DrawGeometry(Paint(idx == 2 ? "#123B41" : "#222442"), null, Geometry.Parse("M0,72 Q30,79 54,95 L103,103 132,116 H0Z M158,116 L178,95 190,89 V116Z"));
            d.Pop();
            d.DrawRoundedRectangle(null, new Pen(Paint("#48FFFFFF"), 1), box, 13, 13);
            if (idx == 2)
            {
                d.DrawEllipse(Paint("#EDFFFFFF"), null, new(95, 58), 23, 23);
                d.DrawGeometry(Paint("#194B49"), null, Geometry.Parse("M90,48 L105,58 90,68 Z"));
            }
            d.Pop();
            d.Pop();
        }
        CardAt(19, 36, -12, 0);
        CardAt(153, 36, 12, 1);
        CardAt(85, 20, 0, 2);
        base.OnRender(d);
    }
}

