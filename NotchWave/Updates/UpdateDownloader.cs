using System.Net.Http;
using Velopack.Sources;

namespace NotchWave.Updates;

/// <summary>Small feed requests have a real deadline; large packages keep their own budget.</summary>
internal sealed class UpdateDownloader : IFileDownloader
{
    private static readonly HttpClient Metadata = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(4),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    }) { Timeout = TimeSpan.FromSeconds(8) };
    private readonly HttpClientFileDownloader packages = new();

    public Task DownloadFile(string url, string targetFile, Action<int> progress,
        IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default)
        => packages.DownloadFile(url, targetFile, progress, headers, timeout, cancelToken);

    public async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("NotchWave-Updater/1.0");
        if (headers != null)
            foreach (var header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        using var response = await Metadata.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync();
    }

    public async Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        => System.Text.Encoding.UTF8.GetString(await DownloadBytes(url, headers, timeout));
}
