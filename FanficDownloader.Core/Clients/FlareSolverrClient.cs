using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;


namespace FanficDownloader.Core.Clients;

public class FlareSolverrClient
{
    private readonly HttpClient _http;
    private readonly ILogger<FlareSolverrClient> _logger;
   
    public FlareSolverrClient(HttpClient http, ILogger<FlareSolverrClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<string> GetAsync(string url, string sessionId, CancellationToken ct)
    {
        
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _logger.LogInformation("FlareSolverr request started for {Url}", url);
        var payload = new
        {
            cmd = "request.get",
            url = url,
            maxTimeout = 60000,
            session = sessionId
        };

        var json = JsonSerializer.Serialize(payload);

        try
        {
            var resp = await _http.PostAsync(
                "/v1", 
                new StringContent(json, Encoding.UTF8, "application/json"),
                ct
            );

            var body = await resp.Content.ReadAsStringAsync(ct);
            sw.Stop();
            _logger.LogInformation(
                                    "FlareSolverr responded. Url={Url}, Status={Status}, TimeMs={Time}",
                                    url,
                                    resp.StatusCode,
                                    sw.ElapsedMilliseconds);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("FlareSolverr returned non-success status {StatusCode} for {Url}",
                    resp.StatusCode, url);
            }

            using var doc = JsonDocument.Parse(body);
            
            if (!doc.RootElement.TryGetProperty("solution", out var solution) ||
                        !solution.TryGetProperty("response", out var responseElement))
            {
                _logger.LogError(
                    "FlareSolverr unexpected JSON structure for {Url}",
                    url);

                _logger.LogError("Invalid FlareSolverr response format for {Url}", url);
                return "";
            }

            var response = responseElement.GetString();

            if (string.IsNullOrEmpty(response))
            {
                _logger.LogWarning("FlareSolverr returned empty response for {Url}", url);
            }

            _logger.LogInformation("FlareSolverr request finished for {Url}", url);
            return response!;
        }
        catch (JsonException ex)
        {
            sw.Stop();

            _logger.LogError(
                ex,
                "FlareSolverr JSON parse error for {Url}",
                url);

            return "";
        }
        catch (Exception ex)
        {
            sw.Stop();

            _logger.LogError(
                ex,
                "FlareSolverr request failed for {Url}",
                url);
            return "";
        }
            
    }
    // Without a session every following request fails anyway, so stop the download here
    // with a clear reason instead of failing later with an unrelated error.
    public async Task EnsureSessionAsync(string sessionId, CancellationToken ct)
    {
        if (!await SendSessionCommandAsync("sessions.create", sessionId, ct))
            throw new HttpRequestException($"FlareSolverr could not create session {sessionId}");
    }

    public async Task<bool> DestroySessionAsync(string sessionId, CancellationToken ct)
    {
        return await SendSessionCommandAsync("sessions.destroy", sessionId, ct);
    }

    // A leaked session leaves a ~150 MB Chrome profile behind in the FlareSolverr
    // container, so a failed command must be visible in the logs, not assumed to work.
    private async Task<bool> SendSessionCommandAsync(string cmd, string sessionId, CancellationToken ct)
    {
        var payload = new
        {
            cmd = cmd,
            session = sessionId
        };

        var json = JsonSerializer.Serialize(payload);

        try
        {
            var resp = await _http.PostAsync(
                "/v1",
                new StringContent(json, Encoding.UTF8, "application/json"),
                ct
            );

            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogError(
                    "FlareSolverr {Cmd} failed for session {Session}. Status={Status}, Body={Body}",
                    cmd, sessionId, resp.StatusCode, body);
                return false;
            }

            // FlareSolverr answers 200 even when the command itself failed,
            // so the status field in the body is the authoritative result.
            using var doc = JsonDocument.Parse(body);

            if (doc.RootElement.TryGetProperty("status", out var status) &&
                status.GetString() != "ok")
            {
                doc.RootElement.TryGetProperty("message", out var message);

                _logger.LogError(
                    "FlareSolverr {Cmd} reported failure for session {Session}. Status={Status}, Message={Message}",
                    cmd, sessionId, status.GetString(), message.ValueKind == JsonValueKind.String ? message.GetString() : "");
                return false;
            }

            _logger.LogInformation("FlareSolverr {Cmd} succeeded for session {Session}", cmd, sessionId);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogInformation("FlareSolverr {Cmd} cancelled for session {Session}", cmd, sessionId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FlareSolverr {Cmd} failed for session {Session}", cmd, sessionId);
            return false;
        }
    }
}
