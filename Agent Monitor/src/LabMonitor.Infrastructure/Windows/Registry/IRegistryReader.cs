namespace LabMonitor.Infrastructure.Windows.Registry;

public enum RegistryRoot
{
    LocalMachine,
    Users,
}

public enum RegistryViewKind
{
    Default,
    Registry64,
    Registry32,
}

/// <summary>Read-only registry access, abstracted so collectors can be tested with a fake registry.</summary>
public interface IRegistryReader
{
    /// <returns>Empty when the key does not exist or cannot be opened.</returns>
    IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, RegistryViewKind view, string path);

    /// <summary>Reads only the requested values.</summary>
    /// <returns>Null when the key does not exist or cannot be opened; missing values are omitted.</returns>
    IReadOnlyDictionary<string, object?>? GetValues(
        RegistryRoot root, RegistryViewKind view, string path, IReadOnlyCollection<string> valueNames);
}

public sealed class UnsupportedRegistryReader : IRegistryReader
{
    public IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, RegistryViewKind view, string path) =>
        throw new PlatformNotSupportedException("The Windows registry is only available on Windows.");

    public IReadOnlyDictionary<string, object?>? GetValues(
        RegistryRoot root, RegistryViewKind view, string path, IReadOnlyCollection<string> valueNames) =>
        throw new PlatformNotSupportedException("The Windows registry is only available on Windows.");
}
