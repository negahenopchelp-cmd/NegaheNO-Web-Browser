using System.Text.Json;

namespace NegaheNO.WebBrowser;

internal sealed record BrowserUpdate(Version Version, Uri ReleasePageUrl, string InstallerAssetName);

internal static class BrowserUpdateChecker
{
    private const string Repository = "negahenopchelp-cmd/NegaheNO-Web-Browser";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public static async Task<BrowserUpdate?> CheckAsync(
        Version currentVersion, CancellationToken cancellationToken = default)
    {
        using var response = await HttpClient.GetAsync(
            LatestReleaseApiUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return ParseLatestRelease(document.RootElement, currentVersion);
    }

    internal static BrowserUpdate? ParseLatestRelease(JsonElement release, Version currentVersion)
    {
        var tag = release.GetProperty("tag_name").GetString();
        if (string.IsNullOrWhiteSpace(tag) || !Version.TryParse(tag.TrimStart('v'), out var version))
            throw new JsonException("The latest release has an invalid version tag.");

        var assetName = $"NegaheNO-WebBrowser-Setup-{version.ToString(3)}.exe";
        var hasInstaller = release.GetProperty("assets").EnumerateArray()
            .Any(asset => string.Equals(asset.GetProperty("name").GetString(), assetName, StringComparison.Ordinal));
        if (!hasInstaller)
            return null;

        var current = new Version(currentVersion.Major, currentVersion.Minor,
            Math.Max(0, currentVersion.Build));
        return version > current
            ? new BrowserUpdate(version,
                new Uri($"https://github.com/{Repository}/releases/tag/{Uri.EscapeDataString(tag)}"),
                assetName)
            : null;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NegaheNO-WebBrowser/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}
