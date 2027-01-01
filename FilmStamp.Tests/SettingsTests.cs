namespace FilmStamp.Tests;

public class SettingsTests
{
    // タイトルに表示するバージョンを配布するアセンブリと照合する。
    [Fact]
    public void WindowTitleIncludesFilmStampVersion()
    {
        var version = typeof(StampSettings).Assembly.GetName().Version!;
        Assert.Equal(StampSettings.WindowTitle, $"FilmStamp v{version.ToString(3)}");
    }
}
