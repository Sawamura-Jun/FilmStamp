using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit.Abstractions;

namespace FilmStamp.Tests;

public class MarginTests(ITestOutputHelper output)
{
    // 影と輪郭の半透明部分を除き、文字本体の外接矩形を描画した画素から実測する。
    private static (int X, int Y) Measure(StampPatch patch, int width, int height,
        int orientation, Corner corner, StampStyle style)
    {
        var b = patch.Bounds;
        int l = b.Width, r = -1, t = b.Height, d = -1;
        for (int y = 0; y < b.Height; y++)
        for (int x = 0; x < b.Width; x++)
        {
            int p = (y * b.Width + x) * 4;
            int alpha = patch.Overlay[p + 3];
            // 影の塗りと線が重なる場所を文字と誤認しないよう、色も確認する。
            if (alpha < 255 * style.Opacity / 200 || (patch.Overlay[p + 2] * 2 < alpha) != patch.Dark) continue;
            l = Math.Min(l, x);
            r = Math.Max(r, x);
            t = Math.Min(t, y);
            d = Math.Max(d, y);
        }
        Assert.True(r >= l && d >= t);
        var transform = StampRenderer.Upright(orientation, width, height);
        var face = Rect.Transform(new Rect(b.X + l, b.Y + t, r - l + 1, d - t + 1), transform);
        var image = Rect.Transform(new Rect(0, 0, width, height), transform);
        return ((int)(corner is Corner.TopLeft or Corner.BottomLeft ? face.Left : image.Right - face.Right),
                (int)(corner is Corner.TopLeft or Corner.TopRight ? face.Top : image.Bottom - face.Bottom));
    }

    [SampleFact]
    public Task ActualPhotoMargins() => StaWorker.Run(() =>
    {
        string directory = Environment.GetEnvironmentVariable("FILMSTAMP_TEST_COPIES")!;
        var files = Directory.GetFiles(directory, "*.jpg");
        Assert.NotEmpty(files);
        foreach (string file in files) CheckPhoto(new JpegStamp(File.ReadAllBytes(file)));
        return true;
    });

    private void CheckPhoto(JpegStamp jpeg)
    {
        var style = StampSettings.Defaults;
        int expected = (int)Math.Round(Math.Min(jpeg.Width, jpeg.Height) * style.Margin / 100);
        output.WriteLine($"{jpeg.Width} x {jpeg.Height}, target {expected}px");
        foreach (var corner in Enum.GetValues<Corner>())
        {
            var patch = jpeg.MakePatch("Velvia", corner);
            var (x, y) = Measure(patch, jpeg.Width, jpeg.Height, jpeg.Exif.Orientation, corner, style);
            output.WriteLine($"{corner}: X={x}, Y={y}");
            Assert.InRange(Math.Abs(x - y), 0, 1);
            Assert.InRange(Math.Abs(x - expected), 0, 1);
            Assert.InRange(Math.Abs(y - expected), 0, 1);
        }
    }

    [Fact]
    public Task SavedJpegHasEqualMargins() => StaWorker.Run(() =>
    {
        // 無地の JPEG に焼き込み、再読込したときにも文字の端まで同じ距離になることを確かめる。
        const int w = 1200, h = 1800;
        var white = Enumerable.Repeat((byte)255, w * h * 3).ToArray();
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, white, w * 3)));
        using var input = new MemoryStream();
        encoder.Save(input);
        using var saved = new MemoryStream();
        new JpegStamp(input.ToArray()).Write(saved, "Velvia", Corner.BottomRight, StampSettings.ReadFilms());
        var image = new JpegStamp(saved.ToArray()).Preview(h);
        var gray = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        byte[] pixels = new byte[w * h];
        gray.CopyPixels(pixels, w, 0);
        int right = w, bottom = h;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i] > 180) continue;
            right = Math.Min(right, w - i % w - 1);
            bottom = Math.Min(bottom, h - i / w - 1);
        }
        output.WriteLine($"Saved JPEG: X={right}, Y={bottom}");
        Assert.InRange(right, 23, 25);
        Assert.InRange(bottom, 23, 25);
        Assert.InRange(Math.Abs(right - bottom), 0, 1);
        return true;
    });

    [Theory]
    [InlineData("Velvia", 1.5, 2)]
    [InlineData("Classic Neg.", 3, 0.5)]
    [InlineData("Black & White + Ye Filter", 5, 8)]
    [InlineData("ACROS", 2.5, 3.7)]
    public Task VisibleMarginsMatchAtEveryCorner(string film, double size, double margin) => StaWorker.Run(() =>
    {
        const int w = 1799, h = 1193;
        var bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        var style = new StampStyle(size, margin, 65);
        int expected = (int)Math.Round(h * margin / 100);
        foreach (int orientation in Enumerable.Range(1, 8))
        foreach (var corner in Enum.GetValues<Corner>())
        {
            var patch = StampRenderer.Draw(bitmap, orientation, film, corner, 16, 16, style);
            var matrix = StampRenderer.Upright(orientation, w, h);
            var full = Rect.Transform(new Rect(0, 0, w, h), matrix);
            var b = patch.Bounds;
            var target = Rect.Transform(new Rect(b.X, b.Y, b.Width, b.Height), matrix);
            var view = MainWindow.CornerViewbox(full, target, corner, patch.Em, 262.0 / 90);
            Assert.True(view.Contains(target));
            if (corner is Corner.TopLeft or Corner.BottomLeft) Assert.Equal(full.Left, view.Left, 6);
            else Assert.Equal(full.Right, view.Right, 6);
            if (corner is Corner.TopLeft or Corner.TopRight) Assert.Equal(full.Top, view.Top, 6);
            else Assert.Equal(full.Bottom, view.Bottom, 6);
            var (x, y) = Measure(patch, w, h, orientation, corner, style);
            Assert.True(Math.Abs(x - y) <= 1 && Math.Abs(x - expected) <= 1 && Math.Abs(y - expected) <= 1,
                $"{corner}, orientation {orientation}, expected {expected}, X={x}, Y={y}");
        }
        return true;
    });
}
