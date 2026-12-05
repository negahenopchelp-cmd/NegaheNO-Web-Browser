namespace NegaheNO.WebBrowser;

internal sealed class BrowserUrlComparer : IEqualityComparer<string>
{
    public static BrowserUrlComparer Instance { get; } = new();

    public bool Equals(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);

    public int GetHashCode(string value) =>
        StringComparer.Ordinal.GetHashCode(Normalize(value) ?? "");

    private static string? Normalize(string? value)
    {
        if (value is null)
            return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            return value;

        var normalized = new UriBuilder(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = uri.IdnHost.ToLowerInvariant()
        };
        return normalized.Uri.AbsoluteUri;
    }
}
