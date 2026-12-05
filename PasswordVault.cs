using System.Text;
using System.Text.Json;

namespace NegaheNO.WebBrowser;

internal sealed class PasswordVault(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path = path;
    private readonly List<StoredCredential> _credentials = Load(path);

    public IReadOnlyList<StoredCredential> Credentials => _credentials;

    public void Import(IEnumerable<ImportedCredential> entries)
    {
        foreach (var entry in entries)
        {
            var cleartext = JsonSerializer.SerializeToUtf8Bytes(
                new CredentialSecret(entry.Username, entry.Password));
            try
            {
                _credentials.Add(new StoredCredential(
                    entry.Url,
                    Convert.ToBase64String(WindowsDataProtection.Protect(cleartext))));
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(cleartext);
            }
        }

        Save();
    }

    public CredentialSecret Decrypt(StoredCredential credential)
    {
        var protectedBytes = Convert.FromBase64String(credential.ProtectedSecret);
        var cleartext = WindowsDataProtection.Unprotect(protectedBytes);
        try
        {
            return JsonSerializer.Deserialize<CredentialSecret>(cleartext)
                ?? throw new InvalidDataException("The saved credential could not be decoded.");
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(cleartext);
        }
    }

    public void Remove(StoredCredential credential)
    {
        _credentials.Remove(credential);
        Save();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = _path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_credentials, JsonOptions), Encoding.UTF8);
        File.Move(temporaryPath, _path, overwrite: true);
    }

    private static List<StoredCredential> Load(string path)
    {
        if (!File.Exists(path))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<StoredCredential>>(File.ReadAllText(path)) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The protected password vault is corrupted and cannot be loaded.", ex);
        }
    }
}

internal sealed class StoredCredential(string url, string protectedSecret)
{
    public string Url { get; set; } = url;
    public string ProtectedSecret { get; set; } = protectedSecret;
}

internal sealed class CredentialSecret(string username, string password)
{
    public string Username { get; set; } = username;
    public string Password { get; set; } = password;
}
