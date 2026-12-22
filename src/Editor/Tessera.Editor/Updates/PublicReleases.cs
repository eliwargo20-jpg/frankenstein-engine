using System.Net;

namespace Tessera.Editor.Updates;

/// <summary>Reads releases anyone can see, without an account. The real one is <see cref="PublicReleases"/>; tests use a fake.</summary>
public interface IPublicReleases
{
    /// <summary>GitHub's description of the latest release, or null when the public can't see one (a private repository, or no release yet).</summary>
    /// <exception cref="HttpRequestException">GitHub could not be reached or refused.</exception>
    Task<string?> LatestAsync(string repository, CancellationToken cancel);

    Task DownloadAsync(Uri address, string path, CancellationToken cancel);
}

/// <summary>Asks GitHub over the internet. It sends only the program's name: no account, no token, nothing about the person or project.</summary>
public sealed class PublicReleases(TimeSpan? patience = null) : IPublicReleases
{
    /// <summary>A slow download may take as long as it needs; one that sends nothing for this long has stopped.</summary>
    private readonly TimeSpan _patience = patience ?? TimeSpan.FromMinutes(1);

    private static readonly HttpClient Http = Make();

    private static HttpClient Make()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FrankensteinEngine"); // GitHub refuses requests without a program name
        return http;
    }

    public async Task<string?> LatestAsync(string repository, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var answer = await Http.GetAsync($"https://api.github.com/repos/{repository}/releases/latest", limit.Token);
        if (answer.StatusCode == HttpStatusCode.NotFound) return null;
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsStringAsync(limit.Token);
    }

    public async Task DownloadAsync(Uri address, string path, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(_patience);
        using var answer = await Http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        answer.EnsureSuccessStatusCode();
        await using var file = File.Create(path);
        await using var content = await answer.Content.ReadAsStreamAsync(limit.Token);
        var part = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(part, limit.Token)) > 0)
        {
            limit.CancelAfter(_patience);
            await file.WriteAsync(part.AsMemory(0, read), limit.Token);
        }
    }
}
