using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FilmStamp;

public partial class MainWindow : Window
{
    private sealed record Photo(string Path, BitmapSource Thumbnail)
    {
        public string FileName => System.IO.Path.GetFileName(Path);
    }

    private sealed record Document(string Path, byte[] Data, JpegStamp Jpeg, BitmapSource Image);
    private readonly ObservableCollection<Photo> photos = [];
    private Document? current;
    private string[] films = [];
    private bool busy, initialized, writing;
    private CancellationTokenSource? previewRequest;
    private readonly SemaphoreSlim previewLock = new(1, 1);
    private StampStyle CurrentStyle => new(Math.Round(TextSizeSlider.Value, 1),
        Math.Round(MarginSlider.Value, 1), Math.Round(OpacitySlider.Value));
    private ImageSource? stamped;
    private Corner Position => TopLeftButton.IsChecked == true ? Corner.TopLeft :
        TopRightButton.IsChecked == true ? Corner.TopRight :
        BottomLeftButton.IsChecked == true ? Corner.BottomLeft : Corner.BottomRight;

    public MainWindow()
    {
        InitializeComponent();
        // タイトルは StampSettings に集約し、ここでウィンドウに反映する。
        Title = StampSettings.WindowTitle;
        PhotoList.ItemsSource = photos;
        FontLabel.FontFamily = new FontFamily(StampSettings.Font);
        FontLabel.Text = StampSettings.Font + " Italic";
        ConfigureSlider(TextSizeSlider, StampSettings.MinTextSize, StampSettings.MaxTextSize, .1, StampSettings.Defaults.TextSize);
        ConfigureSlider(MarginSlider, StampSettings.MinMargin, StampSettings.MaxMargin, .1, StampSettings.Defaults.Margin);
        ConfigureSlider(OpacitySlider, StampSettings.MinOpacity, StampSettings.MaxOpacity, 1, StampSettings.Defaults.Opacity);
        UpdateStyleLabels();
        RadioButton[] buttons = [TopLeftButton, TopRightButton, BottomLeftButton, BottomRightButton];
        buttons[(int)StampSettings.DefaultCorner].IsChecked = true;
        PreviewToggle.IsEnabled = false;
        try
        {
            films = StampSettings.ReadFilms();
            FilmPicker.ItemsSource = films;
            FilmPicker.SelectedItem = films.Contains(StampSettings.DefaultFilm) ? StampSettings.DefaultFilm : films[0];
            initialized = true;
        }
        catch (Exception ex)
        {
            Editor.IsEnabled = false;
            StatusLabel.Text = "Cannot load FilmStamp.ini. " + ex.Message;
        }
    }

    private void ConfigureSlider(Slider slider, double min, double max, double step, double initial)
    {
        slider.Maximum = max;
        slider.Minimum = min;
        slider.TickFrequency = slider.SmallChange = step;
        slider.LargeChange = step * 5;
        slider.Value = initial;
        slider.ValueChanged += StampChanged;
    }

    private void UpdateStyleLabels()
    {
        var style = CurrentStyle;
        SizeLabel.Text = style.TextSize.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        MarginLabel.Text = style.Margin.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        OpacityLabel.Text = $"{style.Opacity:0}%";
        ResetStyleButton.IsEnabled = style != StampSettings.Defaults;
    }

    private void ResetStyle(object sender, RoutedEventArgs e)
    {
        TextSizeSlider.Value = StampSettings.Defaults.TextSize;
        MarginSlider.Value = StampSettings.Defaults.Margin;
        OpacitySlider.Value = StampSettings.Defaults.Opacity;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        string[] args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (args.Length != 0) await AddPhotos(args);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (writing) e.Cancel = true;
        else previewRequest?.Cancel();
    }

    private async Task RunBusy(string message, Func<Task> action)
    {
        if (!initialized || busy) return;
        busy = true;
        Editor.IsEnabled = false;
        BusyIndicator.Visibility = Visibility.Visible;
        StatusLabel.Text = message;
        try { await action(); }
        catch (Exception ex)
        {
            OverwriteButton.IsEnabled = false;
            StatusLabel.Text = "Error: " + ex.Message;
        }
        finally
        {
            BusyIndicator.Visibility = Visibility.Collapsed;
            Editor.IsEnabled = true;
            busy = false;
        }
    }

    private async void OpenPhotos(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open photos", Filter = "JPEG photos|*.jpg;*.jpeg;*.jpe", Multiselect = true
        };
        if (dialog.ShowDialog(this) == true) await AddPhotos(dialog.FileNames);
    }

    private DragDropEffects DropEffect(DragEventArgs e) =>
        initialized && !busy && e.AllowedEffects.HasFlag(DragDropEffects.Copy) && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DropEffect(e);
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        // 移動操作として処理されないよう、ドロップ時にもコピーを明示する。
        e.Effects = DropEffect(e);
        e.Handled = true;
        if (e.Effects == DragDropEffects.Copy) await AddDroppedPhotos(e.Data);
    }

    internal Task AddDroppedPhotos(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] paths ? AddPhotos(paths) : Task.CompletedTask;

    private Task AddPhotos(string[] paths) => RunBusy("Opening photos…", async () =>
    {
        var files = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        int skipped = 0;
        string? error = null;
        int selection = -1;
        // 一覧には縮小画像だけを保管し、選択中の写真だけを原寸で処理する。
        for (int i = 0; i < files.Length; i++)
        {
            string path = files[i];
            StatusLabel.Text = $"Opening {i + 1} of {files.Length}…";
            if (!StampSettings.IsJpeg(path)) { skipped++; continue; }
            try
            {
                var item = await StaWorker.Run(() => new Photo(path,
                    new JpegStamp(File.ReadAllBytes(path)).Preview(StampSettings.ThumbnailSize)));
                var old = photos.FirstOrDefault(p => StringComparer.OrdinalIgnoreCase.Equals(p.Path, path));
                if (old != null) photos[photos.IndexOf(old)] = item;
                else photos.Add(item);
                if (selection < 0) selection = photos.IndexOf(item);
            }
            catch (Exception ex)
            {
                error ??= $"{Path.GetFileName(path)}: {ex.Message}";
                skipped++;
            }
        }
        if (selection >= 0)
        {
            PhotoList.SelectedIndex = selection;
            PhotoList.ScrollIntoView(photos[selection]);
            await LoadPhoto(photos[selection]);
        }
        else StatusLabel.Text = "No JPEG photos opened.";
        if (skipped > 0) StatusLabel.Text += $" Skipped {skipped}. {error}";
    });

    private async void PhotoChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!busy && PhotoList.SelectedItem is Photo photo)
        {
            PhotoList.ScrollIntoView(photo);
            await RunBusy("Loading photo…", () => LoadPhoto(photo));
        }
    }

    private void ClearPhotos(object sender, RoutedEventArgs e)
    {
        if (busy || photos.Count == 0) return;
        ResetPreview();
        photos.Clear();
        EmptyState.Visibility = Visibility.Visible;
        StatusLabel.Text = "Ready";
    }

    private void ResetPreview()
    {
        // クリアや写真切り替えの後に、前の画像の描画結果が戻らないようにする。
        previewRequest?.Cancel();
        current = null;
        stamped = null;
        OverwriteButton.IsEnabled = PreviewToggle.IsEnabled = false;
        PreviewToggle.IsChecked = true;
        PreviewToggle.Content = "Stamp on";
        PhotoPreview.Source = null;
        DetailBox.ClearValue(Border.BackgroundProperty);
        ToneLabel.Text = ResolutionLabel.Text = FileNameLabel.Text = "";
        FileNameLabel.ToolTip = null;
    }

    private async Task LoadPhoto(Photo photo)
    {
        ResetPreview();
        FileNameLabel.Text = photo.FileName;
        FileNameLabel.ToolTip = photo.Path;
        current = await StaWorker.Run(() =>
        {
            byte[] data = File.ReadAllBytes(photo.Path);
            var jpeg = new JpegStamp(data);
            return new Document(photo.Path, data, jpeg, jpeg.Preview(StampSettings.PreviewSize));
        });
        EmptyState.Visibility = Visibility.Collapsed;
        var jpeg = current.Jpeg;
        bool rotated = jpeg.Exif.Orientation >= 5;
        ResolutionLabel.Text = rotated ? $"{jpeg.Height} × {jpeg.Width} px" : $"{jpeg.Width} × {jpeg.Height} px";
        PhotoPreview.Source = current.Image;
        await RefreshStamp();
    }

    private async void StampChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized || busy) return;
        UpdateStyleLabels();
        if (current == null || current.Jpeg.Exif.HasFilm(films)) return;

        // ドラッグ中もスライダーは操作可能にし、最後の変更だけを描画・保存できるようにする。
        previewRequest?.Cancel();
        using var request = new CancellationTokenSource();
        previewRequest = request;
        OverwriteButton.IsEnabled = PreviewToggle.IsEnabled = false;
        StatusLabel.Text = "Updating preview…";
        try
        {
            if (sender is Slider) await Task.Delay(StampSettings.PreviewDelayMs, request.Token);
            await RefreshStamp(request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            PhotoPreview.Source = current?.Image;
            DetailBox.Background = Brushes.Transparent;
            ToneLabel.Text = "";
            StatusLabel.Text = "Error: " + ex.Message;
        }
        finally
        {
            if (previewRequest == request) previewRequest = null;
        }
    }

    private async Task RefreshStamp(CancellationToken token = default)
    {
        if (current is not { } doc || FilmPicker.SelectedItem is not string film) return;
        var jpeg = doc.Jpeg;
        OverwriteButton.IsEnabled = PreviewToggle.IsEnabled = false;
        int orientation = jpeg.Exif.Orientation;
        if (jpeg.Exif.HasFilm(films))
        {
            PreviewToggle.IsChecked = false;
            PreviewToggle.Content = "Original";
            StatusLabel.Text = "Protected — a film simulation is already in the Exif comments.";
            return;
        }

        var position = Position;
        var style = CurrentStyle;
        StampPatch patch;
        // 同時に複数の原寸 JPEG を展開せず、設定が変わった古い結果は表示しない。
        await previewLock.WaitAsync(token);
        try { patch = await StaWorker.Run(() => jpeg.MakePatch(film, position, style)); }
        finally { previewLock.Release(); }
        token.ThrowIfCancellationRequested();
        var b = patch.Bounds;
        var pixels = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Rgb24, null, patch.Pixels, b.Width * 3);
        var transform = StampRenderer.Upright(orientation, jpeg.Width, jpeg.Height);
        var full = Rect.Transform(new Rect(0, 0, jpeg.Width, jpeg.Height), transform);
        var target = Rect.Transform(new Rect(b.X, b.Y, b.Width, b.Height), transform);
        // 原寸の文字部分と縮小した背景を重ね、全体と拡大表示で同じプレビューを使う。
        var group = new DrawingGroup();
        using (var drawing = group.Open())
        {
            drawing.DrawImage(doc.Image, full);
            drawing.DrawImage(StampRenderer.Rotate(pixels, orientation), target);
        }
        stamped = new DrawingImage(group);
        double aspect = DetailBox.ActualWidth > 0 && DetailBox.ActualHeight > 0
            ? DetailBox.ActualWidth / DetailBox.ActualHeight : 262.0 / 90;
        DetailBox.Background = new ImageBrush(stamped)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = CornerViewbox(full, target, position, patch.Em, aspect),
            AlignmentX = position is Corner.TopLeft or Corner.BottomLeft ? AlignmentX.Left : AlignmentX.Right,
            AlignmentY = position is Corner.TopLeft or Corner.TopRight ? AlignmentY.Top : AlignmentY.Bottom,
            Stretch = Stretch.Uniform
        };
        ToneLabel.Text = patch.Dark ? "Auto · Charcoal" : "Auto · Ivory";
        PreviewToggle.IsChecked = true;
        PreviewToggle.IsEnabled = true;
        ShowPreview();
        StatusLabel.Text = $"Photo {PhotoList.SelectedIndex + 1} of {photos.Count} · Overwrite applies to the selected photo only.";
    }

    // 拡大表示の端を実際の写真の端に合わせ、文字・余白が両方収まる倍率を選ぶ。
    internal static Rect CornerViewbox(Rect full, Rect target, Corner corner, double em, double aspect)
    {
        bool left = corner is Corner.TopLeft or Corner.BottomLeft;
        bool top = corner is Corner.TopLeft or Corner.TopRight;
        double width = left ? target.Right - full.Left : full.Right - target.Left;
        double height = top ? target.Bottom - full.Top : full.Bottom - target.Top;
        double minWidth = Math.Max(Math.Min(full.Width, full.Height) * .16, 8 * em);
        double viewWidth = Math.Max(minWidth, Math.Max(width + em / 2, (height + em / 2) * aspect));
        double viewHeight = Math.Min(full.Height, viewWidth / aspect);
        viewWidth = Math.Min(full.Width, viewWidth);
        return new Rect(left ? full.Left : full.Right - viewWidth, top ? full.Top : full.Bottom - viewHeight,
            viewWidth, viewHeight);
    }

    private void TogglePreview(object sender, RoutedEventArgs e) => ShowPreview();

    private void ShowPreview()
    {
        bool show = PreviewToggle.IsChecked == true;
        PreviewToggle.Content = show ? "Stamp on" : "Stamp off";
        PhotoPreview.Source = show ? stamped : current?.Image;
        OverwriteButton.IsEnabled = show && stamped != null;
    }

    private async void Overwrite(object sender, RoutedEventArgs e)
    {
        if (busy || current is not { } doc || PhotoList.SelectedItem is not Photo photo ||
            photo.Path != doc.Path || FilmPicker.SelectedItem is not string film || !OverwriteButton.IsEnabled) return;
        var position = Position;
        var style = CurrentStyle;
        await RunBusy("Writing stamp and verifying JPEG…", async () =>
        {
            writing = true;
            try
            {
                var updated = await StaWorker.Run(() =>
                {
                    JpegStamp.Overwrite(doc.Path, doc.Data, film, position, films, style);
                    return new Photo(doc.Path, new JpegStamp(File.ReadAllBytes(doc.Path)).Preview(StampSettings.ThumbnailSize));
                });
                int index = photos.IndexOf(photo);
                photos[index] = updated;
                PhotoList.SelectedIndex = index;
                await LoadPhoto(updated);
                StatusLabel.Text = $"Saved {film} to {updated.FileName}. Protected against repeat stamping.";
            }
            finally { writing = false; }
        });
    }
}
