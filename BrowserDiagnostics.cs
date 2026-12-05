namespace NegaheNO.WebBrowser;

internal static class BrowserDiagnostics
{
    public static string? TryLog(Exception exception, string dataFolder, out string? failure)
    {
        var path = Path.Combine(dataFolder, "browser-errors.log");
        try
        {
            Directory.CreateDirectory(dataFolder);
            File.AppendAllText(path,
                $"[{DateTimeOffset.Now:O}]{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
            failure = null;
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure = ex.Message;
            return null;
        }
    }
}
