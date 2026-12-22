using Xunit;
using FanficDownloader.Core.Parsers;

namespace FanficDownloader.Tests;

public class FicbookParserTests
{
    [Fact]
    public void ParseChapterText_SplitsParagraphs()
    {
        // Arrange
        var html = """
        <div id="content">
        First paragraph

        Second paragraph
        </div>
        """;

        var parser = new FicbookParser();

        // Act
        var result = parser.ParseChapterText(html);

        // Assert
        Assert.Contains("<p>First paragraph</p>", result);
        Assert.Contains("<p>Second paragraph</p>", result);
    }
    
    [Fact]
    public void ParseChapterText_PreservesItalics()
    {
        // Arrange
        var html = """
        <div id="content">
        First paragraph with <i>italics</i>.
        </div>
        """;

        var parser = new FicbookParser();

        // Act
        var result = parser.ParseChapterText(html);

        // Assert
        Assert.Contains("<em>italics</em>", result);
    }

    /* REQUIREMENT FB-1: Italic or bold words inside a Ficbook text line stay in the same paragraph as the surrounding text instead of starting a new line. */
    [Fact]
    public void ParseChapterText_KeepsInlineFormattingInsideParagraph()
    {
        var html = """
        <div id="content">
        He said <i>quietly</i> and <b>left</b>.
        Next line
        </div>
        """;

        var result = new FicbookParser().ParseChapterText(html);

        Assert.Equal(
            "<p>He said <em>quietly</em> and <strong>left</strong>.</p>\n<p>Next line</p>\n",
            result);
    }

    /* REQUIREMENT FB-2: Italic or bold at the start or end of a Ficbook text line, or covering the whole line, stays in that line's paragraph. */
    [Fact]
    public void ParseChapterText_KeepsInlineFormattingAtParagraphEdges()
    {
        var html = """
        <div id="content"><i>Start</i> of line
        <b>Bold</b> start and <i>end</i>
        <i>Whole line</i>
        <span class="italic">Span</span> line
        Plain line
        </div>
        """;

        var result = new FicbookParser().ParseChapterText(html);

        Assert.Equal(
            "<p><em>Start</em> of line</p>\n" +
            "<p><strong>Bold</strong> start and <em>end</em></p>\n" +
            "<p><em>Whole line</em></p>\n" +
            "<p><em>Span</em> line</p>\n" +
            "<p>Plain line</p>\n",
            result);
    }

    /* REQUIREMENT FB-3: A Ficbook fanfic's status comes from its status badge: "В процессе" means not finished, "Завершён" means finished, and no badge means unknown (not finished by default). */
    [Theory]
    [InlineData("<div class=\"ds-label ds-label-status-in-progress\">В процессе</div>", false)]
    [InlineData("<div class=\"ds-label ds-label-status-finished\">Завершён</div>", true)]
    [InlineData("", null)]
    public void Parse_ReadsStatusFromBadge(string badge, bool? expected)
    {
        var html = $"<html><body><h1>Title</h1><section class=\"fanfic-badges\">{badge}</section></body></html>";

        var fanfic = new FicbookParser().Parse(html);

        Assert.Equal(expected, fanfic.IsFinished);
    }

    [Fact]
    public void Parse_ExtractsChapters()
    {
        var html = """
        <ul class="list-of-fanfic-parts">
            <li class="part">
                <a class="part-link" href="/readfic/123#part1">
                    <h3>Chapter One</h3>
                </a>
            </li>
            <li class="part">
                <a class="part-link" href="/readfic/123#part2">
                    <h3>Chapter Two</h3>
                </a>
            </li>
        </ul>
        """;

        var parser = new FicbookParser();

        var fanfic = parser.Parse(html);

        Assert.Equal(2, fanfic.Chapters.Count);
        Assert.Equal("Chapter One", fanfic.Chapters[0].Title);
        Assert.Equal("Chapter Two", fanfic.Chapters[1].Title);
    }

}