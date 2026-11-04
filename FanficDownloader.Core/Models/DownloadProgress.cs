namespace FanficDownloader.Core.Models;

public class DownloadProgress
{
    public int TotalChapters { get; set; }
    public int CompletedChapters { get; set; }

    // Called once the fanfic description is known, before chapters are downloaded,
    // so the caller can show it while the download continues. Not called for cached files.
    public Func<Fanfic, Task>? OnInfoReady { get; init; }
}
