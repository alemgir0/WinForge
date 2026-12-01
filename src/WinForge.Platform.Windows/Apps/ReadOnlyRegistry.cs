using Microsoft.Win32;

namespace WinForge.Platform.Windows.Apps;

// Small read-only test seam. No write, delete, command execution, or installer surface.
internal interface IReadOnlyRegistry
{
    IReadOnlyRegistryKey OpenBaseKey(RegistryHive hive, RegistryView view);
}

internal interface IReadOnlyRegistryKey : IDisposable
{
    IReadOnlyRegistryKey? OpenSubKey(string name);
    string[] GetSubKeyNames();
    object? GetValue(string name);
}

internal sealed class ReadOnlyRegistry : IReadOnlyRegistry
{
    public IReadOnlyRegistryKey OpenBaseKey(RegistryHive hive, RegistryView view) =>
        new Key(RegistryKey.OpenBaseKey(hive, view));

    private sealed class Key(RegistryKey key) : IReadOnlyRegistryKey
    {
        public IReadOnlyRegistryKey? OpenSubKey(string name)
        {
            var child = key.OpenSubKey(name, writable: false);
            return child is null ? null : new Key(child);
        }

        public string[] GetSubKeyNames() => key.GetSubKeyNames();
        public object? GetValue(string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        public void Dispose() => key.Dispose();
    }
}
