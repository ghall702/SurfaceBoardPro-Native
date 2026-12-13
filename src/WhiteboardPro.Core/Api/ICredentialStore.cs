namespace WhiteboardPro.Core.Api;

/// <summary>Where the device key lives. On Windows: Credential Manager only (never settings files or logs).</summary>
public interface ICredentialStore
{
    string? Read();
    void Write(string key);
    void Delete();
    /// <summary>Shown in Settings ("Windows Credential Manager").</summary>
    string Description { get; }
}

/// <summary>For tests and for running the core off Windows. Never persisted.</summary>
public sealed class InMemoryCredentialStore : ICredentialStore
{
    private string? _key;
    public InMemoryCredentialStore(string? key = null) => _key = key;
    public string? Read() => _key;
    public void Write(string key) => _key = key;
    public void Delete() => _key = null;
    public string Description => "memory (development only)";
}
