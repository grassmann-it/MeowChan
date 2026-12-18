using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class BrowserLinkRegistrationTests
{
    private const string Mime = "x-scheme-handler/meowchan";
    private const string Id = LinuxBrowserLinkRegistration.DesktopId;
    private const string Apps = "/home/test/.local/share/applications";
    private const string Associations = "/home/test/.config/mimeapps.list";
    private static readonly string Entry = Path.Combine(Apps, Id);

    [Fact]
    public void LinuxRegistersTheAbsoluteAppImagePathAndCanUpdateItAfterAMove()
    {
        const string image = "/home/test/Applications/MeowChan 1.2.1.AppImage";
        const string moved = "/home/test/Downloads/MeowChan.AppImage";
        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration original = xdg.Registration(image);
        LinuxBrowserLinkRegistration replacement = xdg.Registration(moved);

        Assert.Equal(BrowserLinkRegistrationState.NotRegistered, original.Read().State);
        Assert.Empty(xdg.Files.Contents);
        original.Register();
        Assert.Equal(new[] { "default", Id, Mime }, xdg.LastChange);
        Assert.Contains($"Exec=\"{image}\" %u\n", xdg.Files.Contents[Entry]);
        Assert.Contains($"MimeType={Mime};\n", xdg.Files.Contents[Entry]);
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), original.Read());
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), replacement.Read());

        replacement.Register();
        Assert.Equal(BrowserLinkRegistrationState.Registered, replacement.Read().State);
        Assert.Contains($"Exec=\"{moved}\" %u\n", xdg.Files.Contents[Entry]);
        replacement.Remove();
        Assert.Equal(new(BrowserLinkRegistrationState.NotRegistered), replacement.Read());
        Assert.DoesNotContain(Entry, xdg.Files.Contents.Keys);
    }

    [Fact]
    public void LinuxRemovalPreservesOtherAssociationsAndAnExternalDefault()
    {
        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/MeowChan/MeowChan");
        registration.Register();
        xdg.Files.Write(Associations, $"[Default Applications]\n{Mime}=external.desktop;{Id};\n" +
            $"text/plain=editor.desktop;\n[Added Associations]\n{Mime}={Id};external.desktop;\n");
        string external = Path.Combine(Apps, "external.desktop");
        xdg.Files.Write(external, "[Desktop Entry]\nExec=/usr/bin/other %u\n");

        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read());
        registration.Remove();

        Assert.Equal($"[Default Applications]\n{Mime}=external.desktop;\ntext/plain=editor.desktop;\n" +
            $"[Added Associations]\n{Mime}=external.desktop;\n", xdg.Files.Read(Associations));
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath), registration.Read());
        Assert.NotNull(xdg.Files.Read(external));
    }

    [Fact]
    public void LinuxRollsBackTheDesktopEntryIfChangingTheDefaultFails()
    {
        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/MeowChan/MeowChan");
        xdg.FailChange = true;
        Assert.Throws<IOException>(registration.Register);
        Assert.Null(xdg.Files.Read(Entry));
        Assert.Equal(new(BrowserLinkRegistrationState.NotRegistered), registration.Read());

        xdg.FailChange = false;
        registration.Register();
        string? previous = xdg.Files.Read(Entry);
        xdg.FailChange = true;
        Assert.Throws<IOException>(xdg.Registration("/another/MeowChan").Register);
        Assert.Equal(previous, xdg.Files.Read(Entry));
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read());
    }

    [Fact]
    public void LinuxCanRemoveItsEntryWhenXdgMimeIsUnavailable()
    {
        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/MeowChan/MeowChan");
        registration.Register();
        xdg.FailQuery = true;
        Assert.Equal(new(BrowserLinkRegistrationState.Unavailable, true), registration.Read());

        registration.Remove();

        Assert.Equal(new(BrowserLinkRegistrationState.Unavailable), registration.Read());
        Assert.Null(xdg.Files.Read(Entry));
    }

    [Fact]
    public void LinuxSelectsTheOuterAppImageAndEscapesDesktopExecMetacharacters()
    {
        Assert.Equal("/home/test/outside.AppImage",
            LinuxBrowserLinkRegistration.LauncherPath("/home/test/outside.AppImage", "/tmp/.mount/MeowChan"));
        Assert.Equal("/opt/MeowChan", LinuxBrowserLinkRegistration.LauncherPath(null, "/opt/MeowChan"));
        Assert.Null(LinuxBrowserLinkRegistration.LauncherPath("relative.AppImage", "/tmp/.mount/MeowChan"));
        Assert.Equal("""
            "/opt/Meow %% \\$ \\` \\" \\\\"
            """,
            LinuxBrowserLinkRegistration.QuoteExecutable("""
                /opt/Meow % $ ` " \
                """));

        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/Meow 100%.AppImage");
        registration.Register();
        Assert.Contains("Exec=env -- \"/opt/Meow 100%%.AppImage\" %u\n", xdg.Files.Contents[Entry]);
        Assert.Equal(BrowserLinkRegistrationState.Registered, registration.Read().State);
    }

    [Fact]
    public void WindowsWritesThePerUserProtocolCommandAndRecognizesAMovedExe()
    {
        const string command = @"shell\open\command";
        const string originalPath = @"C:\Program folder\MeowChan.exe";
        const string movedPath = @"D:\Moved folder\MeowChan.exe";
        FakeRegistry registry = new();
        WindowsBrowserLinkRegistration original = new(originalPath, registry);
        WindowsBrowserLinkRegistration moved = new(movedPath, registry);

        Assert.Equal(new(BrowserLinkRegistrationState.NotRegistered), original.Read());
        Assert.Empty(registry.Values);
        original.Register();
        Assert.Equal(string.Empty, registry.Read("", "URL Protocol"));
        Assert.Equal($"\"{originalPath}\",0", registry.Read("DefaultIcon"));
        Assert.Equal($"\"{originalPath}\" \"%1\"", registry.Read(command));
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), original.Read());
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), moved.Read());

        moved.Register();
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), moved.Read());
        Assert.Equal($"\"{movedPath}\" \"%1\"", registry.Read(command));
        moved.Remove();
        Assert.Empty(registry.Values);
        Assert.Equal(new(BrowserLinkRegistrationState.NotRegistered), moved.Read());
        Assert.Equal(3, registry.Notifications);
    }

    [Fact]
    public void WindowsRemoveLeavesAnUnmanagedKeyIntact()
    {
        FakeRegistry registry = new();
        registry.Write("", "URL Protocol", "");
        registry.Write(@"shell\open\command", "", "\"C:\\External.exe\" \"%1\"");
        WindowsBrowserLinkRegistration registration = new(@"D:\MeowChan.exe", registry);
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath), registration.Read());

        registration.Remove();

        Assert.Equal(2, registry.Values.Count);
        Assert.Equal(0, registry.Notifications);
    }

    private sealed class FakeRegistry : ISchemeRegistry
    {
        internal Dictionary<(string Subkey, string Name), string> Values { get; } = new();
        internal int Notifications { get; private set; }
        public string? Read(string subkey, string name = "") => Values.GetValueOrDefault((subkey, name));
        public void Write(string subkey, string name, string value) => Values[(subkey, name)] = value;
        public void RemoveScheme() => Values.Clear();
        public void NotifyAssociationChanged() => Notifications++;
    }

    private sealed class FakeFiles : IBrowserLinkFiles
    {
        internal Dictionary<string, string> Contents { get; } = new(StringComparer.Ordinal);
        public string? Read(string path) => Contents.GetValueOrDefault(path);
        public void Write(string path, string content) => Contents[path] = content;
        public void Remove(string path) => Contents.Remove(path);
    }

    private sealed class FakeXdg
    {
        internal FakeFiles Files { get; } = new();
        internal string[]? LastChange { get; private set; }
        internal bool FailChange { get; set; }
        internal bool FailQuery { get; set; }
        internal LinuxBrowserLinkRegistration Registration(string executable) =>
            new(executable, [Apps], [Associations], Files, Run);

        private string Run(string[] arguments)
        {
            if (arguments[0] == "default")
            {
                LastChange = arguments;
                if (FailChange) throw new IOException("Fixture failure.");
                Files.Write(Associations, $"[Default Applications]\n{Mime}={arguments[1]};\n");
                return "";
            }

            if (FailQuery) throw new IOException("Fixture query failure.");
            return Files.Read(Associations)?.Split('\n').FirstOrDefault(line => line.StartsWith(Mime + "=", StringComparison.Ordinal))
                ?[(Mime.Length + 1)..].Split(';')[0] ?? "";
        }
    }
}
