using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using WinRegistry = Microsoft.Win32.Registry;

namespace MeowChan.Desktop;

internal interface ISchemeRegistry
{
    string[] Keys();
    string? Read(string subkey, string name = "");
    void Write(string subkey, string name, string value);
    void RemoveScheme(string scheme);
    void NotifyAssociationChanged();
}

internal sealed class WindowsBrowserLinkRegistration(string? executable, ISchemeRegistry registry) : IBrowserLinkRegistration
{
    private const string CommandKey = @"shell\open\command";
    private const string ProtocolValue = "URL Protocol";
    private const string ManagedValue = "MeowChanManaged";

    public bool CanRegister => executable != null;

    private string[] ManagedKeys() => registry.Keys().Where(IsManaged).ToArray();

    public BrowserLinkRegistrationStatus Read(IReadOnlyList<string> schemes)
    {
        string[] managed = ManagedKeys();
        if (managed.Except(schemes, StringComparer.OrdinalIgnoreCase).Any())
            return new(BrowserLinkRegistrationState.OtherPath, true);
        return BrowserLinkRegistration.ReadAll(schemes, ReadScheme, managed.Length != 0);
    }

    private bool IsManaged(string scheme) => registry.Read(scheme, ManagedValue) == "1";

    private BrowserLinkRegistrationState ReadScheme(string scheme)
    {
        string? command = registry.Read($@"{scheme}\{CommandKey}");
        if (registry.Read(scheme, ProtocolValue) == null || string.IsNullOrWhiteSpace(command))
            return BrowserLinkRegistrationState.NotRegistered;
        return executable != null && string.Equals(command, OpenCommand(executable), StringComparison.OrdinalIgnoreCase)
            ? BrowserLinkRegistrationState.Registered : BrowserLinkRegistrationState.OtherPath;
    }

    internal void Register() => Register(UrlCommandParser.Schemes);
    internal BrowserLinkRegistrationStatus Read() => Read(UrlCommandParser.Schemes);

    public void Register(IReadOnlyList<string> schemes)
    {
        if (executable == null || executable.Contains('"')) throw new InvalidOperationException("No Windows apphost path.");
        // HKCU\Software\Classes also contains file classes and COM keys. Never take over an
        // existing unmarked tree, which would then be deleted wholesale by Remove.
        string[] keys = registry.Keys();
        foreach (string scheme in schemes)
            if (keys.Contains(scheme, StringComparer.OrdinalIgnoreCase) && !IsManaged(scheme))
                throw new InvalidOperationException("The scheme is already in use.");
        foreach (string scheme in schemes)
        {
            registry.Write(scheme, ManagedValue, "1");
            registry.Write(scheme, "", "URL:MeowChan Protocol");
            registry.Write($@"{scheme}\DefaultIcon", "", $"\"{executable}\",0");
            registry.Write($@"{scheme}\{CommandKey}", "", OpenCommand(executable));
            registry.Write(scheme, ProtocolValue, "");
        }
        foreach (string stale in keys.Except(schemes, StringComparer.OrdinalIgnoreCase))
            if (IsManaged(stale)) registry.RemoveScheme(stale);
        registry.NotifyAssociationChanged();
    }

    public void Remove()
    {
        bool removed = false;
        foreach (string scheme in registry.Keys())
        {
            if (!IsManaged(scheme)) continue;
            registry.RemoveScheme(scheme);
            removed = true;
        }
        if (removed) registry.NotifyAssociationChanged();
    }

    private static string OpenCommand(string path) => $"\"{path}\" \"%1\"";
}

[SupportedOSPlatform("windows")]
internal sealed class CurrentUserSchemeRegistry : ISchemeRegistry
{
    private const int AssociationChanged = 0x08000000;
    private const uint IdList = 0;

    public string[] Keys()
    {
        using RegistryKey? classes = WinRegistry.CurrentUser.OpenSubKey(@"Software\Classes");
        return classes?.GetSubKeyNames() ?? [];
    }

    public string? Read(string subkey, string name = "")
    {
        using RegistryKey? key = WinRegistry.CurrentUser.OpenSubKey(KeyPath(subkey));
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public void Write(string subkey, string name, string value)
    {
        using RegistryKey key = WinRegistry.CurrentUser.CreateSubKey(KeyPath(subkey));
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void RemoveScheme(string scheme) => WinRegistry.CurrentUser.DeleteSubKeyTree(KeyPath(scheme), throwOnMissingSubKey: false);

    public void NotifyAssociationChanged() => SHChangeNotify(AssociationChanged, IdList, 0, 0);

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    private static string KeyPath(string subkey) => $@"Software\Classes\{subkey}";
}
