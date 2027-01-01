using System.IO;

namespace FilmStamp;

internal enum Corner { TopLeft, TopRight, BottomLeft, BottomRight }

// プレビューと保存処理に同じ時点の設定を渡す。値の単位はすべてパーセント。
internal sealed record StampStyle(double TextSize, double Margin, double Opacity);

internal static class StampSettings
{
    // タイトルバーに表示するウィンドウ名。
    public const string WindowTitle = "FilmStamp v1.0.0";
    public const string Font = "Georgia";
    public static readonly StampStyle Defaults = new(1.5, 2.0, 65);
    public const double MinTextSize = 0.5, MaxTextSize = 5;
    public const double MinMargin = 0.5, MaxMargin = 8;
    public const int MinOpacity = 1, MaxOpacity = 100;
    public const int PreviewDelayMs = 120;
    public const int PreviewSize = 1600;
    public const int ThumbnailSize = 100;
    public const int MaxPixels = 110_000_000;
    public const Corner DefaultCorner = Corner.BottomRight;
    public const string DefaultFilm = "Velvia";

    public static string[] ReadFilms()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "FilmStamp.ini");
        var names = File.ReadAllLines(path).Select(s => s.Trim())
            .Where(s => s.Length > 0 && s[0] is not (';' or '#'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0)
            throw new InvalidDataException("No film simulations in FilmStamp.ini.");
        return names;
    }

    public static bool IsJpeg(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".jpe";
}
