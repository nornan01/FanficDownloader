using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using FanficDownloader.Core.Clients;
using FanficDownloader.Core.Parsers;
using FanficDownloader.Core.Sources;
using Microsoft.Extensions.Logging.Abstractions;

namespace FanficDownloader.Tests;

public class Ao3Tests
{
    private const string WorkUrl = "https://archiveofourown.org/works/123";

    private static string Page(string chapterCount, string chapters, string endNotes = "") => $"""
        <dl class="work meta group">
          <dd class="rating tags"><ul><li><a class="tag">General Audiences</a></li></ul></dd>
          <dd class="warning tags"><ul><li><a class="tag">No Warnings</a></li></ul></dd>
          <dd class="fandom tags"><ul><li><a class="tag">Tom &amp; Jerry</a></li></ul></dd>
          <dd class="relationship tags"><ul><li><a class="tag">Tom/Jerry</a></li></ul></dd>
          <dd class="freeform tags"><ul><li><a class="tag">Fluff</a></li><li><a class="tag">Angst</a></li></ul></dd>
          <dd class="stats"><dl class="stats"><dd class="words">1,234</dd><dd class="chapters">{chapterCount}</dd></dl></dd>
        </dl>
        <div id="workskin">
          <div class="preface group">
            <h2 class="title heading"> My Work </h2>
            <h3 class="byline heading"><a rel="author" href="/users/a">Author</a></h3>
            <div class="summary module"><blockquote class="userstuff"><p>One<br>two</p><p>Three</p></blockquote></div>
            <div class="notes module"><blockquote class="userstuff"><p>Work note</p></blockquote></div>
          </div>
          <div id="chapters" role="article">{chapters}</div>
          {endNotes}
        </div>
        """;

    private const string SingleChapter = """
        <h3 class="landmark heading" id="work">Work Text:</h3>
        <div class="userstuff"><p align="justify">Only text</p></div>
        """;

    private const string TwoChapters = """
        <div class="chapter" id="chapter-1">
          <div class="chapter preface group">
            <h3 class="title"><a href="#">Chapter 1</a>: Start</h3>
            <div id="notes" class="notes module"><blockquote class="userstuff"><p>Before</p></blockquote></div>
          </div>
          <div class="userstuff module" role="article">
            <h3 class="landmark heading" id="work">Chapter Text</h3>
            <p>Hello&nbsp;<i>world</i> &amp; co<br><font>kept</font><script>bad()</script></p><hr>
            <blockquote>Quote</blockquote><img src="http://x/y.png" alt="cat">
          </div>
          <div class="chapter preface group">
            <div class="end notes module"><blockquote class="userstuff"><p>After</p></blockquote></div>
          </div>
        </div>
        <div class="chapter" id="chapter-2">
          <div class="chapter preface group"><h3 class="title"><a href="#">Chapter 2</a></h3></div>
          <div class="userstuff module" role="article"><p>Second</p></div>
        </div>
        """;

    /* REQUIREMENT AO3-1: The AO3 work header fills title, authors, fandoms, pairings, rating, size, tags, plain-text description and notes. */
    [Fact]
    public void Parse_ReadsWorkHeader()
    {
        var fanfic = new Ao3Parser().Parse(Page("1/1", SingleChapter));

        Assert.Equal("My Work", fanfic.Title);
        Assert.Equal(["Author"], fanfic.Authors);
        Assert.Equal(["Tom & Jerry"], fanfic.Fandoms);
        Assert.Equal(["Tom/Jerry"], fanfic.Pairings);
        Assert.Equal("General Audiences", fanfic.Rating);
        Assert.Equal("1,234 words, 1/1 chapters", fanfic.Size);
        Assert.Equal(["Fluff", "Angst"], fanfic.Tags);
        Assert.Equal(["No Warnings"], fanfic.OtherTags);
        Assert.Equal("One\ntwo\nThree", fanfic.Description);
        Assert.Equal("<p>Work note</p>", fanfic.Notes);
    }

    /* REQUIREMENT AO3-2: An AO3 work is finished only when the posted and planned chapter counts match. */
    [Theory]
    [InlineData("2/2", true)]
    [InlineData("2/5", false)]
    [InlineData("2/?", false)]
    [InlineData("", null)]
    public void Parse_ReadsStatusFromChapterCount(string chapterCount, bool? expected)
        => Assert.Equal(expected, new Ao3Parser().Parse(Page(chapterCount, SingleChapter)).IsFinished);

    /* REQUIREMENT AO3-3: Each chapter of a multi-chapter work keeps its own title, text and notes, and the text is valid XHTML without scripts. */
    [Fact]
    public void Parse_ReadsMultipleChapters()
    {
        var chapters = new Ao3Parser().Parse(Page("2/2", TwoChapters)).Chapters;

        Assert.Equal(["Chapter 1: Start", "Chapter 2"], chapters.Select(c => c.Title));
        Assert.Equal("<p>Before</p>", chapters[0].StartNotes);
        Assert.Equal("<p>After</p>", chapters[0].EndNotes);
        Assert.Equal("<p>Second</p>", chapters[1].Text);

        var body = XElement.Parse($"<body>{chapters[0].Text}</body>");
        Assert.Contains("<em>world</em>", chapters[0].Text);
        Assert.Contains("kept", body.Value);
        Assert.Contains("[Image: cat]", body.Value);
        Assert.DoesNotContain("bad()", body.Value);
        Assert.DoesNotContain("Chapter Text", body.Value);
    }

    /* REQUIREMENT AO3-4: A one-chapter work, which has no chapter block on the page, becomes one chapter named after the work. */
    [Fact]
    public void Parse_ReadsSingleChapterWork()
    {
        var chapter = Assert.Single(new Ao3Parser().Parse(Page("1/1", SingleChapter)).Chapters);

        Assert.Equal("My Work", chapter.Title);
        Assert.Equal("<p>Only text</p>", chapter.Text);
    }

    /* REQUIREMENT AO3-5: End notes of the whole work follow the last chapter unless they repeat a chapter's end notes. */
    [Theory]
    [InlineData("Bye", "<p>Bye</p>")]
    [InlineData("After", null)]
    public void Parse_AddsWorkEndNotesOnce(string note, string? expected)
    {
        var endNotes = $"<div id=\"work_endnotes\"><blockquote class=\"userstuff\"><p>{note}</p></blockquote></div>";

        var chapters = new Ao3Parser().Parse(Page("2/2", TwoChapters, endNotes)).Chapters;

        Assert.Equal(expected, chapters[1].EndNotes);
    }

    /* REQUIREMENT AO3-6: Only links to a work on archiveofourown.org are accepted. */
    [Theory]
    [InlineData("https://archiveofourown.org/works/123", true)]
    [InlineData("https://archiveofourown.org/works/123/chapters/456?view_adult=true", true)]
    [InlineData("https://archiveofourown.org/collections/abc/works/123", true)]
    [InlineData("https://archiveofourown.org/users/someone", false)]
    [InlineData("https://evil.example/archiveofourown.org/works/123", false)]
    public void CanHandle_AcceptsOnlyWorkLinks(string url, bool expected)
        => Assert.Equal(expected, MakeSource(new StubHandler()).CanHandle(url));

    /* REQUIREMENT AO3-7: After a 429 answer the page is requested again, the whole work is loaded from one page, and every request has a User-Agent. */
    [Fact]
    public async Task GetFanficAsync_RetriesAfterRateLimit()
    {
        var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        limited.Headers.Add("Retry-After", "0");
        var handler = new StubHandler(limited, Ok(Page("2/2", TwoChapters)));

        var fanfic = await MakeSource(handler).GetFanficAsync(WorkUrl + "/chapters/456", "s", CancellationToken.None);

        Assert.Equal(WorkUrl, fanfic.SourceUrl);
        Assert.Equal(2, fanfic.Chapters.Count);
        Assert.Equal(
            [WorkUrl + "?view_full_work=true&view_adult=true", WorkUrl + "?view_full_work=true&view_adult=true"],
            handler.Requests);
    }

    /* REQUIREMENT AO3-8: A work that redirects to the login page fails with a clear error instead of producing an empty file. */
    [Fact]
    public async Task GetFanficAsync_FailsForRegisteredOnlyWork()
    {
        var login = Ok("<html></html>");
        login.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://archiveofourown.org/users/login?restricted=true");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => MakeSource(new StubHandler(login)).GetFanficAsync(WorkUrl, "s", CancellationToken.None));

        Assert.Contains("registered users", error.Message);
    }

    /* REQUIREMENT AO3-9: When AO3 refuses the plain request with 403, the page is opened through FlareSolverr and its session is closed. */
    [Fact]
    public async Task GetFanficAsync_UsesFlareSolverrAfter403()
    {
        var flare = new FlareStub(Page("2/2", TwoChapters));
        var source = MakeSource(new StubHandler(new HttpResponseMessage(HttpStatusCode.Forbidden)), flare);

        var fanfic = await source.GetFanficAsync(WorkUrl, "s", CancellationToken.None);

        Assert.Equal(2, fanfic.Chapters.Count);
        Assert.Equal(["sessions.create", "request.get", "sessions.destroy"], flare.Commands);
    }

    /* REQUIREMENT AO3-10: An empty FlareSolverr answer is reported as an error, and its session is still closed. */
    [Fact]
    public async Task GetFanficAsync_FailsWhenFlareSolverrReturnsNothing()
    {
        var flare = new FlareStub("");
        var source = MakeSource(new StubHandler(new HttpResponseMessage(HttpStatusCode.Forbidden)), flare);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => source.GetFanficAsync(WorkUrl, "s", CancellationToken.None));

        Assert.Equal("sessions.destroy", flare.Commands[^1]);
    }

    private static Ao3Source MakeSource(HttpMessageHandler handler, FlareStub? flare = null)
    {
        var flareHttp = new HttpClient(flare ?? new FlareStub("")) { BaseAddress = new Uri("http://flare") };
        return new(
            new HttpClient(handler),
            new Ao3Parser(),
            new FlareSolverrClient(flareHttp, NullLogger<FlareSolverrClient>.Instance),
            NullLogger<Ao3Source>.Instance);
    }

    private sealed class FlareStub(string html) : HttpMessageHandler
    {
        public List<string> Commands { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Commands.Add(body.RootElement.GetProperty("cmd").GetString()!);
            return Ok(JsonSerializer.Serialize(new { status = "ok", solution = new { response = html } }));
        }
    }

    private static HttpResponseMessage Ok(string html)
        => new(HttpStatusCode.OK) { Content = new StringContent(html) };

    private sealed class StubHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new(responses);
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.NotEmpty(request.Headers.UserAgent);
            Requests.Add(request.RequestUri!.ToString());
            var response = _responses.Dequeue();
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }
}
