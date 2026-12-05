using System.Security.Cryptography;
using System.Text.Json;
using NegaheNO.WebBrowser;

var passed = 0;
var tests = new (string Name, Action Run)[]
{
    ("HTML bookmark import decodes and filters URLs", TestHtmlBookmarkImport),
    ("Browser JSON bookmark import walks nested folders", TestJsonBookmarkImport),
    ("CSV password import handles quoted commas and quotes", TestCsvPasswordImport),
    ("Password vault encrypts credentials with Windows DPAPI", TestPasswordVault),
    ("Drive merge respects bookmark deletes and history clears", TestDriveMerge),
    ("Drive merge respects individually cleared history", TestDriveHistoryDeletion),
    ("Bookmark identity preserves case-sensitive paths", TestBookmarkUrlComparison),
    ("Drive payload excludes passwords and downloads", TestDrivePayloadScope),
    ("Browser profiles isolate their local browser stores", TestProfileIsolation),
    ("Installed builds use a separate data root from development builds", TestInstalledDataRootIsolation),
    ("Unhandled browser exceptions are written to a diagnostic log", TestBrowserDiagnostics),
    ("All-time browsing-data clearing avoids an invalid minimum date", TestClearBrowsingDataStartTime),
    ("Release checker accepts only newer tagged installer releases", TestBrowserUpdateChecker),
    ("Loading indicator is limited to web address navigation", TestLoadingIndicatorAddressFilter),
    ("Tab sessions restore valid URLs and tab metadata", TestTabSessionPersistence)
};

foreach (var test in tests)
{
    test.Run();
    Console.WriteLine($"PASS {test.Name}");
    passed++;
}

Console.WriteLine($"{passed} focused browser integration checks passed.");

static void TestHtmlBookmarkImport()
{
    var file = WriteTempFile(".html", """
        <!DOCTYPE NETSCAPE-Bookmark-file-1>
        <DL><p><DT><A HREF="https://example.com/?q=one&amp;two=three">One &amp; Two</A>
        <DT><A HREF="javascript:alert(1)">Not a bookmark</A>
        <DT><A HREF='https://example.com/?q=one&amp;two=three'>Duplicate</A></DL>
        """);
    try
    {
        var bookmarks = BookmarkImporter.Read(file);
        Equal(1, bookmarks.Count);
        Equal("https://example.com/?q=one&two=three", bookmarks[0].Url);
        Equal("One & Two", bookmarks[0].Title);
    }
    finally
    {
        File.Delete(file);
    }
}

static void TestJsonBookmarkImport()
{
    var file = WriteTempFile(".json", """
        {"roots":{"bookmark_bar":{"children":[
          {"type":"url","name":"Example","url":"https://example.com"},
          {"type":"folder","children":[{"type":"url","name":"Nested","url":"https://nested.example/path"}]}
        ]}}}
        """);
    try
    {
        var bookmarks = BookmarkImporter.Read(file);
        Equal(2, bookmarks.Count);
        Equal("Nested", bookmarks[1].Title);
        Equal("https://nested.example/path", bookmarks[1].Url);
    }
    finally
    {
        File.Delete(file);
    }
}

static void TestCsvPasswordImport()
{
    var entries = PasswordCsvImporter.Parse(
        "name,url,username,password,note\r\n" +
        "Example,https://example.com/login,user,\"p,a\"\"ss\",note\r\n");
    Equal(1, entries.Count);
    Equal("https://example.com", entries[0].Url);
    Equal("user", entries[0].Username);
    Equal("p,a\"ss", entries[0].Password);

    Throws<InvalidDataException>(() => PasswordCsvImporter.Parse("not,a,password,file\r\n"));
    Throws<InvalidDataException>(() => PasswordCsvImporter.Parse(
        "url,username\r\nhttps://example.com,alice\r\n"));
}

static void TestPasswordVault()
{
    var directory = Path.Combine(Path.GetTempPath(), "negahe-browser-vault-test-" + Guid.NewGuid().ToString("N"));
    var path = Path.Combine(directory, "vault.json");
    try
    {
        var vault = new PasswordVault(path);
        vault.Import([new ImportedCredential("https://example.com", "alice", "not-plain-text")]);
        var onDisk = File.ReadAllText(path);
        False(onDisk.Contains("not-plain-text", StringComparison.Ordinal));
        False(onDisk.Contains("alice", StringComparison.Ordinal));

        var reopened = new PasswordVault(path);
        var secret = reopened.Decrypt(reopened.Credentials.Single());
        Equal("alice", secret.Username);
        Equal("not-plain-text", secret.Password);
        Throws<CryptographicException>(() => WindowsDataProtection.Unprotect([1, 2, 3]));
    }
    finally
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}

static void TestDriveMerge()
{
    var now = DateTimeOffset.UtcNow;
    var local = new BrowserSyncData
    {
        Bookmarks = [NewBookmark("https://deleted.example", now.AddMinutes(-2)),
            NewBookmark("https://local.example", now),
            NewBookmark("https://example.com/Path", now),
            NewBookmark("https://example.com/path", now)],
        History = [new HistoryEntry("https://old.example", "old", now.AddMinutes(-1)),
            new HistoryEntry("https://new.example", "new", now.AddMinutes(1))],
        HistoryClearedAt = now,
        Settings = new BrowserSettings { SearchEngine = "Bing", UpdatedAt = now.AddMinutes(1) }
    };
    var remote = new BrowserSyncData
    {
        DeletedBookmarks = [new BookmarkTombstone("https://deleted.example", now.AddMinutes(-1))],
        Bookmarks = [NewBookmark("https://remote.example", now)],
        History = [new HistoryEntry("https://old.example", "old", now.AddMinutes(-1)),
            new HistoryEntry("https://remote.example", "remote", now.AddMinutes(2))],
        Settings = new BrowserSettings { SearchEngine = "DuckDuckGo", UpdatedAt = now }
    };

    var merged = GoogleDriveSync.Merge(local, remote);
    False(merged.Bookmarks.Any(item => item.Url == "https://deleted.example"));
    True(merged.Bookmarks.Any(item => item.Url == "https://local.example"));
    True(merged.Bookmarks.Any(item => item.Url == "https://remote.example"));
    True(merged.Bookmarks.Any(item => item.Url == "https://example.com/Path"));
    True(merged.Bookmarks.Any(item => item.Url == "https://example.com/path"));
    Equal(2, merged.History.Count);
    Equal("Bing", merged.Settings.SearchEngine);
    Equal(now, merged.HistoryClearedAt);
}

static void TestDriveHistoryDeletion()
{
    var visited = DateTimeOffset.UtcNow;
    var clearedEntry = new HistoryEntry("https://example.com", "Example", visited);
    var local = new BrowserSyncData
    {
        DeletedHistoryEntries = [clearedEntry]
    };
    var remote = new BrowserSyncData
    {
        History = [clearedEntry]
    };
    var merged = GoogleDriveSync.Merge(local, remote);
    Equal(0, merged.History.Count);
    Equal(1, merged.DeletedHistoryEntries.Count);
}

static void TestDrivePayloadScope()
{
    var data = new BrowserSyncData
    {
        Bookmarks = [NewBookmark("https://example.com", DateTimeOffset.UtcNow)],
        History = [new HistoryEntry("https://example.com", "Example", DateTimeOffset.UtcNow)],
        Settings = new BrowserSettings { SearchEngine = "Google" }
    };
    var payload = JsonSerializer.Serialize(data);
    True(payload.Contains("bookmarks", StringComparison.OrdinalIgnoreCase));
    True(payload.Contains("history", StringComparison.OrdinalIgnoreCase));
    True(payload.Contains("searchEngine", StringComparison.OrdinalIgnoreCase));
    False(payload.Contains("password", StringComparison.OrdinalIgnoreCase));
    False(payload.Contains("downloads", StringComparison.OrdinalIgnoreCase));
}

static void TestBookmarkUrlComparison()
{
    var comparer = BrowserUrlComparer.Instance;
    True(comparer.Equals("https://EXAMPLE.com/path", "https://example.com/path"));
    False(comparer.Equals("https://example.com/Path", "https://example.com/path"));
}

static void TestProfileIsolation()
{
    var directory = Path.Combine(Path.GetTempPath(), "negahe-browser-profiles-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        var registry = new BrowserProfileRegistry(directory);
        var personal = registry.Default;
        var work = registry.Create("Work");
        False(personal.DataFolder.Equals(work.DataFolder, StringComparison.OrdinalIgnoreCase));
        False(personal.PasswordVaultFile.Equals(work.PasswordVaultFile, StringComparison.OrdinalIgnoreCase));
        False(personal.WebViewDataFolder.Equals(work.WebViewDataFolder, StringComparison.OrdinalIgnoreCase));
        False(personal.SessionFile.Equals(work.SessionFile, StringComparison.OrdinalIgnoreCase));
        var reopened = new BrowserProfileRegistry(directory);
        Equal("Work", reopened.Profiles.Single(item => item.Id == work.Id).Name);
        Throws<InvalidOperationException>(() => registry.Create("work"));
    }
    finally
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}

static void TestInstalledDataRootIsolation()
{
    var localAppData = Path.Combine(Path.GetTempPath(), "negahe-data-root-test");
    var developmentRoot = BrowserForm.ResolveDataRootFolder(localAppData, installedBuild: false);
    var installedRoot = BrowserForm.ResolveDataRootFolder(localAppData, installedBuild: true);
    Equal(Path.Combine(localAppData, "NegaheNO Web Browser"), developmentRoot);
    Equal(Path.Combine(developmentRoot, "InstalledV3"), installedRoot);
    False(installedRoot.Equals(Path.Combine(developmentRoot, "Installed"), StringComparison.OrdinalIgnoreCase));
    False(installedRoot.Equals(Path.Combine(developmentRoot, "InstalledV2"), StringComparison.OrdinalIgnoreCase));
    False(developmentRoot.Equals(installedRoot, StringComparison.OrdinalIgnoreCase));
}

static void TestBrowserDiagnostics()
{
    var directory = Path.Combine(Path.GetTempPath(), "negahe-diagnostics-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        var exception = new InvalidOperationException("test diagnostic");
        var path = BrowserDiagnostics.TryLog(exception, directory, out var failure);
        True(path is not null);
        Equal<string?>(null, failure);
        True(File.ReadAllText(path!).Contains("test diagnostic", StringComparison.Ordinal));
    }
    finally
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}

static void TestClearBrowsingDataStartTime()
{
    var now = new DateTime(2026, 12, 5, 13, 0, 0, DateTimeKind.Local);
    Equal<DateTime?>(null, BrowserForm.GetClearBrowsingDataStartTime(3, now));
    Equal<DateTime?>(now.AddHours(-1), BrowserForm.GetClearBrowsingDataStartTime(0, now));
    Throws<ArgumentOutOfRangeException>(() => BrowserForm.GetClearBrowsingDataStartTime(-1, now));
}

static void TestBrowserUpdateChecker()
{
    using var document = JsonDocument.Parse("""
        {
          "tag_name":"v1.0.4",
          "assets":[{"name":"NegaheNO-WebBrowser-Setup-1.0.4.exe"}]
        }
        """);
    var update = BrowserUpdateChecker.ParseLatestRelease(document.RootElement, new Version(1, 0, 3));
    True(update is not null);
    Equal(new Version(1, 0, 4), update!.Version);
    Equal("https://github.com/negahenopchelp-cmd/NegaheNO-Web-Browser/releases/tag/v1.0.4",
        update.ReleasePageUrl.AbsoluteUri);
    Equal<BrowserUpdate?>(null,
        BrowserUpdateChecker.ParseLatestRelease(document.RootElement, new Version(1, 0, 4, 0)));
}

static void TestLoadingIndicatorAddressFilter()
{
    True(BrowserForm.ShouldShowLoadingIndicator("https://example.com"));
    True(BrowserForm.ShouldShowLoadingIndicator("http://example.com"));
    False(BrowserForm.ShouldShowLoadingIndicator("about:blank"));
    False(BrowserForm.ShouldShowLoadingIndicator(""));
    False(BrowserForm.ShouldShowLoadingIndicator("not a URL"));

    var navigation = new LoadingNavigationState();
    False(navigation.OnNavigationStarting("https://restored.example"));
    navigation.Request();
    True(navigation.OnNavigationStarting("https://typed.example"));
    True(navigation.OnNavigationStarting("https://redirected.example"));
    navigation.Complete();
    False(navigation.OnNavigationStarting("https://clicked-link.example"));
    navigation.Request();
    False(navigation.OnNavigationStarting("about:blank"));
}

static void TestTabSessionPersistence()
{
    var directory = Path.Combine(Path.GetTempPath(), "negahe-browser-session-test-" + Guid.NewGuid().ToString("N"));
    var store = new BrowserTabSessionStore(Path.Combine(directory, "tabs.json"));
    try
    {
        store.Save(new BrowserWindowSession
        {
            ActiveTabIndex = 1,
            Tabs =
            [
                new BrowserTabSession { Address = "https://example.com", IsPinned = true },
                new BrowserTabSession { Address = "https://work.example/path", Group = "Work" },
                new BrowserTabSession { Address = "javascript:alert(1)" }
            ]
        });
        var restored = store.Load();
        Equal(2, restored.Tabs.Count);
        Equal(1, restored.ActiveTabIndex);
        True(restored.Tabs[0].IsPinned);
        Equal("Work", restored.Tabs[1].Group);
        Equal("https://work.example/path", restored.Tabs[1].Address);
    }
    finally
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}

static BookmarkEntry NewBookmark(string url, DateTimeOffset updatedAt) =>
    new(url, url) { UpdatedAt = updatedAt };

static string WriteTempFile(string extension, string contents)
{
    var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + extension);
    File.WriteAllText(file, contents);
    return file;
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
}

static void True(bool value)
{
    if (!value)
        throw new InvalidOperationException("Expected true.");
}

static void False(bool value) => True(!value);

static void Throws<TException>(Action action) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}
