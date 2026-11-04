using Xunit;
using FanficDownloader.Core.Utils;

namespace FanficDownloader.Tests;

public class FileNameHelperTests
{
    /* REQUIREMENT FN-1: The file name sent by the bot is transliterated to Latin, and words of the title stay separated by '_' instead of being glued together. */
    [Theory]
    [InlineData("Ещё я хочу ещё")]
    [InlineData("Ещё_я_хочу_ещё")]
    public void BuildHttpSafeFileName_SeparatesWordsWithUnderscore(string title)
    {
        var name = FileNameHelper.BuildHttpSafeFileName(title, "epub");

        Assert.Equal("esche_ya_hochu_esche.epub", name);
    }

    /* REQUIREMENT FN-2: The bot's file name for a title goes through BuildSafeFileName and then BuildHttpSafeFileName, and the result keeps the words separated. */
    [Fact]
    public void BotFileNamePipeline_KeepsWordsSeparated()
    {
        var stored = FileNameHelper.BuildSafeFileName("Ещё я хочу ещё", "epub");

        var sent = FileNameHelper.BuildHttpSafeFileName(Path.GetFileNameWithoutExtension(stored), "epub");

        Assert.Equal("esche_ya_hochu_esche.epub", sent);
    }

    /* REQUIREMENT FN-3: Punctuation is dropped without leaving doubled or edge underscores in the name. */
    [Fact]
    public void BuildHttpSafeFileName_CollapsesUnderscoresAroundPunctuation()
    {
        var name = FileNameHelper.BuildHttpSafeFileName(" Глава 1: Кто я? ", "txt");

        Assert.Equal("glava_1_kto_ya.txt", name);
    }

    /* REQUIREMENT FN-4: Names longer than 80 characters are cut without a trailing '_'. */
    [Fact]
    public void BuildHttpSafeFileName_TruncatesWithoutTrailingUnderscore()
    {
        var title = new string('a', 79) + " bcd";

        var name = FileNameHelper.BuildHttpSafeFileName(title, "txt");

        Assert.Equal(new string('a', 79) + ".txt", name);
    }

    /* REQUIREMENT FN-5: A title with nothing usable left still yields a valid file name. */
    [Theory]
    [InlineData("")]
    [InlineData("???")]
    public void BuildHttpSafeFileName_FallsBackWhenTitleIsEmpty(string title)
    {
        var name = FileNameHelper.BuildHttpSafeFileName(title, "epub");

        Assert.Equal("fanfic.epub", name);
    }
}
