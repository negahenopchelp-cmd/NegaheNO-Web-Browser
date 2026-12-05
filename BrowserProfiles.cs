using System.Text.Json;
using System.Text.RegularExpressions;

namespace NegaheNO.WebBrowser;

internal sealed class BrowserProfile(string id, string name, string dataFolder)
{
    public string Id { get; } = id;
    public string Name { get; set; } = name;
    public string DataFolder { get; } = dataFolder;
    public string BrowserDataFile => Path.Combine(DataFolder, "browser-data.json");
    public string PasswordVaultFile => Path.Combine(DataFolder, "password-vault.json");
    public string WebViewDataFolder => Path.Combine(DataFolder, "WebView2");
    public string SessionFile => Path.Combine(DataFolder, "open-tabs.json");

    public static BrowserProfile Private()
    {
        var id = Guid.NewGuid().ToString("N");
        var folder = Path.Combine(Path.GetTempPath(), "NegaheNO-Private-" + id);
        return new BrowserProfile("private-" + id, "Private window", folder);
    }
}

internal sealed class BrowserProfileRegistry(string rootFolder)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _rootFolder = rootFolder;
    private readonly string _profilesFolder = Path.Combine(rootFolder, "Profiles");
    private readonly string _registryFile = Path.Combine(rootFolder, "profiles.json");
    private List<ProfileRecord>? _profiles;

    public IReadOnlyList<BrowserProfile> Profiles
    {
        get
        {
            EnsureLoaded();
            return _profiles!.Select(ToProfile).ToList();
        }
    }

    public BrowserProfile Default
    {
        get
        {
            EnsureLoaded();
            return ToProfile(_profiles!.First(profile => profile.Id == "default"));
        }
    }

    public BrowserProfile Create(string name)
    {
        var normalizedName = NormalizeName(name);
        EnsureLoaded();
        if (_profiles!.Any(profile => profile.Name.Equals(normalizedName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A profile with that name already exists.");

        var record = new ProfileRecord(Guid.NewGuid().ToString("N"), normalizedName);
        var profile = ToProfile(record);
        Directory.CreateDirectory(profile.DataFolder);
        _profiles!.Add(record);
        Save();
        return profile;
    }

    private void EnsureLoaded()
    {
        if (_profiles is not null)
            return;

        Directory.CreateDirectory(_rootFolder);
        Directory.CreateDirectory(_profilesFolder);
        if (File.Exists(_registryFile))
        {
            try
            {
                _profiles = JsonSerializer.Deserialize<List<ProfileRecord>>(File.ReadAllText(_registryFile))
                    ?? throw new InvalidDataException("The profile registry is empty or invalid.");
                if (_profiles.Any(profile => profile is null
                    || profile.Id != "default" && !Guid.TryParseExact(profile.Id, "N", out _)
                    || string.IsNullOrWhiteSpace(profile.Name)
                    || profile.Name.Length > 40))
                    throw new InvalidDataException("The profile registry contains an invalid entry.");
                if (_profiles.GroupBy(profile => profile.Id, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1)
                    || _profiles.GroupBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
                    throw new InvalidDataException("The profile registry contains duplicate IDs or names.");
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                throw new InvalidDataException("The browser profile registry could not be loaded.", ex);
            }
        }
        else
            _profiles = [];

        if (_profiles.All(profile => profile.Id != "default"))
        {
            _profiles.Insert(0, new ProfileRecord("default", "Personal"));
            Save();
        }
    }

    private BrowserProfile ToProfile(ProfileRecord record)
    {
        var folder = record.Id == "default"
            ? _rootFolder
            : Path.Combine(_profilesFolder, record.Id);
        return new BrowserProfile(record.Id, record.Name, folder);
    }

    private void Save()
    {
        var temporaryFile = _registryFile + ".tmp";
        File.WriteAllText(temporaryFile, JsonSerializer.Serialize(_profiles, JsonOptions));
        File.Move(temporaryFile, _registryFile, overwrite: true);
    }

    private static string NormalizeName(string name)
    {
        var normalized = Regex.Replace(name.Trim(), @"\s+", " ");
        if (normalized.Length is 0 or > 40 || normalized.Any(char.IsControl))
            throw new ArgumentException("Profile names must be between 1 and 40 visible characters.", nameof(name));
        return normalized;
    }
}

internal sealed class ProfileRecord(string id, string name)
{
    public string Id { get; set; } = id;
    public string Name { get; set; } = name;
}

internal sealed class BrowserTabSession
{
    public string Address { get; set; } = "";
    public bool IsPinned { get; set; }
    public string? Group { get; set; }
}

internal sealed class BrowserWindowSession
{
    public List<BrowserTabSession> Tabs { get; set; } = [];
    public int ActiveTabIndex { get; set; }
}

internal sealed class BrowserTabSessionStore(string filePath)
{
    private readonly string _filePath = filePath;

    public BrowserWindowSession Load()
    {
        if (!File.Exists(_filePath))
            return new BrowserWindowSession();

        try
        {
            var session = JsonSerializer.Deserialize<BrowserWindowSession>(File.ReadAllText(_filePath))
                ?? throw new InvalidDataException("Saved tab state is empty or invalid.");
            session.Tabs ??= [];
            session.Tabs = session.Tabs.Where(tab => tab is not null).ToList();
            foreach (var tab in session.Tabs)
                tab.Address ??= "";
            session.Tabs = session.Tabs.Where(tab => tab.Address.Length == 0
                || Uri.TryCreate(tab.Address, UriKind.Absolute, out var uri)
                    && uri.Scheme is "http" or "https").ToList();
            session.ActiveTabIndex = Math.Clamp(session.ActiveTabIndex, 0,
                Math.Max(0, session.Tabs.Count - 1));
            return session;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new InvalidDataException("Saved tabs could not be restored.", ex);
        }
    }

    public void Save(BrowserWindowSession session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var temporaryFile = _filePath + ".tmp";
        File.WriteAllText(temporaryFile, JsonSerializer.Serialize(session,
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryFile, _filePath, overwrite: true);
    }
}
