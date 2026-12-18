using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using WinRegistry = Microsoft.Win32.Registry;

namespace MeowChan.Desktop;

internal interface ISchemeRegistry
{
    string? Read(string subkey, string name = "");
    void Write(string subkey, string name, string value);
    void RemoveScheme();
    void NotifyAssociationChanged();
}

internal sealed class WindowsBrowserLinkRegistration(string? executable, ISchemeRegistry registry) : IBrowserLinkRegistration
{
    private const string CommandKey = @"shell\open\command";
    private const string ProtocolValue = "URL Protocol";
    private const string ManagedValue = "MeowChanManaged";

    public bool CanRegister => executable != null;

    public BrowserLinkRegistrationStatus Read()
    {
        bool owned = registry.Read("", ManagedValue) == "1";
        string? command = registry.Read(CommandKey);
        if (registry.Read("", ProtocolValue) == null || string.IsNullOrWhiteSpace(command))
            return new(BrowserLinkRegistrationState.NotRegistered, owned);
        return new(executable != null && string.Equals(command, OpenCommand(executable), StringComparison.OrdinalIgnoreCase)
            ? BrowserLinkRegistrationState.Registered : BrowserLinkRegistrationState.OtherPath, owned);
    }

    public void Register()
    {
        if (executable == null || executable.Contains('"')) throw new InvalidOperationException("No Windows apphost path.");
        registry.Write("", "", "URL:MeowChan Protocol");
        registry.Write("", ManagedValue, "1");
        registry.Write("DefaultIcon", "", $"\"{executable}\",0");
        registry.Write(CommandKey, "", OpenCommand(executable));
        registry.Write("", ProtocolValue, "");
        registry.NotifyAssociationChanged();
    }

    public void Remove()
    {
        if (registry.Read("", ManagedValue) != "1") return;
        registry.RemoveScheme();
        registry.NotifyAssociationChanged();
    }

    private static string OpenCommand(string path) => $"\"{path}\" \"%1\"";
}

[SupportedOSPlatform("windows")]
internal sealed class CurrentUserSchemeRegistry : ISchemeRegistry
{
    private const string SchemeKey = @"Software\Classes\meowchan";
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

    public void RemoveScheme() => WinRegistry.CurrentUser.DeleteSubKeyTree(SchemeKey, throwOnMissingSubKey: false);

    public void NotifyAssociationChanged() => SHChangeNotify(AssociationChanged, IdList, 0, 0);

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    private static string KeyPath(string subkey) => subkey.Length == 0 ? SchemeKey : $@"{SchemeKey}\{subkey}";
}
