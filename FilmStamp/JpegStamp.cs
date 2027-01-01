using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using BitMiracle.LibJpeg.Classic;

namespace FilmStamp;

internal sealed class JpegStamp
{
    private readonly byte[] bytes;
    private readonly jpeg_decompress_struct source;
    public int Width => source.Image_width;
    public int Height => source.Image_height;
    public ExifComments Exif { get; }
    private int McuWidth => source.Comp_info.Take(source.Num_components).Max(c => c.H_samp_factor) * 8;
    private int McuHeight => source.Comp_info.Take(source.Num_components).Max(c => c.V_samp_factor) * 8;

    // 破損データを自動補完した結果で原本を上書きしない。
    private sealed class StrictErrors : jpeg_error_mgr
    {
        public override void emit_message(int level)
        {
            if (level < 0) throw new InvalidDataException(format_message());
        }
    }

    internal static jpeg_decompress_struct Open(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8 ||
            data[^2] != 0xff || data[^1] != 0xd9)
            throw new InvalidDataException("Incomplete JPEG or unsupported trailing data.");
        var reader = new jpeg_decompress_struct(new StrictErrors());
        reader.jpeg_stdio_src(new MemoryStream(data, false));
        // Exif、ICC、XMP、JPEG コメントなどをそのまま引き継ぐ。
        for (int i = 0xe0; i <= 0xef; i++) reader.jpeg_save_markers(i, 65535);
        reader.jpeg_save_markers(0xfe, 65535);
        reader.jpeg_read_header(true);
        return reader;
    }

    private static bool IsExif(jpeg_marker_struct m) =>
        m.Marker == 0xe1 && m.Data.AsSpan().StartsWith("Exif\0\0"u8);

    public JpegStamp(byte[] data)
    {
        bytes = data;
        source = Open(data);
        if (source.Jpeg_color_space is not (J_COLOR_SPACE.JCS_YCbCr or J_COLOR_SPACE.JCS_GRAYSCALE or J_COLOR_SPACE.JCS_RGB)
            || (long)Width * Height > StampSettings.MaxPixels || source.Data_precision != 8)
            throw new InvalidDataException("Unsupported JPEG color space, bit depth or dimensions.");
        if (source.Marker_list.Any(m => m.Marker == 0xe2 && m.Data.AsSpan().StartsWith("MPF\0"u8)))
            throw new InvalidDataException("Multi-picture JPEGs are not supported.");
        Exif = new ExifComments(source.Marker_list.SingleOrDefault(IsExif)?.Data);
    }

    public BitmapSource Preview(int limit) => StampRenderer.Decode(bytes, Exif.Orientation, limit, Width, Height);

    public StampPatch MakePatch(string film, Corner corner, StampStyle? style = null)
    {
        using var stream = new MemoryStream(bytes, false);
        var frame = new JpegBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand).Frames[0];
        if (frame.PixelWidth != Width || frame.PixelHeight != Height)
            throw new InvalidDataException("JPEG dimensions do not match.");
        return StampRenderer.Draw(frame, Exif.Orientation, film, corner, McuWidth, McuHeight, style ?? StampSettings.Defaults);
    }

    private jpeg_compress_struct Encoder(Stream output)
    {
        var writer = new jpeg_compress_struct(new StrictErrors());
        writer.jpeg_stdio_dest(output);
        // 画質の数値を推測せず、元の量子化テーブルと色差の間引き方を複製する。
        source.jpeg_copy_critical_parameters(writer);
        // 4:2:2 でも標準の 8×8 DCT を使用する。拡張の 16×8 DCT はライブラリが未対応。
        writer.do_fancy_downsampling = false;
        writer.Write_JFIF_header = false;
        writer.Write_Adobe_marker = false;
        return writer;
    }

    private jvirt_array<JBLOCK>[] CompressPatch(StampPatch patch)
    {
        using var temp = new MemoryStream();
        var writer = Encoder(temp);
        writer.Image_width = patch.Bounds.Width;
        writer.Image_height = patch.Bounds.Height;
        writer.Input_components = 3;
        writer.In_color_space = J_COLOR_SPACE.JCS_RGB;
        writer.jpeg_start_compress(true);
        int stride = patch.Bounds.Width * 3;
        byte[][] row = [new byte[stride]];
        for (int y = 0; y < patch.Bounds.Height; y++)
        {
            Buffer.BlockCopy(patch.Pixels, y * stride, row[0], 0, stride);
            writer.jpeg_write_scanlines(row, 1);
        }
        writer.jpeg_finish_compress();
        var part = Open(temp.ToArray());
        return part.jpeg_read_coefficients();
    }

    private void ReplaceBlocks(jvirt_array<JBLOCK>[] original, StampPatch patch)
    {
        var part = CompressPatch(patch);
        int mw = McuWidth, mh = McuHeight;
        var rect = patch.Bounds;
        // 色差を共有する最小単位 (MCU) ごとに、文字や影がかかる場所だけを対象にする。
        for (int y = 0; y < rect.Height; y += mh)
        for (int x = 0; x < rect.Width; x += mw)
        {
            bool touched = false;
            for (int r = y; !touched && r < Math.Min(y + mh, rect.Height); r++)
            for (int col = x; col < Math.Min(x + mw, rect.Width); col++)
                if (patch.Overlay[4 * (r * rect.Width + col) + 3] != 0) { touched = true; break; }
            if (!touched) continue;

            for (int c = 0; c < source.Num_components; c++)
            {
                var component = source.Comp_info[c];
                int sx = component.H_samp_factor, sy = component.V_samp_factor;
                for (int j = 0; j < sy && y + j * mh / sy < rect.Height; j++)
                {
                    var dst = original[c].Access((rect.Y + y) / mh * sy + j, 1)[0];
                    var src = part[c].Access(y / mh * sy + j, 1)[0];
                    for (int i = 0; i < sx && x + i * mw / sx < rect.Width; i++)
                        dst[(rect.X + x) / mw * sx + i] = src[x / mw * sx + i];
                }
            }
        }
    }

    // 実際に保存された係数と照合するため、端の埋め草を除く全ブロックを順番に集計する。
    private byte[] CoefficientDigest(jvirt_array<JBLOCK>[] blocks)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int mh = McuHeight;
        for (int c = 0; c < source.Num_components; c++)
        {
            var component = source.Comp_info[c];
            var line = new short[component.Width_in_blocks * 64];
            for (int y = 0; y * mh < Height * component.V_samp_factor; y++)
            {
                var row = blocks[c].Access(y, 1)[0];
                for (int x = 0; x < component.Width_in_blocks; x++)
                for (int k = 0; k < 64; k++)
                    line[64 * x + k] = row[x][k];
                hash.AppendData(MemoryMarshal.AsBytes(line.AsSpan()));
            }
        }
        return hash.GetHashAndReset();
    }

    internal byte[] Write(Stream output, string film, Corner corner, string[] films, StampStyle? style = null)
    {
        if (!films.Contains(film) || string.IsNullOrWhiteSpace(film))
            throw new InvalidOperationException("Select a film simulation.");
        if (Exif.HasFilm(films)) throw new InvalidOperationException("Film simulation already in Exif. Original kept.");
        byte[] updated = Exif.WithFilm(film);
        var patch = MakePatch(film, corner, style);
        int markerCount = source.Marker_list.Count;
        var blocks = source.jpeg_read_coefficients();
        if (source.Marker_list.Count != markerCount)
            throw new InvalidDataException("Unsupported metadata between JPEG scans.");
        ReplaceBlocks(blocks, patch);
        byte[] expected = CoefficientDigest(blocks);
        var writer = Encoder(output);
        writer.jpeg_write_coefficients(blocks);
        bool added = false;
        foreach (var marker in source.Marker_list)
        {
            if (IsExif(marker)) continue;
            if (!added && marker.Marker != 0xe0)
            {
                writer.jpeg_write_marker(0xe1, updated);
                added = true;
            }
            writer.jpeg_write_marker(marker.Marker, marker.Data);
        }
        if (!added) writer.jpeg_write_marker(0xe1, updated);
        // 全体の可逆符号化は必要だが、対象外の DCT 係数は再量子化しない。
        writer.jpeg_finish_compress();
        source.jpeg_finish_decompress();
        return expected;
    }

    // 一部のネットワーク共有では先頭がドットだと、置換後の写真にも隠し属性が残る。
    internal static string CreateTempPath(string fullPath) =>
        Path.Combine(Path.GetDirectoryName(fullPath)!, $"filmstamp-{Guid.NewGuid():N}.tmp");

    public static void Overwrite(string path, byte[] expected, string film, Corner corner, string[] films, StampStyle? style = null)
    {
        string fullPath = Path.GetFullPath(path);
        string temp = CreateTempPath(fullPath);
        using var input = File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (!StampSettings.IsJpeg(path) || !Matches(input, expected))
            throw new IOException("The file changed. Reopen it before stamping.");
        try
        {
            byte[] digest;
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                digest = new JpegStamp(expected).Write(output, film, corner, films, style);
                output.Flush(true);
            }
            var result = new JpegStamp(File.ReadAllBytes(temp));
            var original = Open(expected);
            if (result.Width != original.Image_width || result.Height != original.Image_height ||
                !result.Exif.UserComment.EndsWith(film, StringComparison.Ordinal) ||
                !result.Exif.WindowsComment.EndsWith(film, StringComparison.Ordinal) ||
                !digest.AsSpan().SequenceEqual(result.CoefficientDigest(result.source.jpeg_read_coefficients())))
                throw new InvalidDataException("Output verification failed.");
            result.source.jpeg_finish_decompress();
            using var current = File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (!Matches(current, expected)) throw new IOException("The original changed during processing.");
            // 同じフォルダーで検証済みのファイルに入れ替える。書き込み失敗時には原本を残す。
            File.Replace(temp, fullPath, null);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static bool Matches(Stream file, byte[] expected)
    {
        if (file.Length != expected.Length) return false;
        byte[] buffer = new byte[65536];
        int offset = 0;
        int count;
        while ((count = file.Read(buffer)) != 0)
        {
            if (!buffer.AsSpan(0, count).SequenceEqual(expected.AsSpan(offset, count))) return false;
            offset += count;
        }
        return offset == expected.Length;
    }
}
