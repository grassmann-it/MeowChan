using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class BrowserLinkRegistrationTests
{
    private const string Mime = "x-scheme-handler/meowchan";
    private const string OpenMime = "x-scheme-handler/meow-open";
    private const string AddMime = "x-scheme-handler/meow-add";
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
        Assert.Collection(xdg.Changes,
            args => Assert.Equal(new[] { "default", Id, Mime }, args),
            args => Assert.Equal(new[] { "default", Id, OpenMime }, args),
            args => Assert.Equal(new[] { "default", Id, AddMime }, args));
        Assert.Contains($"Exec=\"{image}\" %u\n", xdg.Files.Contents[Entry]);
        Assert.Contains($"MimeType={Mime};{OpenMime};{AddMime};\n", xdg.Files.Contents[Entry]);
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
    public void LinuxUpgradesTheManagedSingleSchemeEntryAndDetectsOneDivergingDefault()
    {
        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/MeowChan");
        xdg.Files.Write(Entry, $"[Desktop Entry]\nExec=\"/opt/MeowChan\" %u\nMimeType={Mime};\nX-MeowChan-Managed=true\n");
        xdg.Files.Write(Associations, $"[Default Applications]\n{Mime}={Id};\n");
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read());

        registration.Register();
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read());
        Assert.Contains($"MimeType={Mime};{OpenMime};{AddMime};\n", xdg.Files.Contents[Entry]);
        xdg.Files.Write(Associations, xdg.Files.Contents[Associations].Replace($"{AddMime}={Id};", $"{AddMime}=other.desktop;"));
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read());
        registration.Remove();
        Assert.Equal($"[Default Applications]\n{AddMime}=other.desktop;\n", xdg.Files.Read(Associations));
    }

    [Fact]
    public void LinuxRemovalPreservesOtherAssociationsAndAnExternalDefault()
    {
        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/MeowChan/MeowChan");
        registration.Register();
        xdg.Files.Write(Associations, $"[Default Applications]\n{Mime}=external.desktop;{Id};\n" +
            $"{OpenMime}={Id};\n{AddMime}={Id};\ntext/plain=editor.desktop;\n[Added Associations]\n" +
            $"{Mime}={Id};external.desktop;\n{OpenMime}={Id};\n{AddMime}={Id};external.desktop;\n");
        string external = Path.Combine(Apps, "external.desktop");
        xdg.Files.Write(external, "[Desktop Entry]\nExec=/usr/bin/other %u\n");

        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read());
        registration.Remove();

        Assert.Equal($"[Default Applications]\n{Mime}=external.desktop;\ntext/plain=editor.desktop;\n" +
            $"[Added Associations]\n{Mime}=external.desktop;\n{AddMime}=external.desktop;\n", xdg.Files.Read(Associations));
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath), registration.Read());
        Assert.NotNull(xdg.Files.Read(external));
    }

    [Theory]
    [InlineData(Mime)]
    [InlineData(OpenMime)]
    [InlineData(AddMime)]
    public void LinuxRollsBackTheDesktopEntryIfChangingTheDefaultFails(string failure)
    {
        FakeXdg xdg = new();
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/MeowChan/MeowChan");
        xdg.FailChange = failure;
        Assert.Throws<IOException>(registration.Register);
        Assert.Null(xdg.Files.Read(Entry));
        Assert.Equal(new(BrowserLinkRegistrationState.NotRegistered), registration.Read());

        xdg.FailChange = null;
        registration.Register();
        string? previous = xdg.Files.Read(Entry);
        xdg.FailChange = failure;
        Assert.Throws<IOException>(xdg.Registration("/another/MeowChan").Register);
        Assert.Equal(previous, xdg.Files.Read(Entry));
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read());
    }

    [Fact]
    public void LinuxFailedUpgradeRestoresOldDefaultsAndLeavesOtherHandlersAlone()
    {
        FakeXdg xdg = new() { FailChange = AddMime };
        LinuxBrowserLinkRegistration registration = xdg.Registration("/opt/MeowChan");
        string old = $"[Desktop Entry]\nExec=\"/opt/MeowChan\" %u\nMimeType={Mime};\nX-MeowChan-Managed=true\n";
        string before = $"[Default Applications]\n{Mime}={Id};\n{OpenMime}=external.desktop;\ntext/plain=editor.desktop;\n";
        xdg.Files.Write(Entry, old);
        xdg.Files.Write(Associations, before);

        Assert.Throws<IOException>(registration.Register);

        Assert.Equal(old, xdg.Files.Read(Entry));
        Assert.Equal(before, xdg.Files.Read(Associations));
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read());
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
        foreach (string scheme in new[] { "meowchan", "meow-open", "meow-add" })
        {
            Assert.Equal(string.Empty, registry.Read(scheme, "URL Protocol"));
            Assert.Equal($"\"{originalPath}\",0", registry.Read($@"{scheme}\DefaultIcon"));
            Assert.Equal($"\"{originalPath}\" \"%1\"", registry.Read($@"{scheme}\{command}"));
        }
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), original.Read());
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), moved.Read());

        moved.Register();
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), moved.Read());
        Assert.Equal($"\"{movedPath}\" \"%1\"", registry.Read($@"meowchan\{command}"));
        moved.Remove();
        Assert.Empty(registry.Values);
        Assert.Equal(new(BrowserLinkRegistrationState.NotRegistered), moved.Read());
        Assert.Equal(3, registry.Notifications);
    }

    [Fact]
    public void WindowsRemoveLeavesAnUnmanagedKeyIntact()
    {
        FakeRegistry registry = new();
        registry.Write("meowchan", "URL Protocol", "");
        registry.Write(@"meowchan\shell\open\command", "", "\"C:\\External.exe\" \"%1\"");
        WindowsBrowserLinkRegistration registration = new(@"D:\MeowChan.exe", registry);
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath), registration.Read());

        registration.Remove();

        Assert.Equal(2, registry.Values.Count);
        Assert.Equal(0, registry.Notifications);
    }

    [Fact]
    public void WindowsUpgradesOneSchemeAndRemovesOnlyManagedKeys()
    {
        FakeRegistry registry = new();
        WindowsBrowserLinkRegistration registration = new(@"D:\MeowChan.exe", registry);
        registry.Write("meowchan", "URL Protocol", "");
        registry.Write("meowchan", "MeowChanManaged", "1");
        registry.Write(@"meowchan\shell\open\command", "", "\"D:\\MeowChan.exe\" \"%1\"");
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read());

        registration.Register();
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read());
        registry.RemoveScheme("meow-open");
        registry.Write("meow-open", "URL Protocol", "");
        registry.Write(@"meow-open\shell\open\command", "", "\"C:\\Other.exe\" \"%1\"");
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read());
        registration.Remove();
        Assert.Equal(2, registry.Values.Count);
        Assert.Equal("\"C:\\Other.exe\" \"%1\"", registry.Read(@"meow-open\shell\open\command"));
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath), registration.Read());
        Assert.Equal(2, registry.Notifications);
    }

    [Fact]
    public void LinuxReconcilesOldAndMissingEntriesAndRollsBackCustomChanges()
    {
        FakeXdg xdg = new();
        var registration = xdg.Registration("/opt/MeowChan");
        string[] initial = ["meowchan", "meow-add", "chan"];
        string[] next = ["meowchan", "arch", "c4"];
        registration.Register(initial);
        Assert.Equal($"MimeType={Mime};{AddMime};x-scheme-handler/chan;",
            xdg.Files.Read(Entry)!.Split('\n').Single(line => line.StartsWith("MimeType=")));
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read(initial));
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read(["meowchan"]));
        string? before = xdg.Files.Read(Associations);
        xdg.FailChange = "x-scheme-handler/c4";
        Assert.Throws<IOException>(() => registration.Register(next));
        Assert.Equal(before, xdg.Files.Read(Associations));
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read(initial));

        xdg.FailChange = null;
        registration.Register(next);
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read(next));
        Assert.DoesNotContain("x-scheme-handler/chan", xdg.Files.Read(Associations));
        Assert.DoesNotContain(AddMime, xdg.Files.Read(Associations));
        xdg.Files.Write(Associations, xdg.Files.Read(Associations) +
            $"[Added Associations]\nx-scheme-handler/forgotten=other.desktop;{Id};\n");
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read(next));
        xdg.Files.Remove(Entry);
        Assert.True(registration.Read(next).CanRemove);
        registration.Remove();
        Assert.Equal("[Default Applications]\n[Added Associations]\nx-scheme-handler/forgotten=other.desktop;\n",
            xdg.Files.Read(Associations));
    }

    [Fact]
    public void WindowsReconcilesRemovedSchemesAcrossInstancesAndProtectsUnmarkedKeys()
    {
        FakeRegistry registry = new();
        const string path = @"D:\MeowChan.exe";
        new WindowsBrowserLinkRegistration(path, registry).Register(["meow-open", "chan"]);
        WindowsBrowserLinkRegistration registration = new(path, registry);
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read(["meow-open"]));
        registration.Register(["meow-open", "arch"]);
        Assert.Null(registry.Read("chan"));
        Assert.Equal(new(BrowserLinkRegistrationState.Registered, true), registration.Read(["meow-open", "arch"]));
        registry.Write("another", "", "Foreign");
        Assert.Throws<InvalidOperationException>(() => registration.Register(["another"]));
        Assert.Equal(new(BrowserLinkRegistrationState.OtherPath, true), registration.Read([]));
        registration.Remove();
        Assert.Equal("Foreign", registry.Read("another"));
        Assert.Single(registry.Values);
        Assert.Equal(new(BrowserLinkRegistrationState.NotRegistered), registration.Read([]));
    }

    private sealed class FakeRegistry : ISchemeRegistry
    {
        internal Dictionary<(string Subkey, string Name), string> Values { get; } = new();
        internal int Notifications { get; private set; }
        public string[] Keys() => Values.Keys.Select(pair => pair.Subkey.Split('\\')[0]).Distinct().ToArray();
        public string? Read(string subkey, string name = "") => Values.GetValueOrDefault((subkey, name));
        public void Write(string subkey, string name, string value) => Values[(subkey, name)] = value;
        public void RemoveScheme(string scheme)
        {
            foreach (var key in Values.Keys.Where(key => key.Subkey == scheme ||
                key.Subkey.StartsWith(scheme + "\\", StringComparison.Ordinal)).ToArray())
                Values.Remove(key);
        }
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
        internal List<string[]> Changes { get; } = new();
        internal string? FailChange { get; set; }
        internal bool FailQuery { get; set; }
        internal LinuxBrowserLinkRegistration Registration(string executable) =>
            new(executable, [Apps], [Associations], Files, Run);

        private string Run(string[] arguments)
        {
            string mime = arguments[2];
            string current = Files.Read(Associations) ?? "[Default Applications]\n";
            string? existing = current.Split('\n').FirstOrDefault(line => line.StartsWith(mime + "=", StringComparison.Ordinal));
            if (arguments[0] == "default")
            {
                Changes.Add(arguments);
                if (FailChange == mime) throw new IOException("Fixture failure.");
                string line = $"{mime}={arguments[1]};";
                Files.Write(Associations, existing == null ? current + line + "\n" : current.Replace(existing, line));
                return "";
            }

            Assert.Equal(new[] { "query", "default", mime }, arguments);
            if (FailQuery) throw new IOException("Fixture query failure.");
            return existing?[(mime.Length + 1)..].Split(';')[0] ?? "";
        }
    }
}
