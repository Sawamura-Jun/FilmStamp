using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using BitMiracle.LibJpeg.Classic;

namespace FilmStamp.Tests;

public class StampTests
{
    private static readonly string[] Films = StampSettings.ReadFilms();

    private static byte[] Photo()
    {
        const int w = 611, h = 389;
        var pixels = new byte[w * h * 3];
        new Random(17).NextBytes(pixels);
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, pixels, w * 3)));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task StampOnlyAffectsSelectedCorner(int index) => StaWorker.Run(() =>
    {
        var corner = (Corner)index;
        var data = Photo();
        var jpeg = new JpegStamp(data);
        StampPatch patch = jpeg.MakePatch("Classic Chrome", corner);
        Assert.Equal(389 * .015, patch.Em, 6);
        Assert.Equal(index % 2 == 0, patch.Bounds.X < 300);
        Assert.Equal(index < 2, patch.Bounds.Y < 180);
        using var output = new MemoryStream();
        jpeg.Write(output, "Classic Chrome", corner, Films);
        var result = output.ToArray();
        var stamped = new JpegStamp(result);
        Assert.Equal("Classic Chrome", stamped.Exif.UserComment);
        Assert.Equal("Classic Chrome", stamped.Exif.WindowsComment);
        CheckCoefficients(data, result, patch);
        return true;
    });

    // JPEG を展開した全成分について、文字に触れない MCU の全係数を照合する。
    internal static void CheckCoefficients(byte[] before, byte[] after, StampPatch patch)
    {
        var a = JpegStamp.Open(before);
        var b = JpegStamp.Open(after);
        var oldBlocks = a.jpeg_read_coefficients();
        var newBlocks = b.jpeg_read_coefficients();
        int mw = 8 * a.Comp_info.Take(a.Num_components).Max(c => c.H_samp_factor);
        int mh = 8 * a.Comp_info.Take(a.Num_components).Max(c => c.V_samp_factor);
        var touched = new HashSet<(int, int)>();
        var area = patch.Bounds;
        for (int y = 0; y < area.Height; y++)
        for (int x = 0; x < area.Width; x++)
            if (patch.Overlay[(y * area.Width + x) * 4 + 3] != 0)
                touched.Add(((area.X + x) / mw, (area.Y + y) / mh));
        int changed = 0;
        for (int c = 0; c < a.Num_components; c++)
        {
            var component = a.Comp_info[c];
            int sy = component.V_samp_factor, sx = component.H_samp_factor;
            Assert.Equal(sy, b.Comp_info[c].V_samp_factor);
            Assert.Equal(sx, b.Comp_info[c].H_samp_factor);
            for (int y = 0; y * mh < a.Image_height * sy; y++)
            {
                var row = oldBlocks[c].Access(y, 1)[0];
                var updated = newBlocks[c].Access(y, 1)[0];
                for (int x = 0; x < component.Width_in_blocks; x++)
                for (int k = 0; k < 64; k++)
                {
                    if (row[x][k] == updated[x][k]) continue;
                    Assert.Contains((x / sx, y / sy), touched);
                    changed++;
                    break;
                }
            }
        }
        Assert.True(changed > 0);
    }

    [Fact]
    public Task CustomStyleAffectsBothPatchAndSavedJpeg() => StaWorker.Run(() =>
    {
        var data = Photo();
        var photo = new JpegStamp(data);
        var style = new StampStyle(4.0, 7.1, 93);
        var patch = photo.MakePatch("Velvia", Corner.TopLeft, style);
        var faint = photo.MakePatch("Velvia", Corner.TopLeft, style with { Opacity = 25 });
        var normal = photo.MakePatch("Velvia", Corner.TopLeft);
        Assert.Equal(389 * .04, patch.Em, 6);
        Assert.True(patch.Bounds.X > normal.Bounds.X);
        Assert.True(patch.Bounds.Y > normal.Bounds.Y);
        Assert.Equal(patch.Bounds, faint.Bounds);
        static int MaxAlpha(StampPatch p) => p.Overlay.Where((_, i) => i % 4 == 3).Max();
        Assert.InRange(MaxAlpha(patch), 233, 239);
        Assert.InRange(MaxAlpha(faint), 61, 65);
        Assert.False(patch.Pixels.AsSpan().SequenceEqual(faint.Pixels));

        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jpg");
        try
        {
            File.WriteAllBytes(path, data);
            JpegStamp.Overwrite(path, data, "Velvia", Corner.TopLeft, Films, style);
            var output = File.ReadAllBytes(path);
            CheckCoefficients(data, output, patch);
            using var expected = new MemoryStream();
            photo.Write(expected, "Velvia", Corner.TopLeft, Films, style);
            Assert.True(output.AsSpan().SequenceEqual(expected.ToArray()));
            return true;
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public Task SliderDefaultsAndReset() => StaWorker.Run(() =>
    {
        var window = new MainWindow();
        try
        {
            void CheckDefaults()
            {
                Assert.Equal(1.5, window.TextSizeSlider.Value);
                Assert.Equal(2, window.MarginSlider.Value);
                Assert.Equal(65, window.OpacitySlider.Value);
                Assert.False(window.ResetStyleButton.IsEnabled);
            }
            CheckDefaults();
            window.TextSizeSlider.Value = 3.3;
            window.MarginSlider.Value = 6.4;
            window.OpacitySlider.Value = 88;
            Assert.Equal("3.3%", window.SizeLabel.Text);
            Assert.Equal("6.4%", window.MarginLabel.Text);
            Assert.Equal("88%", window.OpacityLabel.Text);
            Assert.True(window.ResetStyleButton.IsEnabled);
            window.ResetStyleButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckDefaults();
            return true;
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TemporaryFileBesidePhotoDoesNotStartWithDot()
    {
        string photo = Path.Combine(Path.GetTempPath(), "photo.jpg");
        string temp = JpegStamp.CreateTempPath(photo);
        Assert.Equal(Path.GetDirectoryName(photo), Path.GetDirectoryName(temp));
        Assert.StartsWith("filmstamp-", Path.GetFileName(temp));
    }

    [Fact]
    public Task ProtectsExistingStampAndChangedFile() => StaWorker.Run(() =>
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jpg");
        try
        {
            var data = Photo();
            File.WriteAllBytes(path, data);
            JpegStamp.Overwrite(path, data, "Velvia", Corner.TopRight, Films);
            byte[] stamped = File.ReadAllBytes(path);
            Assert.Throws<InvalidOperationException>(() => JpegStamp.Overwrite(path, stamped, "PROVIA", Corner.BottomLeft, Films));
            Assert.Throws<IOException>(() => JpegStamp.Overwrite(path, data, "PROVIA", Corner.BottomLeft, Films));
            Assert.True(stamped.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
            return true;
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public void PreservesNotesAndRecognizesSimulationInText()
    {
        var note = new ExifComments(new ExifComments(null).WithFilm("既存のメモ"));
        Assert.False(note.HasFilm(Films));
        var result = new ExifComments(note.WithFilm("Film Simulation: classic chrome"));
        Assert.True(result.HasFilm(Films));
        Assert.Equal("既存のメモ\r\nFilm Simulation: classic chrome", result.UserComment);
        Assert.Equal(result.UserComment, result.WindowsComment);
    }

    [Fact]
    public void RefusesDamagedJpeg() => Assert.Throws<InvalidDataException>(() => new JpegStamp([0xff, 0xd8, 1, 2]));

    [Fact]
    public Task ClearAllResetsPhotosAndKeepsSettingsAndFiles() => StaWorker.Run(() =>
    {
        var window = new MainWindow();
        string folder = Directory.CreateTempSubdirectory("FilmStampClear-").FullName;
        string a = Path.Combine(folder, "first.jpg"), b = Path.Combine(folder, "second.jpg");
        try
        {
            var original = Photo();
            File.WriteAllBytes(a, original);
            File.WriteAllBytes(b, original);
            var frame = new System.Windows.Threading.DispatcherFrame();
            var task = window.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    Assert.False(window.ClearAllButton.IsEnabled);
                    window.TopLeftButton.IsChecked = true;
                    window.FilmPicker.SelectedItem = "ACROS";
                    window.TextSizeSlider.Value = 3;
                    window.MarginSlider.Value = 4;
                    var loading = window.AddDroppedPhotos(new DataObject(DataFormats.FileDrop, new[] { a, b }));
                    Assert.False(window.ClearAllButton.IsEnabled);
                    await loading;
                    Assert.Equal(2, window.PhotoList.Items.Count);
                    Assert.True(window.ClearAllButton.IsEnabled);
                    Assert.NotNull(window.PhotoPreview.Source);
                    // 調整直後にクリアしても、遅れて古い画像が再表示されないことを確認する。
                    window.OpacitySlider.Value = 80;
                    window.ClearAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    await Task.Delay(StampSettings.PreviewDelayMs + 50);
                    Assert.Empty(window.PhotoList.Items);
                    Assert.Null(window.PhotoList.SelectedItem);
                    Assert.Null(window.PhotoPreview.Source);
                    Assert.Null(window.DetailBox.Background);
                    Assert.Empty(window.FileNameLabel.Text);
                    Assert.Null(window.FileNameLabel.ToolTip);
                    Assert.Empty(window.ResolutionLabel.Text);
                    Assert.Empty(window.ToneLabel.Text);
                    Assert.Equal(Visibility.Visible, window.EmptyState.Visibility);
                    Assert.False(window.ClearAllButton.IsEnabled);
                    Assert.False(window.OverwriteButton.IsEnabled);
                    Assert.False(window.PreviewToggle.IsEnabled);
                    Assert.Equal("ACROS", window.FilmPicker.SelectedItem);
                    Assert.True(window.TopLeftButton.IsChecked);
                    Assert.Equal(3, window.TextSizeSlider.Value);
                    Assert.Equal(4, window.MarginSlider.Value);
                    Assert.Equal(80, window.OpacitySlider.Value);
                    await window.AddDroppedPhotos(new DataObject(DataFormats.FileDrop, new[] { b }));
                    Assert.Single(window.PhotoList.Items);
                    Assert.Equal("second.jpg", window.FileNameLabel.Text);
                    Assert.True(window.ClearAllButton.IsEnabled);
                    Assert.True(window.OverwriteButton.IsEnabled);
                }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString());
            Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(a)));
            Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(b)));
            return true;
        }
        finally
        {
            window.Close();
            File.Delete(a);
            File.Delete(b);
            Directory.Delete(folder);
        }
    });

    [Fact]
    public Task DropLoadsMultipleFilesWithoutWriting() => StaWorker.Run(() =>
    {
        string folder = Directory.CreateTempSubdirectory("FilmStampTest-").FullName;
        string a = Path.Combine(folder, "写真1.JPG"), b = Path.Combine(folder, "写真2.jpeg");
        var window = new MainWindow();
        try
        {
            var original = Photo();
            File.WriteAllBytes(a, original);
            File.WriteAllBytes(b, original);
            var drop = new DataObject(DataFormats.FileDrop, new[] { a, b, a, "ignore.txt" });
            // 非同期の読み込みが完了するまで WPF のイベントを処理する。
            var frame = new System.Windows.Threading.DispatcherFrame();
            var task = window.Dispatcher.InvokeAsync(async () =>
            {
                try { await window.AddDroppedPhotos(drop); }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Assert.True(task.IsCompletedSuccessfully, task.Exception?.Message);
            Assert.Equal(2, window.PhotoList.Items.Count);
            Assert.Equal(0, window.PhotoList.SelectedIndex);
            Assert.NotNull(window.PhotoPreview.Source);
            Assert.True(window.OverwriteButton.IsEnabled, window.StatusLabel.Text);
            Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(a)));
            Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(b)));
            return true;
        }
        finally
        {
            window.Close();
            File.Delete(a);
            File.Delete(b);
            Directory.Delete(folder);
        }
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public Task ExifRotationKeepsStampUpright(int orientation) => StaWorker.Run(() =>
    {
        byte[] data = Photo();
        // ビッグエンディアンの Exif を持つ写真を作る。
        byte[] exif = [.. "Exif\0\0MM"u8, 0,42, 0,0,0,8, 0,1, 1,18, 0,3, 0,0,0,1,
            0,(byte)orientation,0,0, 0,0,0,0];
        var photo = new JpegStamp(WithExif(data, exif));
        var preview = photo.Preview(1000);
        Assert.Equal(orientation >= 5 ? 389 : 611, preview.PixelWidth);
        var patch = photo.MakePatch("Velvia", Corner.TopRight);
        var rect = patch.Bounds;
        var bounds = Rect.Transform(new Rect(rect.X,rect.Y,rect.Width,rect.Height),
            StampRenderer.Upright(orientation, photo.Width, photo.Height));
        Assert.InRange(bounds.Top, 0, 16);
        Assert.InRange(bounds.Right, preview.PixelWidth - 16, preview.PixelWidth);
        using var output = new MemoryStream();
        photo.Write(output, "Velvia", Corner.TopRight, Films);
        var result = new JpegStamp(output.ToArray());
        Assert.Equal(orientation, result.Exif.Orientation);
        Assert.Equal("Velvia", result.Exif.UserComment);
        return true;
    });

    private static byte[] WithExif(byte[] jpeg, byte[] exif)
    {
        int length = exif.Length + 2;
        return [0xff,0xd8,0xff,0xe1,(byte)(length >> 8),(byte)length,.. exif,.. jpeg.AsSpan(2)];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task EitherCommentAlonePreventsOverwrite(bool onlyWindows) => StaWorker.Run(() =>
    {
        byte[] exif = new ExifComments(null).WithFilm("撮影メモ：CLASSIC CHROME");
        // 他方のタグ番号を未使用の番号に置き換え、片方だけが残るケースを検証する。
        byte[] remove = onlyWindows ? [0x86,0x92,7,0] : [0x9c,0x9c,1,0];
        int index = exif.AsSpan().LastIndexOf(remove);
        exif[index] = 0x70;
        var jpeg = new JpegStamp(WithExif(Photo(), exif));
        Assert.Empty(onlyWindows ? jpeg.Exif.UserComment : jpeg.Exif.WindowsComment);
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => jpeg.Write(output, "ACROS", Corner.TopRight, Films));
        Assert.Equal(0, output.Length);
        return true;
    });

    [Theory]
    [InlineData(false, 2, 2)]
    [InlineData(false, 2, 1)]
    [InlineData(false, 1, 1)]
    [InlineData(true, 1, 1)]
    public Task ProgressiveAndSubsampledJpeg(bool gray, int sx, int sy) => StaWorker.Run(() =>
    {
        using var input = new MemoryStream();
        var writer = new jpeg_compress_struct
        {
            Image_width = 637, Image_height = 415,
            Input_components = gray ? 1 : 3,
            In_color_space = gray ? J_COLOR_SPACE.JCS_GRAYSCALE : J_COLOR_SPACE.JCS_RGB
        };
        writer.jpeg_stdio_dest(input);
        writer.jpeg_set_defaults();
        writer.do_fancy_downsampling = false;
        writer.Component_info[0].H_samp_factor = sx;
        writer.Component_info[0].V_samp_factor = sy;
        writer.jpeg_simple_progression();
        writer.jpeg_start_compress(true);
        byte[][] row = [Enumerable.Repeat((byte)220, writer.Image_width * writer.Input_components).ToArray()];
        for (int r = 0; r < writer.Image_height; r++) writer.jpeg_write_scanlines(row, 1);
        writer.jpeg_finish_compress();
        byte[] bytes = input.ToArray();
        var jpeg = new JpegStamp(bytes);
        var patch = jpeg.MakePatch("Velvia", Corner.BottomRight);
        Assert.True(patch.Dark);
        using var output = new MemoryStream();
        jpeg.Write(output, "Velvia", Corner.BottomRight, Films);
        CheckCoefficients(bytes, output.ToArray(), patch);
        return true;
    });

    [SampleFact]
    public Task SampleCopies() => StaWorker.Run(() =>
    {
        string directory = Environment.GetEnvironmentVariable("FILMSTAMP_TEST_COPIES")!;
        var files = Directory.GetFiles(directory, "*.jpg");
        Assert.NotEmpty(files);
        foreach (string path in files)
        {
            var data = File.ReadAllBytes(path);
            var photo = new JpegStamp(data);
            var patch = photo.MakePatch("Velvia", Corner.BottomRight);
            string copy = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jpg");
            try
            {
                File.Copy(path, copy);
                JpegStamp.Overwrite(copy, data, "Velvia", Corner.BottomRight, Films);
                CheckCoefficients(data, File.ReadAllBytes(copy), patch);
            }
            finally { File.Delete(copy); }
        }
        return true;
    });
}

public sealed class SampleFactAttribute : FactAttribute
{
    public SampleFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FILMSTAMP_TEST_COPIES")))
            Skip = "Set FILMSTAMP_TEST_COPIES to run the optional camera JPEG tests.";
    }
}
