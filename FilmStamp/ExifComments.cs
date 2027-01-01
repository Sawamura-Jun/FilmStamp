using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FilmStamp;

// Exif の先頭にある TIFF ヘッダーを基準に、タグの位置を読み書きする。
internal sealed class ExifComments
{
    private const ushort OrientationTag = 0x0112, ExifPointer = 0x8769;
    private const ushort UserTag = 0x9286, WindowsTag = 0x9c9c;
    private const int MaxTiffLength = 65533 - 6; // JPEG APP1 の上限から Exif 識別子を除いた長さ
    private readonly byte[] tiff;
    private readonly bool little;
    private readonly Directory root, exif;

    private record Directory(SortedDictionary<ushort, byte[]> Entries, int Next, int Offset);
    public int Orientation { get; }
    public string UserComment { get; }
    public string WindowsComment { get; }

    public ExifComments(byte[]? data)
    {
        tiff = data is null ? [73, 73, 42, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0] : data[6..];
        little = tiff.AsSpan().StartsWith("II"u8);
        if ((!little && !tiff.AsSpan().StartsWith("MM"u8)) || tiff.Length < 8 || U16(tiff, 2) != 42)
            throw Invalid();
        root = ReadDirectory(U32(tiff, 4));
        exif = root.Entries.TryGetValue(ExifPointer, out var pointer)
            ? ReadDirectory(Single(pointer, 4)) : new([], 0, 0);
        Orientation = root.Entries.TryGetValue(OrientationTag, out var tag) ? Single(tag, 3) : 1;
        if (Orientation is < 1 or > 8) throw Invalid();
        UserComment = ReadComment(exif, UserTag);
        WindowsComment = ReadComment(root, WindowsTag);
    }

    public bool HasFilm(IEnumerable<string> films)
    {
        static string Clean(string s) => string.Concat(s.Where(char.IsLetterOrDigit));
        string user = Clean(UserComment), windows = Clean(WindowsComment);
        return films.Select(Clean).Any(s => s.Length > 0 &&
            (user.Contains(s, StringComparison.OrdinalIgnoreCase) ||
             windows.Contains(s, StringComparison.OrdinalIgnoreCase)));
    }

    private static InvalidDataException Invalid() => new("Unsupported or damaged Exif. Original kept.");

    private int U16(byte[] bytes, int index) => little
        ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(index))
        : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(index));

    private int U32(byte[] bytes, int index) => checked((int)(little
        ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index))
        : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(index))));

    private int Single(byte[] entry, int type)
    {
        if (U16(entry, 2) != type || U32(entry, 4) != 1) throw Invalid();
        return type == 3 ? U16(entry, 8) : U32(entry, 8);
    }

    private Directory ReadDirectory(int offset)
    {
        if (offset < 8 || offset > tiff.Length - 6) throw Invalid();
        int count = U16(tiff, offset);
        if (count * 12 > tiff.Length - offset - 6) throw Invalid();
        var entries = new SortedDictionary<ushort, byte[]>();
        int p = offset + 2;
        for (int i = 0; i < count; i++, p += 12)
            if (!entries.TryAdd((ushort)U16(tiff, p), tiff[p..(p + 12)])) throw Invalid();
        return new(entries, U32(tiff, p), offset);
    }

    private string ReadComment(Directory dir, ushort tag)
    {
        if (!dir.Entries.TryGetValue(tag, out var entry)) return "";
        if (U16(entry, 2) is not (1 or 2 or 7)) throw Invalid();
        int length = U32(entry, 4);
        // 4バイト以下の値は参照先ではなく、タグの中に直接入っている。
        ReadOnlySpan<byte> bytes = length <= 4 ? entry.AsSpan(8, length)
            : tiff.AsSpan(U32(entry, 8), length);
        if (tag == WindowsTag)
            return Encoding.Unicode.GetString(bytes).TrimEnd('\0');

        Encoding encoding = new UTF8Encoding(false, true);
        if (bytes.StartsWith("UNICODE\0"u8))
        {
            bytes = bytes[8..];
            // BOM がない場合、英数字の並びから TIFF と異なるバイト順も判別する。
            bool le = little;
            if (bytes.StartsWith([(byte)0xff, (byte)0xfe])) le = true;
            else if (bytes.StartsWith([(byte)0xfe, (byte)0xff])) le = false;
            else
            {
                int balance = 0;
                for (int i = 0; i + 1 < bytes.Length; i += 2)
                {
                    if (bytes[i] == 0) balance--;
                    if (bytes[i + 1] == 0) balance++;
                }
                if (Math.Abs(balance) >= 3) le = balance > 0;
            }
            encoding = le ? Encoding.Unicode : Encoding.BigEndianUnicode;
        }
        else if (bytes.StartsWith("ASCII\0\0\0"u8) || bytes.StartsWith(new byte[8]))
            bytes = bytes[8..];
        else if (bytes.StartsWith("JIS\0\0\0\0\0"u8))
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            encoding = Encoding.GetEncoding(932);
            bytes = bytes[8..];
        }
        return encoding.GetString(bytes).TrimStart('\uFEFF').TrimEnd('\0');
    }

    // 索引と各タグの実データが、すべてサムネイルより前に収まることを調べる。
    private bool FitsBeforeThumbnail(Directory dir, int limit)
    {
        if (dir.Offset + 6 + 12 * dir.Entries.Count > limit) return false;
        foreach (var (tag, entry) in dir.Entries)
        {
            // 別の画像領域や追加の索引を指す形式は対象外にする。
            if (tag is 0x0111 or 0x0144 or 0x014a) return false;
            int width = U16(entry, 2) switch
            {
                1 or 2 or 6 or 7 => 1,
                3 or 8 => 2,
                4 or 9 or 11 => 4,
                5 or 10 or 12 => 8,
                _ => 0
            };
            long size = (long)width * U32(entry, 4);
            if (width == 0 || (size > 4 && U32(entry, 8) + size > limit)) return false;
        }
        return true;
    }

    private int? FujiPaddingStart()
    {
        if (root.Next == 0 || exif.Next != 0 ||
            !root.Entries.TryGetValue(0x010f, out var make) || U16(make, 2) != 2 || U32(make, 4) != 9 ||
            !tiff.AsSpan(U32(make, 8), 9).SequenceEqual("FUJIFILM\0"u8)) return null;

        var thumb = ReadDirectory(root.Next);
        if (thumb.Next != 0 || !thumb.Entries.TryGetValue(0x0201, out var offset) ||
            !thumb.Entries.TryGetValue(0x0202, out var length)) return null;
        int start = Single(offset, 4), size = Single(length, 4);
        if (size < 4 || start > tiff.Length - size || tiff[start] != 0xff || tiff[start + 1] != 0xd8 ||
            tiff[start + size - 2] != 0xff || tiff[start + size - 1] != 0xd9) return null;

        if (!FitsBeforeThumbnail(root, start) || !FitsBeforeThumbnail(exif, start) ||
            !FitsBeforeThumbnail(thumb, start)) return null;
        // GPS と相互運用情報は別の索引に格納されている。
        foreach (var (dir, tag) in new[] { (root, 0x8825), (exif, 0xa005) })
        {
            if (!dir.Entries.TryGetValue((ushort)tag, out var pointer)) continue;
            var sub = ReadDirectory(Single(pointer, 4));
            if (sub.Next != 0 || !FitsBeforeThumbnail(sub, start)) return null;
        }

        // X-T6 の実写で確認した 00 80 01 81 … 7F FF の反復以外は再利用しない。
        var padding = tiff.AsSpan(start + size);
        if (padding.Length < 256) return null;
        for (int i = 0; i < padding.Length; i++)
            if (padding[i] != (i % 256) / 2 + (i % 2) * 128) return null;
        return start + size;
    }

    public byte[] WithFilm(string film)
    {
        // カメラが空のコメント欄をスペースで埋めている場合は、名称だけを記録する。
        static string Append(string old, string name) => string.IsNullOrWhiteSpace(old) ? name : old + "\r\n" + name;
        string text = Append(UserComment, film);
        byte[] user = text.All(char.IsAscii)
            ? [.. "ASCII\0\0\0"u8, .. Encoding.ASCII.GetBytes(text + "\0")]
            : [.. "UNICODE\0"u8, .. (little ? Encoding.Unicode : Encoding.BigEndianUnicode).GetBytes("\uFEFF" + text + "\0")];
        byte[] windows = Encoding.Unicode.GetBytes(Append(WindowsComment, film) + "\0");

        // 既存のデータを移動するとメーカー独自情報内の位置がずれるため、新しい索引だけを末尾に追加する。
        using var output = new MemoryStream();
        output.Write(tiff);
        int Add(byte[] data)
        {
            if (output.Position % 2 != 0) output.WriteByte(0);
            int offset = checked((int)output.Position);
            output.Write(data);
            return offset;
        }

        byte[] Number(int number, int width = 4)
        {
            byte[] bytes = new byte[width];
            if (width == 2) BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)number));
            else BinaryPrimitives.WriteInt32LittleEndian(bytes, number);
            if (!little) Array.Reverse(bytes);
            return bytes;
        }

        byte[] Entry(ushort tag, int type, int count, byte[] value) =>
            [.. Number(tag, 2), .. Number(type, 2), .. Number(count), .. value];

        int WriteDirectory(Directory dir, params byte[][] replacements)
        {
            var entries = new SortedDictionary<ushort, byte[]>(dir.Entries);
            foreach (var e in replacements) entries[(ushort)U16(e, 0)] = e;
            int offset = Add(Number(entries.Count, 2));
            foreach (byte[] e in entries.Values) output.Write(e);
            output.Write(Number(dir.Next));
            return offset;
        }

        void WriteComments()
        {
            int sub = WriteDirectory(exif, Entry(UserTag, 7, user.Length, Number(Add(user))));
            byte[] xp = windows.Length > 4 ? Number(Add(windows)) : [.. windows, .. new byte[4 - windows.Length]];
            int first = WriteDirectory(root, Entry(ExifPointer, 4, 1, Number(sub)), Entry(WindowsTag, 1, windows.Length, xp));
            output.Position = 4;
            output.Write(Number(first));
        }

        WriteComments();
        if (output.Length > MaxTiffLength && FujiPaddingStart() is int start)
        {
            // 末尾への追記を取り消し、確認済みの空き領域に合わせて参照位置を計算し直す。
            output.SetLength(tiff.Length);
            output.Position = start;
            WriteComments();
        }
        if (output.Length > MaxTiffLength)
            throw new InvalidDataException("Not enough room in the Exif segment. Original kept.");
        return [.. "Exif\0\0"u8, .. output.ToArray()];
    }
}
