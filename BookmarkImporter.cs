using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NegaheNO.WebBrowser;

internal static partial class BookmarkImporter
{
    private static readonly Regex AnchorRegex = new(
        @"<A\b(?<attrs>[^>]*)>(?<title>.*?)</A\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex HrefRegex = new(
        """\bHREF\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s>]+))""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<BookmarkEntry> Read(string path)
    {
        var content = File.ReadAllText(path);
        var extension = Path.GetExtension(path);
        return extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
            ? ReadJson(content)
            : ReadHtml(content);
    }

    private static List<BookmarkEntry> ReadHtml(string content)
    {
        var bookmarks = new List<BookmarkEntry>();
        foreach (Match anchor in AnchorRegex.Matches(content))
        {
            var href = HrefRegex.Match(anchor.Groups["attrs"].Value);
            if (!href.Success)
                continue;

            var url = WebUtility.HtmlDecode(href.Groups["value"].Value).Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
                continue;

            var title = WebUtility.HtmlDecode(Regex.Replace(anchor.Groups["title"].Value, "<[^>]+>", "")).Trim();
            bookmarks.Add(new BookmarkEntry(uri.AbsoluteUri, string.IsNullOrWhiteSpace(title) ? uri.Host : title));
        }

        return DistinctByUrl(bookmarks);
    }

    private static List<BookmarkEntry> ReadJson(string content)
    {
        using var document = JsonDocument.Parse(content);
        var bookmarks = new List<BookmarkEntry>();
        CollectBookmarks(document.RootElement, bookmarks);
        return DistinctByUrl(bookmarks);
    }

    private static void CollectBookmarks(JsonElement element, List<BookmarkEntry> bookmarks)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var url = element.TryGetProperty("url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String
                ? urlElement.GetString()
                : null;
            if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Scheme is "http" or "https")
            {
                var title = element.TryGetProperty("name", out var nameElement)
                    && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : element.TryGetProperty("title", out var titleElement)
                        && titleElement.ValueKind == JsonValueKind.String
                        ? titleElement.GetString()
                        : uri.Host;
                bookmarks.Add(new BookmarkEntry(uri.AbsoluteUri, title ?? uri.Host));
            }

            foreach (var property in element.EnumerateObject())
                CollectBookmarks(property.Value, bookmarks);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                CollectBookmarks(child, bookmarks);
        }
    }

    private static List<BookmarkEntry> DistinctByUrl(IEnumerable<BookmarkEntry> bookmarks) =>
        bookmarks
            .GroupBy(bookmark => bookmark.Url, BrowserUrlComparer.Instance)
            .Select(group => group.First())
            .ToList();
}

internal sealed class ImportedCredential(string url, string username, string password)
{
    public string Url { get; } = url;
    public string Username { get; } = username;
    public string Password { get; } = password;
}

internal static class PasswordCsvImporter
{
    private static readonly Dictionary<string, string[]> ColumnNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["url"] = ["url", "origin", "website", "login_uri"],
        ["username"] = ["username", "user name", "login_username"],
        ["password"] = ["password", "login_password"]
    };

    public static List<ImportedCredential> Read(string path)
    {
        using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        return Parse(reader.ReadToEnd());
    }

    internal static List<ImportedCredential> Parse(string csv)
    {
        var rows = ParseRows(csv);
        if (rows.Count < 2)
            throw new InvalidDataException("The selected CSV file does not contain any password rows.");

        var headers = rows[0].Select((value, index) => (value: value.Trim(), index))
            .ToDictionary(item => item.value, item => item.index, StringComparer.OrdinalIgnoreCase);
        var columns = ColumnNames.ToDictionary(
            field => field.Key,
            field => field.Value.Select(header => headers.TryGetValue(header, out var index) ? index : -1)
                .Where(index => index >= 0)
                .DefaultIfEmpty(-1)
                .First(),
            StringComparer.Ordinal);

        if (columns.Values.Any(index => index < 0))
            throw new InvalidDataException("The CSV must include URL/origin, username, and password columns.");

        var result = new List<ImportedCredential>();
        foreach (var row in rows.Skip(1))
        {
            var url = GetField(row, columns["url"]).Trim();
            var username = GetField(row, columns["username"]);
            var password = GetField(row, columns["password"]);
            if (password.Length == 0
                || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
                continue;

            result.Add(new ImportedCredential(uri.GetLeftPart(UriPartial.Authority), username, password));
        }

        if (result.Count == 0)
            throw new InvalidDataException("No valid HTTP/HTTPS password entries were found in this CSV file.");

        return result;
    }

    private static string GetField(IReadOnlyList<string> row, int index) =>
        index >= 0 && index < row.Count ? row[index] : "";

    private static List<List<string>> ParseRows(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var quoted = false;

        for (var index = 0; index < csv.Length; index++)
        {
            var character = csv[index];
            if (quoted)
            {
                if (character == '"' && index + 1 < csv.Length && csv[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (character == '"')
                    quoted = false;
                else
                    field.Append(character);
            }
            else if (character == '"' && field.Length == 0)
                quoted = true;
            else if (character == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (character is '\r' or '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                if (row.Any(value => value.Length > 0))
                    rows.Add(row);
                row = [];
                if (character == '\r' && index + 1 < csv.Length && csv[index + 1] == '\n')
                    index++;
            }
            else
                field.Append(character);
        }

        if (quoted)
            throw new InvalidDataException("The selected CSV file contains an unterminated quoted field.");

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
