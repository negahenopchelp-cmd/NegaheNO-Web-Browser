using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NegaheNO.WebBrowser;

internal sealed class GoogleAccountClient(string dataFolder)
{
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string DriveScope = "https://www.googleapis.com/auth/drive.appdata";
    private readonly string _clientIdPath = Path.Combine(dataFolder, "google-client-id.txt");
    private readonly string _refreshTokenPath = Path.Combine(dataFolder, "google-refresh-token.bin");
    private readonly string _emailPath = Path.Combine(dataFolder, "google-account-email.txt");
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromMinutes(3) };
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpiresAt;

    public string? ClientId => File.Exists(_clientIdPath) ? File.ReadAllText(_clientIdPath).Trim() : null;
    public string? AccountEmail => File.Exists(_emailPath) ? File.ReadAllText(_emailPath).Trim() : null;
    public bool IsConnected => File.Exists(_refreshTokenPath);

    public void SaveClientId(string value)
    {
        var clientId = value.Trim();
        if (clientId.Length == 0 || !clientId.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal))
            throw new ArgumentException("Enter a Google OAuth client ID for a Desktop app.");

        SaveAtomically(_clientIdPath, Encoding.UTF8.GetBytes(clientId));
    }

    public async Task SignInAsync(CancellationToken cancellationToken = default)
    {
        var clientId = ClientId;
        if (string.IsNullOrWhiteSpace(clientId))
            throw new InvalidOperationException("Set up a Google OAuth client ID before signing in.");

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var redirectUri = $"http://127.0.0.1:{port}/";
            var verifier = CreateRandomString();
            var state = CreateRandomString();
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var authorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth?" +
                FormEncode(new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["redirect_uri"] = redirectUri,
                    ["response_type"] = "code",
                    ["scope"] = $"openid email {DriveScope}",
                    ["state"] = state,
                    ["code_challenge"] = challenge,
                    ["code_challenge_method"] = "S256",
                    ["access_type"] = "offline",
                    ["prompt"] = "consent"
                });

            Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            var (query, target) = await ReadCallbackAsync(connection, timeout.Token);

            var parameters = ParseQuery(query);
            if (!parameters.TryGetValue("state", out var returnedState)
                || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(returnedState),
                    Encoding.UTF8.GetBytes(state)))
            {
                await WriteCallbackResponseAsync(connection, "Sign-in could not be verified. Return to NegaheNO Browser.");
                throw new InvalidOperationException("Google sign-in state validation failed.");
            }

            if (parameters.TryGetValue("error", out var error))
            {
                await WriteCallbackResponseAsync(connection, "Google sign-in was cancelled. You can close this tab.");
                throw new InvalidOperationException($"Google sign-in was not completed: {error}.");
            }

            if (!parameters.TryGetValue("code", out var authorizationCode))
            {
                await WriteCallbackResponseAsync(connection, "Google did not return an authorization code. Return to NegaheNO Browser.");
                throw new InvalidOperationException("Google sign-in did not return an authorization code.");
            }

            await WriteCallbackResponseAsync(connection, "Google sign-in received. You can close this tab.");
            var tokens = await ExchangeCodeAsync(
                authorizationCode, redirectUri, verifier, clientId, timeout.Token);
            _accessToken = tokens.AccessToken;
            _accessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn - 60);
            if (!string.IsNullOrWhiteSpace(tokens.RefreshToken))
                SaveRefreshToken(tokens.RefreshToken);

            var email = await FetchAccountEmailAsync(tokens.AccessToken, timeout.Token);
            if (string.IsNullOrWhiteSpace(email))
                throw new InvalidDataException("Google sign-in succeeded, but Google did not return an account email.");
            SaveAtomically(_emailPath, Encoding.UTF8.GetBytes(email));
        }
        finally
        {
            listener.Stop();
        }
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(_accessToken)
            && DateTimeOffset.UtcNow < _accessTokenExpiresAt)
            return _accessToken;

        if (!File.Exists(_refreshTokenPath))
            throw new InvalidOperationException("Sign in to your Google account to sync browser data.");

        var protectedToken = File.ReadAllBytes(_refreshTokenPath);
        var refreshBytes = WindowsDataProtection.Unprotect(protectedToken);
        try
        {
            var refreshToken = Encoding.UTF8.GetString(refreshBytes);
            using var response = await _httpClient.PostAsync(
                TokenEndpoint,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = ClientId ?? throw new InvalidOperationException("Google OAuth client ID is missing."),
                    ["refresh_token"] = refreshToken,
                    ["grant_type"] = "refresh_token"
                }),
                cancellationToken);
            var json = await ReadResponseAsync(response, "Refreshing Google sign-in");
            var tokens = ParseTokenResponse(json);
            _accessToken = tokens.AccessToken;
            _accessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn - 60);
            return _accessToken;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(refreshBytes);
        }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        _accessToken = null;
        _accessTokenExpiresAt = default;
        byte[]? refreshBytes = null;
        try
        {
            if (File.Exists(_refreshTokenPath))
            {
                var protectedToken = File.ReadAllBytes(_refreshTokenPath);
                refreshBytes = WindowsDataProtection.Unprotect(protectedToken);
                var refreshToken = Encoding.UTF8.GetString(refreshBytes);
                using var response = await _httpClient.PostAsync(
                    "https://oauth2.googleapis.com/revoke",
                    new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken }),
                    cancellationToken);
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"Google token revocation failed ({(int)response.StatusCode}).");
            }
        }
        finally
        {
            if (refreshBytes is not null)
                CryptographicOperations.ZeroMemory(refreshBytes);
            if (File.Exists(_refreshTokenPath))
                File.Delete(_refreshTokenPath);
            if (File.Exists(_emailPath))
                File.Delete(_emailPath);
        }
    }

    private async Task<(string AccessToken, string? RefreshToken, int ExpiresIn)> ExchangeCodeAsync(
        string code, string redirectUri, string verifier, string clientId, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.PostAsync(
            TokenEndpoint,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["code"] = code,
                ["code_verifier"] = verifier,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code"
            }),
            cancellationToken);
        var json = await ReadResponseAsync(response, "Completing Google sign-in");
        return ParseTokenResponse(json);
    }

    private async Task<string?> FetchAccountEmailAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var json = await ReadResponseAsync(response, "Reading the Google account profile");
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("email", out var email) ? email.GetString() : null;
    }

    private void SaveRefreshToken(string refreshToken)
    {
        var bytes = Encoding.UTF8.GetBytes(refreshToken);
        try
        {
            SaveAtomically(_refreshTokenPath, WindowsDataProtection.Protect(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static async Task<(string Query, string Target)> ReadCallbackAsync(
        TcpClient client, CancellationToken cancellationToken)
    {
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync(cancellationToken);
        if (requestLine is null || requestLine.Length > 8192)
            throw new InvalidOperationException("Google sign-in returned an invalid browser callback.");

        var parts = requestLine.Split(' ', 3);
        if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.Ordinal))
            throw new InvalidOperationException("Google sign-in returned an invalid browser callback.");
        var target = parts[1];
        if (!target.StartsWith("/", StringComparison.Ordinal))
            throw new InvalidOperationException("Google sign-in returned an invalid callback path.");
        while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 })
        {
        }

        var queryStart = target.IndexOf('?');
        return (queryStart < 0 ? "" : target[(queryStart + 1)..], target);
    }

    private static async Task WriteCallbackResponseAsync(TcpClient client, string message)
    {
        var body = $"<!doctype html><meta charset=\"utf-8\"><title>NegaheNO Browser</title><p>{WebUtility.HtmlEncode(message)}</p>";
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
        var stream = client.GetStream();
        await stream.WriteAsync(header);
        await stream.WriteAsync(bodyBytes);
        await stream.FlushAsync();
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=', 2);
            result[Uri.UnescapeDataString(pair[0].Replace('+', ' '))] =
                pair.Length == 1 ? "" : Uri.UnescapeDataString(pair[1].Replace('+', ' '));
        }
        return result;
    }

    private static string FormEncode(IReadOnlyDictionary<string, string> values) =>
        string.Join("&", values.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

    private static string CreateRandomString() =>
        Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (string AccessToken, string? RefreshToken, int ExpiresIn) ParseTokenResponse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return (
            root.GetProperty("access_token").GetString()
                ?? throw new InvalidDataException("Google returned an empty access token."),
            root.TryGetProperty("refresh_token", out var refreshToken) ? refreshToken.GetString() : null,
            root.TryGetProperty("expires_in", out var expiresIn) ? expiresIn.GetInt32() : 3600);
    }

    private static async Task<string> ReadResponseAsync(HttpResponseMessage response, string operation)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"{operation} failed ({(int)response.StatusCode} {response.ReasonPhrase}): {body}");
        return body;
    }

    private static void SaveAtomically(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        File.WriteAllBytes(temporaryPath, bytes);
        File.Move(temporaryPath, path, overwrite: true);
    }
}
