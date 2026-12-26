using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class Portrait : Border
{
    readonly string path;
    bool started;
    static readonly SemaphoreSlim pool = new(3, 3);
    public Portrait(string file, int size)
    {
        path = file;
        Width = Height = size;
        CornerRadius = new(size / 2d);
        Background = Paint(Deep);
        Child = Ui.Icon("person", size * .5, Green);
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Left;
    }
    public async void Start()
    {
        if (started || path == "")
            return;
        started = true;
        await pool.WaitAsync();
        try
        {
            if (!IsLoaded)
            {
                started = false;
                return;
            }
            var bitmap = await Task.Run(() => Artwork.Display(path, 112));
            if (bitmap != null && IsLoaded)
            {
                Child = null;
                Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            }
            else if (!IsLoaded)
                started = false;
        }
        finally { pool.Release(); }
    }
}
