namespace FilmStamp.Tests;

public class SettingsTests
{
    // タイトルバーに表示する文字列が StampSettings に集約されていることを確認する。
    [Fact]
    public void WindowTitleIsFilmStamp() => Assert.Equal("FilmStamp", StampSettings.WindowTitle);
}
