using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace NegaheNO.WebBrowser;

internal sealed class GoogleDriveSync(GoogleAccountClient account, string profileId)
{
    private readonly string _syncFileName = profileId == "default"
        ? "negahe-browser-sync.json"
        : $"negahe-browser-sync-{profileId}.json";
    private const int ChunkSize = 256 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private readonly GoogleAccountClient _account = account;
    private readonly HttpClient _httpClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    public async Task<BrowserSyncData> SyncAsync(
        BrowserSyncData localData, CancellationToken cancellationToken = default)
    {
        var accessToken = await _account.GetAccessTokenAsync(cancellationToken);
        var remoteFile = await FindSyncFileAsync(accessToken, cancellationToken);
        var merged = remoteFile is null
            ? localData
            : Merge(localData, await ReadSyncFileAsync(accessToken, remoteFile.Value.Id, cancellationToken));

        merged.UpdatedAt = DateTimeOffset.UtcNow;
        await UploadAsync(accessToken, merged, remoteFile?.Id, cancellationToken);
        return merged;
    }

    internal static BrowserSyncData Merge(BrowserSyncData local, BrowserSyncData remote)
    {
        var tombstones = local.DeletedBookmarks.Concat(remote.DeletedBookmarks)
            .GroupBy(entry => entry.Url, BrowserUrlComparer.Instance)
            .Select(group => group.MaxBy(entry => entry.UpdatedAt)!)
            .ToList();
        var newestTombstoneByUrl = tombstones.ToDictionary(entry => entry.Url, entry => entry.UpdatedAt,
            BrowserUrlComparer.Instance);
        var bookmarks = local.Bookmarks.Concat(remote.Bookmarks)
            .GroupBy(entry => entry.Url, BrowserUrlComparer.Instance)
            .Select(group => group.MaxBy(entry => entry.UpdatedAt)!)
            .Where(entry => !newestTombstoneByUrl.TryGetValue(entry.Url, out var deletedAt)
                || entry.UpdatedAt > deletedAt)
            .ToList();

        var deletedHistory = local.DeletedHistoryEntries.Concat(remote.DeletedHistoryEntries)
            .GroupBy(entry => (entry.Url, entry.VisitedAt))
            .Select(group => group.First())
            .ToList();
        var history = local.History.Concat(remote.History)
            .GroupBy(entry => (entry.Url, entry.VisitedAt))
            .Select(group => group.First())
            .Where(entry => entry.VisitedAt > (local.HistoryClearedAt > remote.HistoryClearedAt
                ? local.HistoryClearedAt : remote.HistoryClearedAt))
            .Where(entry => !deletedHistory.Any(deleted => deleted.VisitedAt == entry.VisitedAt
                && BrowserUrlComparer.Instance.Equals(deleted.Url, entry.Url)))
            .OrderByDescending(entry => entry.VisitedAt)
            .ToList();
        var settings = remote.Settings.UpdatedAt > local.Settings.UpdatedAt ? remote.Settings : local.Settings;
        var historyClearedAt = local.HistoryClearedAt > remote.HistoryClearedAt
            ? local.HistoryClearedAt : remote.HistoryClearedAt;

        return new BrowserSyncData
        {
            Bookmarks = bookmarks,
            DeletedBookmarks = tombstones,
            History = history,
            DeletedHistoryEntries = deletedHistory,
            HistoryClearedAt = historyClearedAt,
            Settings = settings,
            UpdatedAt = local.UpdatedAt > remote.UpdatedAt ? local.UpdatedAt : remote.UpdatedAt
        };
    }

    private async Task<(string Id, DateTimeOffset ModifiedAt)?> FindSyncFileAsync(
        string accessToken, CancellationToken cancellationToken)
    {
        var url = "https://www.googleapis.com/drive/v3/files?spaces=appDataFolder" +
            "&fields=files%28id%2Cname%2CmodifiedTime%29&pageSize=100";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        using var document = JsonDocument.Parse(await ReadResponseAsync(response, "Listing Google Drive app data"));
        if (!document.RootElement.TryGetProperty("files", out var files))
            return null;

        var candidates = files.EnumerateArray()
            .Where(file => file.TryGetProperty("name", out var name)
                && name.GetString() == _syncFileName)
            .Select(file => (
                Id: file.GetProperty("id").GetString()!,
                ModifiedAt: file.TryGetProperty("modifiedTime", out var modifiedAt)
                    && DateTimeOffset.TryParse(modifiedAt.GetString(), out var parsed)
                    ? parsed : DateTimeOffset.MinValue))
            .OrderByDescending(file => file.ModifiedAt)
            .ToArray();
        return candidates.Length == 0 ? null : candidates[0];
    }

    private async Task<BrowserSyncData> ReadSyncFileAsync(
        string accessToken, string fileId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}?alt=media");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var json = await ReadResponseAsync(response, "Downloading browser data from Google Drive");
        var data = JsonSerializer.Deserialize<BrowserSyncData>(json, JsonOptions)
            ?? throw new InvalidDataException("The saved Google Drive browser data is empty or invalid.");
        data.Bookmarks ??= [];
        data.DeletedBookmarks ??= [];
        data.History ??= [];
        data.DeletedHistoryEntries ??= [];
        data.Settings ??= new BrowserSettings();
        return data;
    }

    private async Task UploadAsync(
        string accessToken, BrowserSyncData data, string? fileId, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(data, JsonOptions);
        var metadata = fileId is null
            ? JsonSerializer.SerializeToUtf8Bytes(new
            {
                name = _syncFileName,
                mimeType = "application/json",
                parents = new[] { "appDataFolder" }
            }, JsonOptions)
            : "{}"u8.ToArray();
        var path = fileId is null
            ? "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&fields=id"
            : $"https://www.googleapis.com/upload/drive/v3/files/{Uri.EscapeDataString(fileId)}?uploadType=resumable";
        var method = fileId is null ? HttpMethod.Post : HttpMethod.Patch;

        using var start = new HttpRequestMessage(method, path);
        start.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        start.Headers.Add("X-Upload-Content-Type", "application/json");
        start.Headers.Add("X-Upload-Content-Length", payload.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.Content = new ByteArrayContent(metadata);
        start.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json; charset=utf-8");
        using var startResponse = await _httpClient.SendAsync(start, cancellationToken);
        await EnsureSuccessAsync(startResponse, "Starting Google Drive upload");
        if (!startResponse.Headers.TryGetValues("Location", out var locations)
            || !Uri.TryCreate(locations.FirstOrDefault(), UriKind.Absolute, out var uploadUri))
            throw new HttpRequestException("Google Drive did not return a resumable upload URL.");

        for (var offset = 0; offset < payload.Length;)
        {
            var count = Math.Min(ChunkSize, payload.Length - offset);
            using var chunk = new HttpRequestMessage(HttpMethod.Put, uploadUri);
            chunk.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            chunk.Content = new ByteArrayContent(payload, offset, count);
            chunk.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            chunk.Content.Headers.ContentRange =
                new ContentRangeHeaderValue(offset, offset + count - 1, payload.Length);

            using var chunkResponse = await _httpClient.SendAsync(chunk, cancellationToken);
            if (chunkResponse.StatusCode == HttpStatusCode.PermanentRedirect)
            {
                if (offset + count >= payload.Length)
                    throw new HttpRequestException("Google Drive did not finish the browser-data upload.");
                offset += count;
                continue;
            }

            await EnsureSuccessAsync(chunkResponse, "Uploading browser data to Google Drive");
            offset += count;
        }
    }

    private static async Task<string> ReadResponseAsync(HttpResponseMessage response, string operation)
    {
        var body = await response.Content.ReadAsStringAsync();
        await EnsureSuccessAsync(response, operation, body);
        return body;
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response, string operation, string? responseBody = null)
    {
        if (response.IsSuccessStatusCode)
            return;

        var body = responseBody ?? await response.Content.ReadAsStringAsync();
        throw new HttpRequestException(
            $"{operation} failed ({(int)response.StatusCode} {response.ReasonPhrase}): {body}");
    }
}

internal sealed class BrowserSyncData
{
    public List<BookmarkEntry> Bookmarks { get; set; } = [];
    public List<BookmarkTombstone> DeletedBookmarks { get; set; } = [];
    public List<HistoryEntry> History { get; set; } = [];
    public List<HistoryEntry> DeletedHistoryEntries { get; set; } = [];
    public DateTimeOffset HistoryClearedAt { get; set; }
    public BrowserSettings Settings { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class BrowserSettings
{
    public string SearchEngine { get; set; } = "Google";
    public string HomePageUrl { get; set; } = "";
    public List<string> StartupUrls { get; set; } = [];
    public int DefaultZoomPercent { get; set; } = 100;
    public int DefaultFontSize { get; set; }
    public bool ShowBookmarksBar { get; set; } = true;
    public Dictionary<string, int> KeyboardShortcuts { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
}
