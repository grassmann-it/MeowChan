using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using WinRegistry = Microsoft.Win32.Registry;

namespace MeowChan.Desktop;

internal interface ISchemeRegistry
{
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

    public BrowserLinkRegistrationStatus Read() =>
        BrowserLinkRegistration.ReadAll(ReadScheme, UrlCommandParser.Schemes.Any(IsManaged));

    private bool IsManaged(string scheme) => registry.Read(scheme, ManagedValue) == "1";

    private BrowserLinkRegistrationState ReadScheme(string scheme)
    {
        string? command = registry.Read($@"{scheme}\{CommandKey}");
        if (registry.Read(scheme, ProtocolValue) == null || string.IsNullOrWhiteSpace(command))
            return BrowserLinkRegistrationState.NotRegistered;
        return executable != null && string.Equals(command, OpenCommand(executable), StringComparison.OrdinalIgnoreCase)
            ? BrowserLinkRegistrationState.Registered : BrowserLinkRegistrationState.OtherPath;
    }

    public void Register()
    {
        if (executable == null || executable.Contains('"')) throw new InvalidOperationException("No Windows apphost path.");
        foreach (string scheme in UrlCommandParser.Schemes)
        {
            registry.Write(scheme, "", "URL:MeowChan Protocol");
            registry.Write(scheme, ManagedValue, "1");
            registry.Write($@"{scheme}\DefaultIcon", "", $"\"{executable}\",0");
            registry.Write($@"{scheme}\{CommandKey}", "", OpenCommand(executable));
            registry.Write(scheme, ProtocolValue, "");
        }
        registry.NotifyAssociationChanged();
    }

    public void Remove()
    {
        bool removed = false;
        foreach (string scheme in UrlCommandParser.Schemes)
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
