namespace FanficDownloader.Application.Models;

public class DownloadFileResult
{
    public byte[] Bytes { get; set; } = [];
    public string ContentType { get; set; } = "";
    public string FileName { get; set; } = "";

    // When the file was put into the cache; null when it was built just now.
    public DateTime? CachedAt { get; set; }
}
