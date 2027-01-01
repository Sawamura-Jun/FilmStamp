using System.Windows.Media.Imaging;

namespace FilmStamp.Tests;

public class IconTests
{
    [Fact]
    public Task WindowUsesEmbeddedMultiSizeIcon() => StaWorker.Run(() =>
    {
        var window = new MainWindow();
        try
        {
            // ICO の各フレームは表示倍率に合わせて WPF が選択する。
            var icon = Assert.IsAssignableFrom<BitmapFrame>(window.Icon);
            var frames = Assert.IsType<IconBitmapDecoder>(icon.Decoder).Frames;
            Assert.All(frames, frame => Assert.Equal(frame.PixelWidth, frame.PixelHeight));
            foreach (int size in new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 })
                Assert.Contains(frames, frame => frame.PixelWidth == size);
            return true;
        }
        finally { window.Close(); }
    });
}
