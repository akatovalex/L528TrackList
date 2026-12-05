using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace L528TrackList;

public static class AppIconFactory
{
    public static BitmapSource CreateWindowIcon()
    {
        const int size = 64;
        var visual = new DrawingVisual();

        using (var dc = visual.RenderOpen())
        {
            // Чёрный круг
            dc.DrawEllipse(
                new SolidColorBrush(Color.FromRgb(18, 18, 22)),
                new Pen(new SolidColorBrush(Color.FromRgb(58, 58, 72)), 2.5),
                new Point(size / 2.0, size / 2.0),
                29, 29);

            var whiteBrush = Brushes.White;
            var accentBrush = new SolidColorBrush(Color.FromRgb(76, 154, 255));

            // Три нумерованные строки-полоски списка треков (белые + синие точки номеров)
            double[] ys = { 21, 32, 43 };
            double[] widths = { 24, 20, 24 };

            for (int i = 0; i < ys.Length; i++)
            {
                dc.DrawEllipse(accentBrush, null, new Point(19, ys[i]), 3.1, 3.1);
                dc.DrawRoundedRectangle(whiteBrush, null, new Rect(26, ys[i] - 2.4, widths[i], 4.8), 2.4, 2.4);
            }
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}