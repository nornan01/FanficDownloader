using System.Net;
using System.Text.RegularExpressions;
using FanficDownloader.Core.Clients;
using FanficDownloader.Core.Models;
using FanficDownloader.Core.Parsers;
using Microsoft.Extensions.Logging;

namespace FanficDownloader.Core.Sources;

public class Ao3Source : IFanficSource
{
    private const string Host = "archiveofourown.org";
    // AO3 answers 403 to requests without a User-Agent
    private const string UserAgent = "FanficReader/1.0 (bot)";
    private const int MaxAttempts = 3;
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly Ao3Parser _parser;
    private readonly FlareSolverrClient _flare;
    private readonly ILogger<Ao3Source> _logger;

    public Ao3Source(HttpClient http, Ao3Parser parser, FlareSolverrClient flare, ILogger<Ao3Source> logger)
    {
        _http = http;
        _parser = parser;
        _flare = flare;
        _logger = logger;
    }

    public bool CanHandle(string url) => FindWorkId(url) != null;

    // The whole work is on one page, so chapter texts are loaded here too
    public async Task<Fanfic> GetFanficAsync(string url, string sessionId, CancellationToken ct)
    {
        var workId = FindWorkId(url)
            ?? throw new NotSupportedException($"Not a link to an AO3 work: {url}");
        var workUrl = $"https://{Host}/works/{workId}";

        _logger.LogInformation("Fetching AO3 work {Url}", workUrl);
        var html = await GetPageAsync($"{workUrl}?view_full_work=true&view_adult=true", sessionId, ct);

        var fanfic = _parser.Parse(html);
        fanfic.SourceUrl = workUrl;

        if (fanfic.Chapters.Count == 0 || fanfic.Chapters.Any(c => string.IsNullOrWhiteSpace(c.Text)))
            throw new InvalidOperationException($"AO3 returned a page without the full work text: {workUrl}");

        _logger.LogInformation("Parsed AO3 work {Url}. Chapters: {ChapterCount}", workUrl, fanfic.Chapters.Count);
        return fanfic;
    }

    public Task PopulateChaptersAsync(Fanfic fanfic, string sessionId, DownloadProgress progress, CancellationToken ct)
    {
        // Texts are already loaded by GetFanficAsync
        progress.TotalChapters = fanfic.Chapters.Count;
        progress.CompletedChapters = fanfic.Chapters.Count;
        return Task.CompletedTask;
    }

    // GetPageWithBrowserAsync closes its own session
    public Task DestroySessionAsync(string sessionId) => Task.CompletedTask;

    // Accepts /works/123, /works/123/chapters/456 and /collections/name/works/123
    private static string? FindWorkId(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        if (uri.Host != Host && uri.Host != "www." + Host)
            return null;

        var match = Regex.Match(uri.AbsolutePath, "/works/([0-9]+)(/|$)");
        return match.Success ? match.Groups[1].Value : null;
    }

    // Plain request first; if Cloudflare refuses it with 403, open the page in FlareSolverr's browser.
    // AO3 answers 429 when it gets too many requests: wait as long as it asks, then retry
    private async Task<string> GetPageAsync(string pageUrl, string sessionId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, pageUrl);
            request.Headers.Add("User-Agent", UserAgent);
            using var response = await _http.SendAsync(request, ct);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? DefaultRetryDelay;
                if (delay <= MaxRetryDelay)
                {
                    _logger.LogWarning("AO3 rate limit for {Url}. Attempt {Attempt}, waiting {Delay}",
                        pageUrl, attempt, delay);
                    await Task.Delay(delay, ct);
                    continue;
                }
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("AO3 answered 403 for {Url}. Switching to FlareSolverr", pageUrl);
                return await GetPageWithBrowserAsync(pageUrl, sessionId, ct);
            }

            response.EnsureSuccessStatusCode();

            // Works open only to registered users redirect to the login page
            if (response.RequestMessage?.RequestUri?.AbsolutePath.StartsWith("/users/login") == true)
                throw new InvalidOperationException($"This AO3 work is available only to registered users: {pageUrl}");

            return await response.Content.ReadAsStringAsync(ct);
        }
    }

    private async Task<string> GetPageWithBrowserAsync(string pageUrl, string sessionId, CancellationToken ct)
    {
        await _flare.EnsureSessionAsync(sessionId, ct);
        try
        {
            var html = await _flare.GetAsync(pageUrl, sessionId, ct);

            // GetAsync returns "" on any FlareSolverr failure
            if (string.IsNullOrWhiteSpace(html))
                throw new HttpRequestException($"FlareSolverr returned empty HTML for {pageUrl}");

            return html;
        }
        finally
        {
            await _flare.DestroySessionAsync(sessionId, CancellationToken.None);
        }
    }
}
