using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FilmStamp;

internal record StampPatch(Int32Rect Bounds, byte[] Pixels, byte[] Overlay, bool Dark, double Em);

internal static class StampRenderer
{
    // Exif の向きに従って、保存された画素の座標を画面上の座標へ変換する。
    internal static Matrix Upright(int orientation, int w, int h) => orientation switch
    {
        1 => Matrix.Identity,
        2 => new(-1, 0, 0, 1, w, 0),
        3 => new(-1, 0, 0, -1, w, h),
        4 => new(1, 0, 0, -1, 0, h),
        5 => new(0, 1, 1, 0, 0, 0),
        6 => new(0, 1, -1, 0, h, 0),
        7 => new(0, -1, -1, 0, h, w),
        8 => new(0, -1, 1, 0, 0, w),
        _ => throw new InvalidDataException("Invalid orientation.")
    };

    public static BitmapSource Rotate(BitmapSource source, int orientation)
    {
        if (orientation == 1) return source;
        Matrix m = Upright(orientation, 0, 0);
        return new TransformedBitmap(source, new MatrixTransform(m));
    }

    public static BitmapSource Decode(byte[] jpeg, int orientation, int limit, int width, int height)
    {
        using var stream = new MemoryStream(jpeg, false);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (width >= height) image.DecodePixelWidth = Math.Min(limit, width);
        else image.DecodePixelHeight = Math.Min(limit, height);
        image.EndInit();
        var result = Rotate(image, orientation);
        // 別スレッドで読み込んだ画像を UI に渡せるよう、変更不可にする。
        result.Freeze();
        return result;
    }

    public static StampPatch Draw(BitmapSource raw, int orientation, string name, Corner corner,
        int unitWidth, int unitHeight, StampStyle style)
    {
        int w = raw.PixelWidth, h = raw.PixelHeight;
        double em = Math.Min(w, h) * style.TextSize / 100;
        double gap = Math.Round(Math.Min(w, h) * style.Margin / 100);
        if (em < 4) throw new InvalidDataException("Increase Text size to at least 4 pixels for this photo.");
        var face = new Typeface(new FontFamily(StampSettings.Font), FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            face, em, Brushes.White, 1.0);
        int viewWidth = orientation >= 5 ? h : w, viewHeight = orientation >= 5 ? w : h;
        // 行間や斜体の左右の空白を除き、文字本体の輪郭から縦横の余白を測る。
        var glyphs = text.BuildGeometry(new Point(0, 0));
        Rect faceBounds = glyphs.Bounds;
        if (faceBounds.IsEmpty || faceBounds.Width + 2 * gap > viewWidth || faceBounds.Height + 2 * gap > viewHeight)
            throw new InvalidDataException("The stamp does not fit this photo.");
        double x = corner is Corner.TopLeft or Corner.BottomLeft ? gap - faceBounds.Left : viewWidth - gap - faceBounds.Right;
        double y = corner is Corner.TopLeft or Corner.TopRight ? gap - faceBounds.Top : viewHeight - gap - faceBounds.Bottom;
        glyphs.Transform = new TranslateTransform(x, y);

        // 写真は回転・再保存せず、文字だけを元の画素の向きに戻す。
        Matrix toRaw = Upright(orientation, w, h);
        toRaw.Invert();
        Rect area = Rect.Transform(glyphs.Bounds, toRaw);
        Rect ink = area;
        ink.Inflate(em * .18, em * .18);
        int left = Math.Max(0, (int)Math.Floor(ink.Left / unitWidth) * unitWidth);
        int top = Math.Max(0, (int)Math.Floor(ink.Top / unitHeight) * unitHeight);
        int right = Math.Min(w, (int)Math.Ceiling(ink.Right / unitWidth) * unitWidth);
        int bottom = Math.Min(h, (int)Math.Ceiling(ink.Bottom / unitHeight) * unitHeight);
        int pw = right - left, ph = bottom - top;
        var bounds = new Int32Rect(left, top, pw, ph);
        var region = new FormatConvertedBitmap(new CroppedBitmap(raw, bounds), PixelFormats.Rgb24, null, 0);
        byte[] rgb = new byte[pw * ph * 3];
        region.CopyPixels(rgb, pw * 3, 0);
        int bright = 0, total = 0;
        for (int row = (int)area.Top; row < area.Bottom; row++)
        for (int col = (int)area.Left; col < area.Right; col++)
        {
            int p = ((row - top) * pw + col - left) * 3;
            if (rgb[p] * .2126 + rgb[p + 1] * .7152 + rgb[p + 2] * .0722 >= 127.5) bright++;
            total++;
        }
        bool dark = bright * 2 >= total;
        var color = new SolidColorBrush(dark ? Color.FromRgb(48, 43, 39) : Color.FromRgb(255, 243, 218));
        var shadow = new SolidColorBrush(dark ? Color.FromArgb(85, 255, 255, 255) : Color.FromArgb(75, 0, 0, 0));
        toRaw.Translate(-left, -top);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new MatrixTransform(toRaw));
            context.PushOpacity(style.Opacity / 100);
            context.PushTransform(new TranslateTransform(0, em * .035));
            context.DrawGeometry(shadow, new Pen(shadow, em * .045) { LineJoin = PenLineJoin.Round }, glyphs);
            context.Pop();
            context.DrawGeometry(color, null, glyphs);
        }

        var bitmap = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var overlay = new byte[pw * ph * 4];
        bitmap.CopyPixels(overlay, pw * 4, 0);
        bool any = false;
        // Pbgra32 の各色には不透明度が掛かっているため、背景分だけを足す。
        for (int i = 0; i < pw * ph; i++)
        {
            int a = overlay[4 * i + 3];
            if (a == 0) continue;
            any = true;
            for (int c = 0; c < 3; c++)
            {
                int p = 3 * i + c;
                rgb[p] = (byte)Math.Min(255, overlay[4 * i + 2 - c] + (rgb[p] * (255 - a) + 127) / 255);
            }
        }
        if (!any) throw new InvalidDataException("The stamp could not be rendered.");
        return new(bounds, rgb, overlay, dark, em);
    }
}
