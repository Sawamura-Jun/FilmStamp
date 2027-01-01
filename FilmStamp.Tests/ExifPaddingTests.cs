using System.IO;

namespace FilmStamp.Tests;

public class ExifPaddingTests
{
    private const int ThumbnailStart = 372;
    private const int PaddingStart = ThumbnailStart + 5;

    // 実写を同梱せず、X-T6 と同じ空白コメントと末尾の繰り返しを持つ Exif を組み立てる。
    private static byte[] CameraExif(int makerOffset = 78)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Tag(ushort id, ushort type, int count, int offset)
        {
            writer.Write(id);
            writer.Write(type);
            writer.Write(count);
            writer.Write(offset);
        }

        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8);
        writer.Write((ushort)2);
        Tag(0x010f, 2, 9, 38);
        Tag(0x8769, 4, 1, 48);
        writer.Write(342);
        writer.Write("FUJIFILM\0\0"u8);

        writer.Write((ushort)2);
        Tag(0x927c, 7, 8, makerOffset);
        Tag(0x9286, 7, 256, 86);
        writer.Write(0);
        writer.Write("MakerTag"u8);
        writer.Write(new byte[8]);
        writer.Write(new string(' ', 248).ToCharArray());

        writer.Write((ushort)2);
        Tag(0x0201, 4, 1, ThumbnailStart);
        Tag(0x0202, 4, 1, PaddingStart - ThumbnailStart);
        writer.Write(0);
        writer.Write(new byte[] { 0xff, 0xd8, 0x00, 0xff, 0xd9 });
        Assert.Equal(PaddingStart, stream.Position);
        while (stream.Length < 65460)
        {
            for (int i = 0; i < 128; i++)
            {
                writer.Write((byte)i);
                writer.Write((byte)(128 + i));
            }
        }
        stream.SetLength(65460);
        return [.. "Exif\0\0"u8, .. stream.ToArray()];
    }

    [Fact]
    public void FullCameraExifKeepsThumbnailAndMakerNote()
    {
        byte[] original = CameraExif();
        byte[] updated = new ExifComments(original).WithFilm("PROVIA");
        Assert.Equal(original.Length, updated.Length);
        // TIFF ヘッダーの索引位置を除き、サムネイルの末尾まで元のバイト列を保つ。
        Assert.Equal(original[14..(6 + PaddingStart)], updated[14..(6 + PaddingStart)]);
        var saved = new ExifComments(updated);
        Assert.Equal("PROVIA", saved.UserComment);
        Assert.Equal("PROVIA", saved.WindowsComment);
        Assert.True(saved.HasFilm(["PROVIA"]));
    }

    [Fact]
    public void RejectsUnrecognizedTrailingData()
    {
        byte[] data = CameraExif();
        data[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => new ExifComments(data).WithFilm("PROVIA"));
    }

    [Fact]
    public void RejectsPaddingReferencedByMakerNote()
    {
        byte[] data = CameraExif(makerOffset: PaddingStart + 1);
        Assert.Throws<InvalidDataException>(() => new ExifComments(data).WithFilm("PROVIA"));
    }

    [Fact]
    public void RejectsCommentLargerThanAvailableSpace()
    {
        var exif = new ExifComments(CameraExif());
        Assert.Throws<InvalidDataException>(() => exif.WithFilm(new string('a', 24000)));
    }
}
