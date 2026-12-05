using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

/// <summary>Runs the released managed writer in an isolated load context with the test runtime.</summary>
internal sealed class Legacy113ProfileWriter : AssemblyLoadContext, IDisposable
{
    internal static string DirectoryPath => Environment.GetEnvironmentVariable("MEOWCHAN_113_WRITER")
        ?? Path.Combine(Path.GetTempPath(), "meowchan-1.1.3-linux-x64-writer");

    private readonly Assembly _desktop;
    private readonly Assembly _library;
    private readonly Type _config;
    private readonly Type _lease;

    internal Legacy113ProfileWriter() : base(isCollectible: true)
    {
        _desktop = LoadFromAssemblyPath(Path.Combine(DirectoryPath, "MeowChan.dll"));
        _library = LoadFromAssemblyPath(Path.Combine(DirectoryPath, "libmeowchan.dll"));
        _config = _desktop.GetType("MeowChan.Config", throwOnError: true)!;
        _lease = _library.GetType("MeowChan.Persistence.ProfileLease", throwOnError: true)!;
        Assert.Equal(new Version(1, 1, 3, 0), _desktop.GetName().Version);
    }

    protected override Assembly? Load(AssemblyName name)
    {
        string path = Path.Combine(DirectoryPath, name.Name + ".dll");
        return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
    }

    internal string ReadSettingsLanguage(string profile, string? saveLanguage = null)
    {
        using var lease = (IDisposable)Call(_lease, null, "Acquire", profile)!;
        object settings = Call(_config, null, "LoadConfig", profile, lease)!;
        string previous = Assert.IsType<string>(Get(settings, "Language"));
        if (saveLanguage is not null)
        {
            Set(settings, "Language", saveLanguage);
            Call(_config, settings, "SaveConfig", profile);
        }
        return previous;
    }

    internal async Task CheckBlockedTaggerAsync(string profile, string pluginId)
    {
        Assembly host = LoadFromAssemblyName(new AssemblyName("MeowChan.PluginHost"));
        Assert.Same(this, GetLoadContext(host));
        Assert.Same(this, GetLoadContext(LoadFromAssemblyName(new AssemblyName("MeowChan.PluginSdk"))));
        Type storeType = host.GetType("MeowChan.PluginHost.Configuration.PluginProfileStore", true)!;
        Task read = (Task)Call(storeType, New(storeType, profile), "ReadAsync", CancellationToken.None)!;
        await read;
        var plugins = Assert.IsAssignableFrom<System.Collections.IEnumerable>(Get(Get(read, "Result")!, "Plugins"));
        object plugin = Assert.Single(plugins.Cast<object>());
        Assert.Equal(pluginId, Get(plugin, "PluginId"));
        var slots = Assert.IsAssignableFrom<System.Collections.IEnumerable>(Get(plugin, "Candidates")).Cast<object>().ToList();
        Assert.NotEmpty(slots);
        if (Get(plugin, "Active") is { } active) slots.Add(active);
        foreach (object slot in slots)
        {
            object? description = Get(slot, "Description");
            Assert.NotNull(description);
            Assert.Equal("1.1.0", Get(description, "SdkVersion"));
            Assert.Equal("Blocked", Get(description, "DeclarationStatus")!.ToString());
            Assert.Empty(Assert.IsAssignableFrom<System.Collections.IEnumerable>(Get(description, "Sources")));
            Assert.Empty(Assert.IsAssignableFrom<System.Collections.IEnumerable>(Get(description, "Filters")));
        }
    }

    internal async Task WriteAsync(string profile, string downloads, string originalName, string? previous = null, string? originalDirectory = null)
    {
        using var lease = (IDisposable)Call(_lease, null, "Acquire", profile)!;
        object settings = Call(_config, null, "LoadConfig", profile, lease)!;
        Set(settings, "DownloadPath", downloads);
        Set(settings, "Language", "en");
        Set(settings, "AutomaticUpdateChecks", false);
        Call(_config, settings, "SaveConfig", profile);

        Type sessionType = _library.GetType("MeowChan.Persistence.SessionStore", true)!;
        object store = Activator.CreateInstance(sessionType, profile, lease)!;
        object session = Activator.CreateInstance(_library.GetType("MeowChan.Persistence.SessionSnapshot", true)!)!;
        Dictionary<string, string> directories = new()
        {
            ["https://boards.4chan.org/g/thread/123"] = downloads
        };
        if (previous is not null) directories.Add("https://boards.4chan.org/g/thread/456", previous);
        Set(session, "DownloadDirectories", directories);
        await (Task)Call(sessionType, store, "SaveAsync", session, CancellationToken.None)!;

        Type archiveType = _library.GetType("MeowChan.Archive.ArchiveCatalog", true)!;
        Task archive = (Task)Call(archiveType, null, "OpenAsync", profile, lease, CancellationToken.None)!;
        await archive;
        await ((IAsyncDisposable)Get(archive, "Result")!).DisposeAsync();

        Type catalogType = _library.GetType("MeowChan.Archive.BooruCatalogStore", true)!;
        object catalog = New(catalogType, profile, lease);
        void LinkOriginal(string id, string root, string asset)
        {
            UpsertPost(catalogType, catalog, id);
            Call(catalogType, catalog, "LinkLocalAsset", "danbooru", id, asset,
                Path.Combine(root, originalName), CancellationToken.None);
        }
        LinkOriginal("123", originalDirectory ?? downloads, "fixture-asset");
        if (previous is not null) LinkOriginal("456", previous, "fixture-secondary");
    }

    internal async Task WriteArchiveThreadAsync(string profile, string media)
    {
        using var lease = (IDisposable)Call(_lease, null, "Acquire", profile)!;
        Type catalogType = _library.GetType("MeowChan.Archive.ArchiveCatalog", true)!;
        Task open = (Task)Call(catalogType, null, "OpenAsync", profile, lease, CancellationToken.None)!;
        await open;
        await using var catalog = (IAsyncDisposable)Get(open, "Result")!;
        Type registration = _library.GetType("MeowChan.Archive.ArchiveThreadRegistration", true)!;
        object resource = New(_library.GetType("MeowChan.ResourceId", true)!, "4chan", "g", "123");
        object active = Enum.Parse(_library.GetType("MeowChan.Interfaces.ThreadSourceState", true)!, "Active");
        object row = New(registration, resource, "https://boards.4chan.org/g/thread/123", "Released archive", media, true, active);
        await (Task)Call(catalogType, catalog, "RegisterThreadAsync", row, CancellationToken.None)!;
    }

    internal async Task DefineFreeTagWithDesktopHostAsync(string profile, string name)
    {
        await using var host = CreateDesktopHost(profile);
        Type hostType = host.GetType();
        await (Task)Call(hostType, host, "StartAsync")!;
        Assert.True(Get(host, "State")!.ToString() == "Ready", (string?)Get(host, "StartupError"));
        await (Task)Call(hostType, host, "DefinePrivateTagAsync", name, CancellationToken.None)!;
    }

    internal async Task<string> ReadDesktopRecoveryErrorAsync(string profile)
    {
        await using var host = CreateDesktopHost(profile);
        await (Task)Call(host.GetType(), host, "StartAsync")!;
        Assert.Equal("RecoveryFailed", Get(host, "State")!.ToString());
        return Assert.IsType<string>(Get(host, "StartupError"));
    }

    private IAsyncDisposable CreateDesktopHost(string profile)
    {
        Type hostType = _desktop.GetType("MeowChan.Desktop.DesktopSessionHost", true)!;
        Type provider = _library.GetType("MeowChan.Interfaces.IImageBoard", true)!;
        return (IAsyncDisposable)New(hostType, profile, Array.CreateInstance(provider, 0),
            null!, null!, null!, null!, null!, null!);
    }

    internal async Task WriteTabsAsync(string profile, bool draft)
    {
        string file = Path.Combine(profile, "booru-search-tabs.json");
        string kind = draft ? "draft" : "full";
        using Stream fixture = typeof(Legacy113ProfileWriter).Assembly
            .GetManifestResourceStream($"MeowChan.DesktopTests.Fixtures.Booru112.{kind}.json")!;
        JsonObject seed = JsonNode.Parse(fixture)!.AsObject();
        if (!draft)
        {
            JsonNode tab = seed["tabs"]![seed["activeIndex"]!.GetValue<int>()]!;
            tab["isEnd"] = false;
            tab["maximumPage"] = 8;
            tab["lastResultPage"] = 5;
        }
        await File.WriteAllTextAsync(file, seed.ToJsonString());

        using var lease = (IDisposable)Call(_lease, null, "Acquire", profile)!;
        object admission = Get(lease, "Admission")!;
        Call(admission.GetType(), admission, "CompleteStartup");
        Type storeType = _desktop.GetType("MeowChan.Desktop.Booru.BooruSearchTabStore", true)!;
        object store = New(storeType, lease);
        object snapshot = LoadTabs(storeType, store);
        Call(storeType, store, "Save", snapshot, 30);
        Assert.True(await (Task<bool>)Get(store, "PendingSave")!);
        Assert.True(File.Exists(file));
    }

    internal async Task CheckMigratedTabsResistLegacySaveAsync(string originalProfile, string restoredProfile)
    {
        Type storeType = _desktop.GetType("MeowChan.Desktop.Booru.BooruSearchTabStore", true)!;
        using var sourceLease = (IDisposable)Call(_lease, null, "Acquire", originalProfile)!;
        object sourceAdmission = Get(sourceLease, "Admission")!;
        Call(sourceAdmission.GetType(), sourceAdmission, "CompleteStartup");
        object populated = LoadTabs(storeType, New(storeType, sourceLease));
        Assert.Equal(33, Assert.IsAssignableFrom<Array>(Get(populated, "Tabs")).Length);

        using var restoredLease = (IDisposable)Call(_lease, null, "Acquire", restoredProfile)!;
        object admission = Get(restoredLease, "Admission")!;
        Call(admission.GetType(), admission, "CompleteStartup");
        object store = New(storeType, restoredLease);
        Assert.Null(ReadTabs(storeType, store));
        Call(storeType, store, "Save", populated, 30);
        Assert.False(await (Task<bool>)Get(store, "PendingSave")!);
    }

    internal static void CheckMigratedBooruTabs(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        BooruSearchTabState state = Assert.IsType<BooruSearchTabState>(new BooruSearchTabStore(lease).Read());
        Assert.Equal(BooruTabDocument.MaximumTabs, state.Tabs.Length);
        BooruSearchTabTarget active = Assert.IsType<BooruSearchTabTarget>(state.Tabs[state.ActiveIndex]);
        Assert.Equal(2, active.Page);
        Assert.Equal(5, active.LastResultPage);
        Assert.Equal("draft_17", active.Query);
    }

    internal void CheckLegacyBooruTabs(string profile)
    {
        using var lease = (IDisposable)Call(_lease, null, "Acquire", profile)!;
        object admission = Get(lease, "Admission")!;
        Call(admission.GetType(), admission, "CompleteStartup");
        Type tabStore = _desktop.GetType("MeowChan.Desktop.Booru.BooruSearchTabStore", true)!;
        object snapshot = LoadTabs(tabStore, New(tabStore, lease));
        var tabs = Assert.IsAssignableFrom<Array>(Get(snapshot, "Tabs"));
        Assert.Equal(33, tabs.Length);
        object active = tabs.GetValue((int)Get(snapshot, "ActiveIndex")!)!;
        Assert.Equal(2, Get(active, "Page"));
        Assert.Equal(5, Get(active, "LastResultPage"));
    }

    internal void CheckAndEditNonTabData(string profile, string downloads, string originalName, bool edit, string? previous = null)
    {
        using var lease = (IDisposable)Call(_lease, null, "Acquire", profile)!;
        object settings = Call(_config, null, "LoadConfig", profile, lease)!;
        Assert.Equal(downloads, Get(settings, "DownloadPath"));
        Assert.Equal(edit ? "en" : "de", Get(settings, "Language"));
        Type sessionType = _library.GetType("MeowChan.Persistence.SessionStore", true)!;
        object store = Activator.CreateInstance(sessionType, profile, lease)!;
        Task read = (Task)Call(sessionType, store, "LoadAsync", CancellationToken.None)!;
        read.GetAwaiter().GetResult();
        object session = Get(Get(read, "Result")!, "Snapshot")!;
        var directories = Assert.IsType<Dictionary<string, string>>(Get(session, "DownloadDirectories"));
        if (previous is null) Assert.Equal(downloads, Assert.Single(directories).Value);
        else
        {
            Assert.Equal(2, directories.Count);
            Assert.Equal(downloads, directories["https://boards.4chan.org/g/thread/123"]);
            Assert.Equal(previous, directories["https://boards.4chan.org/g/thread/456"]);
        }
        object admission = Get(lease, "Admission")!;
        Call(admission.GetType(), admission, "CompleteStartup");
        Type catalogType = _library.GetType("MeowChan.Archive.BooruCatalogStore", true)!;
        object catalog = New(catalogType, profile, lease);
        object? post = Call(catalogType, catalog, "TryGetPost", "danbooru", "123");
        Assert.NotNull(post);
        Assert.IsType(_library.GetType("MeowChan.Archive.BooruPostRecord", true)!, post);
        Assert.Equal("fixture-asset", Get(post, "LocalAssetId"));
        Assert.Equal(Path.Combine(downloads, originalName), Get(post, "LocalPath"));
        if (previous is not null)
        {
            object? secondary = Call(catalogType, catalog, "TryGetPost", "danbooru", "456");
            Assert.NotNull(secondary);
            Assert.Equal("fixture-secondary", Get(secondary, "LocalAssetId"));
            Assert.Equal(Path.Combine(previous, originalName), Get(secondary, "LocalPath"));
        }
        Assert.Null(Call(catalogType, catalog, "TryGetPost", "e621", "123"));
        var findings = Assert.IsAssignableFrom<System.Collections.IEnumerable>(Get(post, "Findings")).Cast<object>();
        if (!edit)
        {
            object finding = Assert.Single(findings);
            Assert.Equal("Search", Get(finding, "Kind")!.ToString());
            Assert.Null(Get(finding, "Query"));
            return;
        }

        Assert.Empty(findings);
        object search = Enum.Parse(_library.GetType("MeowChan.Archive.BooruFindingKind", true)!, "Search");
        const string md5Query = "md5:0123456789abcdef0123456789abcdef";
        string catalogPath = Path.Combine(profile, "booru-catalog.json");
        byte[] before = File.ReadAllBytes(catalogPath);
        var rejection = Assert.Throws<TargetInvocationException>(() => Call(catalogType, catalog, "AddFinding",
            "danbooru", "123", search, null, md5Query, DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.IsType<ArgumentException>(rejection.InnerException);
        Assert.Equal(before, File.ReadAllBytes(catalogPath));
        Call(catalogType, catalog, "AddFinding", "danbooru", "123", search, null, null,
            DateTimeOffset.UtcNow, CancellationToken.None);

        Set(settings, "Language", "de");
        Call(_config, settings, "SaveConfig", profile);
    }

    internal void CheckEmptyReturnAndEdit(string profile, string downloads, bool edit)
    {
        using var lease = (IDisposable)Call(_lease, null, "Acquire", profile)!;
        object settings = Call(_config, null, "LoadConfig", profile, lease)!;
        if (edit)
        {
            Set(settings, "DownloadPath", downloads);
            Call(_config, settings, "SaveConfig", profile);
            File.WriteAllText(Path.Combine(profile, "booru-catalog.json"), """{"schemaVersion":1,"posts":[],"watchers":[]}""");
        }
        Assert.Equal(downloads, Get(settings, "DownloadPath"));
        Type catalogType = _library.GetType("MeowChan.Archive.BooruCatalogStore", true)!;
        object catalog = New(catalogType, profile, lease);
        object snapshot = Call(catalogType, catalog, "Read")!;
        Assert.Equal(1, Get(snapshot, "SchemaVersion"));
        Assert.Empty(Assert.IsAssignableFrom<System.Collections.IEnumerable>(Get(snapshot, "Watchers")));
        var posts = Assert.IsAssignableFrom<System.Collections.IEnumerable>(Get(snapshot, "Posts")).Cast<object>();
        if (edit)
        {
            Assert.Empty(posts);
            UpsertPost(catalogType, catalog, "456");
        }
        else
        {
            object post = Assert.Single(posts);
            Assert.Equal("456", Get(post, "PostId"));
            Assert.Equal("None", Get(post, "OriginalIntent")!.ToString());
        }
    }

    private void UpsertPost(Type catalogType, object catalog, string postId)
    {
        Type claimType = _library.GetType("MeowChan.Archive.BooruPostClaim", true)!;
        ConstructorInfo constructor = claimType.GetConstructors().Single(item => item.GetParameters().Length == 14);
        object claim = constructor.Invoke(constructor.GetParameters().Select((parameter, index) => index switch
        {
            0 => "danbooru",
            1 => postId,
            2 => Activator.CreateInstance(parameter.ParameterType),
            _ => parameter.DefaultValue
        }).ToArray());
        Call(catalogType, catalog, "UpsertPost", claim, DateTimeOffset.UtcNow, CancellationToken.None);
    }

    private object LoadTabs(Type storeType, object store)
    {
        object? snapshot = ReadTabs(storeType, store);
        Assert.NotNull(snapshot);
        Assert.IsType(_desktop.GetType("MeowChan.Desktop.Booru.BooruTabSnapshot", true)!, snapshot);
        return snapshot;
    }

    private object? ReadTabs(Type storeType, object store)
    {
        Type viewType = _desktop.GetType("MeowChan.Desktop.Booru.BooruSearchView", true)!;
        ConstructorInfo constructor = viewType.GetConstructors().Single(item => item.GetParameters().Length == 16);
        object blank = constructor.Invoke(constructor.GetParameters().Select(parameter =>
            parameter.ParameterType == typeof(string) ? "danbooru"
            : parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null).ToArray());
        return Call(storeType, store, "Load", blank, 30, null);
    }

    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static object New(Type type, params object[] args) =>
        Activator.CreateInstance(type, Members, binder: null, args, culture: null)!;

    private static object? Call(Type type, object? instance, string name, params object?[] args) =>
        type.GetMethods(Members).Single(method => method.Name == name && method.GetParameters().Length == args.Length)
            .Invoke(instance, args);

    private static object? Get(object instance, string property) => instance.GetType().GetProperty(property, Members)!.GetValue(instance);

    private static void Set(object instance, string property, object value) =>
        instance.GetType().GetProperty(property, Members)!.SetValue(instance, value);

    public void Dispose() => Unload();
}

internal sealed class Legacy113WriterFactAttribute : FactAttribute
{
    public Legacy113WriterFactAttribute()
    {
        if (!File.Exists(Path.Combine(Legacy113ProfileWriter.DirectoryPath, "MeowChan.dll")))
            Skip = "Provision the 1.1.3 writer fixture with Fixtures/ProfileUpgrade/extract-linux-writer.py.";
    }
}
