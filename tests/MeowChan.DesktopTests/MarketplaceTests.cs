using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Distribution;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Diagnostics;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MarketplaceTests
{
    private static readonly SemanticVersion FixtureAppVersion = SemanticVersion.Parse("1.2.0");
    private static readonly Uri Source = MarketplaceSettings.Repository(MarketplaceSettings.DefaultSource);
    private static readonly string Sha = new('a', 64);
    private static readonly byte[] AssemblyBytes = [2, 7, 1, 8];

    [Fact]
    public void StrictIndexSupportsBothKindsAndChecksRepositoryProvenance()
    {
        JsonObject plugin = PluginEntry();
        plugin["future"] = new JsonObject { ["nested"] = true };
        MarketplaceEntry[] entries = Parse(Index(plugin, ModelEntry()));
        Assert.Equal(2, entries.Length);
        Assert.True(entries[0].Official);
        Assert.Equal(10, entries[0].Bytes);
        Assert.Equal("MIT", entries[0].Licenses.Code);
        Assert.Equal("https://raw.githubusercontent.com/grassmann-it/meowplugins/main/plugin.dll", entries[0].Files[1].Url.AbsoluteUri);
        Assert.Equal(MarketplaceKind.ModelPack, entries[1].Kind);
        Assert.Equal("Apache-2.0", entries[1].Licenses.Weights);
        Assert.Equal("https://github.com/vendor/catalog/releases/download/v1/model.onnx", entries[1].Files[1].Url.AbsoluteUri);

        Uri community = MarketplaceSettings.Repository("https://GitHub.com/Example/Plugin-Catalog.git/");
        Assert.Equal("https://github.com/example/plugin-catalog", community.AbsoluteUri);
        Assert.False(Assert.Single(MarketplaceIndex.Parse(Index(plugin.DeepClone()), community, MarketplaceSettings.Default)).Official);
    }

    [Theory]
    [InlineData("1.2.0-alpha1", false)]
    [InlineData("1.2.0", true)]
    public void StableAppMinimumRequiresTheFinalRelease(string appVersion, bool supported)
    {
        MarketplaceEntry entry = Assert.Single(Parse(Index(PluginEntry())));
        Assert.Equal(supported, entry.Supports("linux-x64", SemanticVersion.Parse(appVersion), SemanticVersion.Parse(SdkContract.Version)));
    }

    [Fact]
    public async Task SessionWithoutVersionOverrideAssessesVisibleAvailabilityAgainstBuiltDesktopVersion()
    {
        string? rawInformational = typeof(MarketplaceSession).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.False(string.IsNullOrWhiteSpace(rawInformational));
        SemanticVersion builtDesktop = SemanticVersion.Parse(rawInformational!);
        string[] core = rawInformational!.Split(['-', '+'])[0].Split('.');
        Assert.Equal(3, core.Length);
        string coreVersion = string.Join('.', core);
        string nextPatch = $"{core[0]}.{core[1]}.{int.Parse(core[2]) + 1}";

        using Fixture fixture = new();
        JsonObject currentFinal = PluginEntry("fixture.current-final");
        currentFinal["minAppVersion"] = coreVersion;
        JsonObject prereleaseMin = PluginEntry("fixture.prerelease-min");
        prereleaseMin["minAppVersion"] = coreVersion + "-alpha1";
        JsonObject newerPatch = PluginEntry("fixture.newer-patch");
        newerPatch["minAppVersion"] = nextPatch;
        fixture.Http.Content["index.json"] = Index(currentFinal, prereleaseMin, newerPatch);

        // Intentionally omit appVersion so MarketplaceSession reads the real built Desktop assembly metadata.
        MarketplaceSession session = fixture.NewSessionWithoutAppVersionOverride();
        MarketplaceCatalog catalog = await session.LoadCatalogAsync(CancellationToken.None);
        Assert.Equal(0, catalog.FailedSources);

        MarketplaceAvailability expectedFinal = builtDesktop.IsPrerelease
            ? MarketplaceAvailability.Incompatible : MarketplaceAvailability.Install;
        Assert.Equal(expectedFinal, Assert.Single(catalog.Items, item => item.Entry.Id == "fixture.current-final").Availability);
        Assert.Equal(MarketplaceAvailability.Install, Assert.Single(catalog.Items, item => item.Entry.Id == "fixture.prerelease-min").Availability);
        Assert.Equal(MarketplaceAvailability.Incompatible, Assert.Single(catalog.Items, item => item.Entry.Id == "fixture.newer-patch").Availability);
    }

    [Theory]
    [InlineData("missingHash")]
    [InlineData("badHash")]
    [InlineData("badVersion")]
    [InlineData("badLicense")]
    [InlineData("traversal")]
    [InlineData("pathConflict")]
    [InlineData("insecureUrl")]
    [InlineData("credentialedUrl")]
    [InlineData("badRid")]
    [InlineData("duplicateId")]
    [InlineData("overflow")]
    [InlineData("unknownKind")]
    [InlineData("negativeSize")]
    public void InvalidEntriesAreRejected(string reason)
    {
        JsonObject plugin = PluginEntry();
        JsonArray array = plugin["files"]!.AsArray();
        JsonObject file = array[1]!.AsObject();
        switch (reason)
        {
            case "missingHash": file.Remove("sha256"); break;
            case "badHash": file["sha256"] = "fff"; break;
            case "badVersion": plugin["version"] = "01.0.0"; break;
            case "badLicense": plugin["licenses"]!["code"] = "Definitely-A-License"; break;
            case "traversal": file["path"] = "../bin/plugin.dll"; break;
            case "pathConflict": array.Add(ArtifactFile("license", "PLUGIN.dll/LICENSE", "LICENSE", 1, Sha)); break;
            case "insecureUrl": file["url"] = "http://github.com/a/b"; break;
            case "credentialedUrl": file["url"] = "https://token@github.com/a/b"; break;
            case "badRid": plugin["rids"] = new JsonArray("any", "linux-x64"); break;
            case "overflow": file["bytes"] = long.MaxValue; break;
            case "unknownKind": plugin["kind"] = "new-type"; break;
            case "negativeSize": file["bytes"] = -1; break;
        }

        byte[] bytes = reason == "duplicateId" ? Index(plugin, plugin.DeepClone()) : Index(plugin);
        Assert.Throws<InvalidDataException>(() => Parse(bytes));
    }

    [Fact]
    public void IndexLimitsAreInclusiveAndDuplicatesAreRejected()
    {
        MarketplaceSettings limits = MarketplaceSettings.Default with { IndexKiB = 16, Entries = 1, DownloadMiB = 1 };
        JsonObject entry = PluginEntry();
        entry["files"]![1]!["bytes"] = limits.DownloadBytes - 6;
        byte[] index = Index(entry);
        byte[] padded = index.Concat(Enumerable.Repeat((byte)' ', limits.IndexBytes - index.Length)).ToArray();
        Assert.Equal(limits.DownloadBytes, Assert.Single(Parse(padded, limits)).Bytes);
        Assert.Throws<InvalidDataException>(() => Parse([.. padded, (byte)' '], limits));

        entry["files"]![1]!["bytes"] = limits.DownloadBytes - 5;
        Assert.Throws<InvalidDataException>(() => Parse(Index(entry.DeepClone()), limits));
        Assert.Throws<InvalidDataException>(() => Parse(Index(PluginEntry(), ModelEntry()), limits));
        Assert.Throws<JsonException>(() => Parse(Encoding.UTF8.GetBytes("""{"schemaVersion":1,"entries":[],"schemaVersion":1}""")));
        Assert.Throws<InvalidDataException>(() => Parse([.. index, 0xff]));
        Assert.Throws<InvalidDataException>(() => Parse(Encoding.UTF8.GetBytes("""{"schemaVersion":2,"entries":[]}""")));
        Assert.Throws<ArgumentException>(() => (limits with { DownloadMiB = MarketplaceSettings.DownloadRange.Maximum + 1 }).Normalize());
    }

    [Fact]
    public async Task OfflineCacheUsesTheLastGoodCatalogAndSavesSettingsSeparately()
    {
        using Fixture fixture = new();
        fixture.Http.Content["index.json"] = Index(PluginEntry());
        Assert.Empty((await fixture.Session.ReadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(0, fixture.Http.Requests);
        Assert.Single((await fixture.Session.LoadCatalogAsync(CancellationToken.None)).Items);
        fixture.Http.Content["index.json"] = [];
        MarketplaceCatalog cached = await fixture.Session.LoadCatalogAsync(CancellationToken.None);
        Assert.Equal(1, cached.FailedSources);
        Assert.Single(cached.Items);
        Assert.Single((await fixture.NewSession().ReadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(2, fixture.Http.Requests);

        MarketplaceSettings settings = MarketplaceSettings.Default with { Sources = ["https://github.com/user/another"] };
        fixture.Session.SaveSettings(settings, CancellationToken.None);
        Assert.Equal(settings.Sources, (await fixture.NewSession().ReadSettingsAsync(CancellationToken.None)).Sources);
        Assert.Empty((await fixture.Session.ReadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(2, fixture.Http.Requests);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "distribution", "marketplace-settings.json")));
        fixture.AssertUnpublished();
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(1, 1, true)]
    [InlineData(8, 9, false)]
    [InlineData(32, 32, true)]
    [InlineData(32, 33, false)]
    [InlineData(33, 1, false)]
    public void SourceCountAndLimitAreValidatedTogether(int limit, int count, bool valid)
    {
        string[] sources = Enumerable.Range(1, count).Select(i => $"https://github.com/user/repo-{i}").ToArray();
        MarketplaceSettings settings = MarketplaceSettings.Default with { SourceLimit = limit, Sources = sources };
        if (valid) Assert.Equal(sources, settings.Normalize().Sources);
        else Assert.Throws<ArgumentException>(() => settings.Normalize());
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("hash")]
    [InlineData("byteCount")]
    [InlineData("wrongRid")]
    [InlineData("wrongBundleRid")]
    public async Task RejectionNeverImportsStartsAWorkerOrPublishes(string reason)
    {
        using Fixture fixture = new();
        JsonObject plugin = PluginEntry();
        if (reason == "wrongRid") plugin["rids"] = new JsonArray("win-x64");
        if (reason == "wrongBundleRid")
        {
            byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new PluginBundleManifest(1, "plugin.dll",
                MarketplaceStore.Hash(AssemblyBytes), Sha, Sha, [new("runtime", "runtime.dll", MarketplaceStore.Hash(AssemblyBytes), "win-x64")]));
            plugin["files"] = new JsonArray(ArtifactFile("bundle", "plugin.plugin.json", "plugin.plugin.json", manifest.Length, MarketplaceStore.Hash(manifest)),
                ArtifactFile("assembly", "plugin.dll", "plugin.dll", AssemblyBytes.Length, MarketplaceStore.Hash(AssemblyBytes)),
                ArtifactFile("runtime", "runtime.dll", "runtime.dll", AssemblyBytes.Length, MarketplaceStore.Hash(AssemblyBytes)));
            plugin["licenses"]!["runtime"] = "MIT";
            fixture.Http.Content["plugin.plugin.json"] = manifest;
            fixture.Http.Content["plugin.dll"] = AssemblyBytes;
            fixture.Http.Content["runtime.dll"] = AssemblyBytes;
        }
        else fixture.Http.Content["plugin.plugin.json"] = reason == "byteCount" ? [1] : [1, 2, 3, 4, 5, 6];

        MarketplaceEntry entry = Assert.Single(Parse(Index(plugin)));
        int consent = 0;
        Task<bool> Confirm(MarketplaceItem _, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            consent++;
            Assert.Equal(0, fixture.Http.Requests);
            return Task.FromResult(reason != "decline");
        }
        if (reason == "decline")
            Assert.Equal(MarketplaceInstallResult.Declined, await fixture.Session.InstallAsync(entry, Confirm, CancellationToken.None));
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Session.InstallAsync(entry, Confirm, CancellationToken.None));

        Assert.Equal(reason == "wrongRid" ? 0 : 1, consent);
        Assert.Equal(reason is "decline" or "wrongRid" ? 0 : reason == "wrongBundleRid" ? 3 : 1, fixture.Http.Requests);
        Assert.Empty(await fixture.Session.ReadStartupPluginsAsync(CancellationToken.None));
        fixture.AssertUnpublished();
    }

    [Fact]
    public async Task FakeHttpPluginInstallationUsesTheRealBundleImporterAndIsolatedWorker()
    {
        using Fixture fixture = new();
        string application = AppContext.BaseDirectory;
        string apphost = Path.Combine(application, OperatingSystem.IsWindows() ? "MeowChan.exe" : "MeowChan");
        await using PluginCompilationService installer = new(new PluginCompilerOptions(apphost,
            Path.Combine(application, "plugin-compiler"), Path.Combine(fixture.Root, "plugin-cache"))
        { EntryArgument = ProcessEntry.CompilerSwitch });
        await using PluginWorkerManager workers = new();
        PluginWorkerLaunch launch = new(apphost, [ProcessEntry.WorkerSwitch], Path.Combine(fixture.Root, "marketplace-test-workers"));
        string manifestPath = Path.Combine(application, "plugins", "MeowChan.HashBlocklistFilter.plugin.json");
        byte[] manifest = await File.ReadAllBytesAsync(manifestPath);
        PluginBundleManifest bundle = JsonSerializer.Deserialize<PluginBundleManifest>(manifest)!;
        byte[] assembly = await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(manifestPath)!, bundle.AssemblyRelativePath));
        int probes = 0;
        bool consent = false;
        MarketplaceSession session = fixture.NewSession(installer, async (artifact, token) =>
        {
            Assert.True(consent);
            Assert.True(artifact.VerifyAssemblyOnLoad);
            probes++;
            return await workers.DescribeAsync(launch, artifact, token);
        });
        JsonObject plugin = PluginEntry("meowchan.filter.hash-blocklist");
        plugin["files"] = new JsonArray(
            ArtifactFile("bundle", "plugin.plugin.json", "plugin.plugin.json", manifest.Length, MarketplaceStore.Hash(manifest)),
            ArtifactFile("assembly", bundle.AssemblyRelativePath, "plugin.dll", assembly.Length, MarketplaceStore.Hash(assembly)));
        fixture.Http.Content["index.json"] = Index(plugin);
        fixture.Http.Content["plugin.plugin.json"] = manifest;
        fixture.Http.Content["plugin.dll"] = assembly;

        MarketplaceItem item = Assert.Single((await session.LoadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(MarketplaceAvailability.Install, item.Availability);
        MarketplaceInstallResult result = await session.InstallAsync(item.Entry,
            (_, _) => { consent = true; return Task.FromResult(true); }, CancellationToken.None);
        Assert.Equal(MarketplaceInstallResult.PluginRegistered, result);
        Assert.Equal(1, probes);
        Assert.Empty(workers.GetSnapshots());
        MarketplaceApprovedPlugin approved = Assert.Single(await session.ReadStartupPluginsAsync(CancellationToken.None));
        Assert.DoesNotContain(Path.Combine(fixture.Root, "plugins"), approved.ManifestPath, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "plugins")));
        PluginProfileSnapshot snapshot = await fixture.Profile.ReadAsync();
        Assert.Equal(item.Entry.Id, Assert.Single(snapshot.Plugins).PluginId);
        using IPluginBundleImportBatch batch = installer.BeginImportBatch();
        PluginBuildResult reimport = await MarketplaceSession.ImportApprovedAsync(approved, batch, CancellationToken.None);
        Assert.Equal(approved.Receipt.ExecutionRevision, reimport.Artifact?.ExecutionRevision);
        Assert.Equal(MarketplaceAvailability.Installed, Assert.Single((await session.ReadCatalogAsync(CancellationToken.None)).Items).Availability);

        var old = Assert.Single(Assert.Single(snapshot.Plugins).Candidates);
        PluginArtifact savedArtifact = Assert.IsType<PluginArtifact>(old.Artifact);
        Assert.Equal(bundle.AssemblySha256, approved.Receipt.AssemblySha256);
        PluginArtifact prepared = await session.PrepareArtifactForStartAsync(savedArtifact, CancellationToken.None);
        Assert.True(prepared.VerifyAssemblyOnLoad);
        Assert.Equal(bundle.AssemblySha256, prepared.AssemblySha256);

        PluginArtifact wrongHash = savedArtifact with { AssemblySha256 = new string('0', 64) };
        PluginWorkerException error = await Assert.ThrowsAsync<PluginWorkerException>(() =>
            session.PrepareArtifactForStartAsync(wrongHash, CancellationToken.None));
        Assert.Contains("approved assembly SHA-256", error.Message, StringComparison.Ordinal);
        snapshot = await fixture.Profile.ApplyStartupAsync([new(old.CandidateId, old.PluginId, old.Artifact, old.Description,
            CandidatePath: old.CandidatePath)], snapshot.Revision);
        Assert.Equal("1.0.0", Assert.Single(snapshot.Plugins).Active?.Description.PluginVersion);

        // Publish a second version of the same test filter through the normal compiler and bundle format.
        string source = await File.ReadAllTextAsync(Path.Combine(application, "plugins", "sources", "HashBlocklistFilter.cs"));
        string updatedSourcePath = Path.Combine(fixture.Root, "HashBlocklistFilter.cs");
        await File.WriteAllTextAsync(updatedSourcePath, source.Replace(
            "\"1.0.0\", SdkContract.Version", "\"1.0.1\", SdkContract.Version", StringComparison.Ordinal));
        PluginBuildResult compiled = await installer.BuildAsync(updatedSourcePath);
        PluginArtifact artifact = Assert.IsType<PluginArtifact>(compiled.Artifact);
        byte[] updatedAssembly = await File.ReadAllBytesAsync(artifact.AssemblyPath);
        byte[] updatedManifest = JsonSerializer.SerializeToUtf8Bytes(new PluginBundleManifest(1, "plugin.dll",
            artifact.AssemblySha256, artifact.SdkFingerprint, artifact.CompilerFingerprint, []));
        JsonObject updatedEntry = PluginEntry(item.Entry.Id);
        updatedEntry["version"] = "1.0.1";
        updatedEntry["files"] = new JsonArray(
            ArtifactFile("bundle", "plugin.plugin.json", "plugin.plugin.json", updatedManifest.Length, MarketplaceStore.Hash(updatedManifest)),
            ArtifactFile("assembly", "plugin.dll", "plugin.dll", updatedAssembly.Length, MarketplaceStore.Hash(updatedAssembly)));
        fixture.Http.Content["index.json"] = Index(updatedEntry);
        fixture.Http.Content["plugin.plugin.json"] = updatedManifest;
        fixture.Http.Content["plugin.dll"] = updatedAssembly;

        MarketplaceItem update = Assert.Single((await session.LoadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(MarketplaceAvailability.Update, update.Availability);
        Assert.Equal("1.0.0", update.InstalledVersion);
        Assert.Equal(MarketplaceInstallResult.PluginRegistered, await session.InstallAsync(update.Entry, (_, _) => Task.FromResult(true), CancellationToken.None));
        snapshot = await fixture.Profile.ReadAsync();
        var pluginState = Assert.Single(snapshot.Plugins);
        Assert.Equal("1.0.0", pluginState.Active?.Description.PluginVersion);
        var replacement = Assert.Single(pluginState.Candidates, candidate => candidate.Description?.PluginVersion == "1.0.1");
        snapshot = await fixture.Profile.SelectCandidateAsync(pluginState.PluginId, replacement.CandidateId, snapshot.Revision);
        PluginCandidateObservation[] observed = Assert.Single(snapshot.Plugins).Candidates
            .Select(candidate => new PluginCandidateObservation(candidate.CandidateId, candidate.PluginId, candidate.Artifact, candidate.Description,
                CandidatePath: candidate.CandidatePath)).ToArray();
        snapshot = await fixture.Profile.ApplyStartupAsync(observed, snapshot.Revision);
        pluginState = Assert.Single(snapshot.Plugins);
        Assert.Equal("1.0.1", pluginState.Active?.Description.PluginVersion);
        Assert.Equal("1.0.0", pluginState.LastGood?.Description.PluginVersion);
        using JsonDocument profileContents = JsonDocument.Parse(await File.ReadAllBytesAsync(fixture.Profile.StorePath));
        Assert.Equal(1, profileContents.RootElement.GetProperty("version").GetInt32());
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "plugins")));

        await File.AppendAllTextAsync(approved.ManifestPath, " ");
        await Assert.ThrowsAsync<InvalidDataException>(() => MarketplaceSession.ImportApprovedAsync(approved, batch, CancellationToken.None));
        Assert.Equal(2, probes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedDownloadLeavesReplacementProfileUntouched(bool cancel)
    {
        using TempDirectory workspace = new();
        string active = Path.Combine(workspace.Path, "active");
        string original = Directory.CreateDirectory(Path.Combine(workspace.Path, "original")).FullName;
        string originalProfile = Path.Combine(original, "profile");
        // The Windows lease holds a file in the original tree without delete sharing.
        // Switch an ancestor junction so the lease stays held and the profile itself stays a real directory.
        if (OperatingSystem.IsWindows()) ProfileUpgradeLinkTests.CreateJunction(active, original);
        using Fixture fixture = new(Path.Combine(active, "profile"));
        using CancellationTokenSource cancellation = new();
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new PluginBundleManifest(1, "plugin.dll",
            MarketplaceStore.Hash(AssemblyBytes), Sha, Sha, []));
        string manifestName = $"{Guid.NewGuid():N}.plugin.json";
        JsonObject plugin = PluginEntry();
        plugin["files"]![0] = ArtifactFile("bundle", manifestName, "plugin.plugin.json", manifest.Length, MarketplaceStore.Hash(manifest));
        MarketplaceEntry entry = Assert.Single(Parse(Index(plugin)));
        fixture.Http.Content["plugin.plugin.json"] = manifest;
        fixture.Http.Content["plugin.dll"] = AssemblyBytes;
        TaskCompletionSource downloading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Http.BeforeResponse = (name, token) =>
        {
            if (name != "plugin.dll") return Task.CompletedTask;
            downloading.SetResult();
            return resume.Task.WaitAsync(token);
        };

        Task<MarketplaceInstallResult> install = fixture.Session.InstallAsync(entry, (_, _) => Task.FromResult(true), cancellation.Token);
        string? stage = null;
        try
        {
            await downloading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // The second response is held while the unique downloaded manifest identifies this attempt's stage.
            stage = Assert.Single(Directory.EnumerateDirectories(Path.GetTempPath(), "meowchan-marketplace-*"),
                path => File.Exists(Path.Combine(path, manifestName)));
            Assert.Equal(manifest, await File.ReadAllBytesAsync(Path.Combine(stage, manifestName)));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "distribution")));
            if (OperatingSystem.IsWindows()) Directory.Delete(active);
            else Directory.Move(fixture.Root, originalProfile);
            Directory.CreateDirectory(fixture.Root);
            Assert.True(ProfileLease.IsInUse(originalProfile));
            string sentinel = Path.Combine(fixture.Root, "replacement.tmp");
            await File.WriteAllTextAsync(sentinel, "replacement");

            if (cancel)
            {
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => install);
            }
            else
            {
                resume.SetResult();
                InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => install);
                Assert.Contains("profile directory identity", error.Message, StringComparison.Ordinal);
            }
            Assert.False(Path.Exists(stage), $"Marketplace staging still exists: {stage}");
            Assert.Equal(sentinel, Assert.Single(Directory.EnumerateFileSystemEntries(fixture.Root)));
            Assert.Equal("replacement", await File.ReadAllTextAsync(sentinel));
            Assert.False(Directory.Exists(Path.Combine(originalProfile, "distribution")));
            fixture.AssertUnpublished();
        }
        finally
        {
            await cancellation.CancelAsync();
            try { await install; }
            catch (Exception error) when (error is InvalidDataException or OperationCanceledException) { }
            finally
            {
                if (stage is not null && Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            }
        }
    }

    [Fact]
    public async Task FakeHttpModelInstallationUsesTheExistingActiveSlot()
    {
        using Fixture fixture = new();
        byte[] weights = [2, 3, 5, 7];
        string hash = MarketplaceStore.Hash(weights);
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = "meowchan-local-tagger", version = 1, publisher = "Fixture Publisher", modelId = "fixture.model",
            revision = "upstream-change", sizeBytes = weights.Length, sha256 = hash, license = "Apache-2.0",
            tags = new[] { new { name = "cat", category = "general" } },
            preprocessing = new
            {
                inputName = "input", outputName = "scores", layout = "NCHW", width = 2, height = 2, color = "RGB",
                resize = "stretch", interpolation = "bilinear", pad = (int[]?)null, scale = 1, mean = new[] { 0, 0, 0 },
                standardDeviation = new[] { 1, 1, 1 }, scoreTransform = "sigmoid"
            }
        });
        JsonObject entry = ModelEntry();
        entry["files"] = new JsonArray(ArtifactFile("model-manifest", "manifest.json", "manifest.json", manifest.Length, MarketplaceStore.Hash(manifest)),
            ArtifactFile("weights", "model.onnx", "model.onnx", weights.Length, hash));
        fixture.Http.Content["index.json"] = Index(entry);
        fixture.Http.Content["manifest.json"] = manifest;
        fixture.Http.Content["model.onnx"] = weights;
        MarketplaceItem item = Assert.Single((await fixture.Session.LoadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(MarketplaceInstallResult.ModelInstalled,
            await fixture.Session.InstallAsync(item.Entry, (_, _) => Task.FromResult(true), CancellationToken.None));
        LocalTaggerModelPackage? active = await fixture.Models.VerifyInstalledAsync(CancellationToken.None);
        Assert.Equal(hash, active?.Manifest.Sha256);
        MarketplaceItem installed = Assert.Single((await fixture.Session.ReadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(MarketplaceAvailability.Installed, installed.Availability);
        Assert.Equal("1.0.0", installed.InstalledVersion);
        fixture.AssertUnpublished();
    }

    [Legacy113WriterFact]
    public async Task TaggerInstallAndUpdateKeepTheStoreReadableToTheReleased113Validator()
    {
        using Fixture fixture = new();
        using Legacy113ProfileWriter legacy = new();
        await using PluginCompilationService compiler = CreateCompiler(fixture.Root);
        await using PluginWorkerManager workers = new();
        PluginWorkerLaunch launch = new(TestApphost, [ProcessEntry.WorkerSwitch], Path.Combine(fixture.Root, "test-workers"));
        MarketplaceSession session = fixture.NewSession(compiler, (artifact, token) => workers.DescribeAsync(launch, artifact, token));

        await PublishTaggerInCatalogAsync(fixture.Http, compiler, fixture.Root, "1.0.0");
        Assert.Equal(MarketplaceInstallResult.PluginRegistered, await InstallCatalogPluginAsync(session, MarketplaceAvailability.Install));
        await legacy.CheckBlockedTaggerAsync(fixture.Root, TaggerId);
        PluginProfileSnapshot snapshot = await fixture.Profile.ReadAsync();
        PluginCandidateSnapshot first = Assert.Single(Assert.Single(snapshot.Plugins).Candidates);
        AssertTaggerOnly(first.Description);
        snapshot = await fixture.Profile.ApplyStartupAsync(
            [new(first.CandidateId, first.PluginId, first.Artifact, first.Description, CandidatePath: first.CandidatePath)], snapshot.Revision);
        AssertTaggerOnly(Assert.Single(snapshot.Plugins).Active?.Description);

        await PublishTaggerInCatalogAsync(fixture.Http, compiler, fixture.Root, "1.0.1");
        Assert.Equal(MarketplaceInstallResult.PluginRegistered, await InstallCatalogPluginAsync(session, MarketplaceAvailability.Update));
        await legacy.CheckBlockedTaggerAsync(fixture.Root, TaggerId);
        PluginActivationSnapshot updated = Assert.Single((await fixture.Profile.ReadAsync()).Plugins);
        AssertTaggerOnly(updated.Active?.Description);
        AssertTaggerOnly(Assert.Single(updated.Candidates, candidate => candidate.Description?.PluginVersion == "1.0.1").Description);
    }

    [Fact]
    public async Task DownloadedTaggerHasNoAppSecretsAtFirstDescribeOrRegularWorkerStart()
    {
        using TempDirectory profile = new();
        ConfigureProfile(profile.Path);
        using FakeHttp http = new();
        await using PluginCompilationService compiler = CreateCompiler(profile.Path);
        await PublishTaggerInCatalogAsync(http, compiler, profile.Path, "1.0.0");
        string[] variables = ["MEOWCHAN_MARKETPLACE_FIXTURE_SECRET", "GITHUB_TOKEN", "HTTPS_PROXY"];
        string?[] previous = variables.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            foreach (string variable in variables) Environment.SetEnvironmentVariable(variable, "https://fixture:secret@example.test:1234");
            await using (DesktopSessionHost host = new(profile.Path))
            {
                await host.StartAsync();
                Assert.Null(host.StartupError);
                PluginSession plugins = host.Plugins!;
                MarketplaceSession marketplace = CreateMarketplace(host, http);
                Assert.Equal(MarketplaceInstallResult.PluginRegistered, await InstallCatalogPluginAsync(marketplace, MarketplaceAvailability.Install));
                PluginActivationSnapshot saved = Assert.Single((await plugins.ProfileStore.ReadAsync()).Plugins, plugin => plugin.PluginId == TaggerId);
                Assert.Equal("Worker environment is clean.", Assert.Single(saved.Candidates).Description?.Description);
            }
            await using (DesktopSessionHost host = new(profile.Path))
            {
                await host.StartAsync();
                Assert.Null(host.StartupError);
                await using IPluginWorkerClient worker = await host.Plugins!.GetWorkerAsync(TaggerId, CancellationToken.None);
                Assert.Equal("Worker environment is clean.", worker.Description.Description);
            }
        }
        finally
        {
            for (int index = 0; index < variables.Length; index++) Environment.SetEnvironmentVariable(variables[index], previous[index]);
        }
    }

    [Fact]
    public async Task UnpinnedMarketplaceArtifactIsCheckedBeforeDescribeTestsProductionAndProfileChoice()
    {
        using TempDirectory profile = new();
        ConfigureProfile(profile.Path);
        using FakeHttp http = new();
        await using PluginCompilationService compiler = CreateCompiler(profile.Path);
        await PublishTaggerInCatalogAsync(http, compiler, profile.Path, "1.0.0");
        string receiptPath;
        await using (DesktopSessionHost first = new(profile.Path))
        {
            await first.StartAsync();
            MarketplaceSession marketplace = CreateMarketplace(first, http);
            Assert.Equal(MarketplaceInstallResult.PluginRegistered, await InstallCatalogPluginAsync(marketplace, MarketplaceAvailability.Install));
            MarketplaceApprovedPlugin package = Assert.Single(await marketplace.ReadStartupPluginsAsync(CancellationToken.None));
            receiptPath = Path.Combine(Path.GetDirectoryName(package.ManifestPath)!, ".receipt.json");
        }

        await using DesktopSessionHost host = new(profile.Path);
        await host.StartAsync();
        Assert.Null(host.StartupError);
        PluginSession plugins = host.Plugins!;
        IPluginProfileStore store = plugins.ProfileStore;
        PluginProfileSnapshot snapshot = await store.ReadAsync();
        PluginActivationSnapshot state = Assert.Single(snapshot.Plugins, plugin => plugin.PluginId == TaggerId);
        PluginReleaseSnapshot active = Assert.IsType<PluginReleaseSnapshot>(state.Active);
        PluginCandidateSnapshot candidate = Assert.Single(state.Candidates);
        Assert.Null(state.Pinned);
        await SetOtherRidAsync(receiptPath);

        using PerformanceDiagnostics.DiagnosticRun trace = PerformanceDiagnostics.BeginRun("marketplace-rid-start-paths", "", "");
        foreach (Func<Task> start in new Func<Task>[]
        {
            () => plugins.DescribeTestAsync(candidate.Artifact!),
            () => plugins.StartTestWorkerAsync(candidate.Artifact!, active.Configuration),
            () => plugins.GetWorkerAsync(TaggerId, CancellationToken.None)
        })
        {
            PluginWorkerException error = await Assert.ThrowsAsync<PluginWorkerException>(start);
            Assert.Contains("different runtime identifier", error.Message, StringComparison.Ordinal);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SelectCandidateAsync(TaggerId, candidate.CandidateId, snapshot.Revision));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveConfigurationAsync(TaggerId, candidate.CandidateId,
            active.Configuration, snapshot.Revision));
        Assert.DoesNotContain(trace.Snapshot().Events, item => item.Phase == "plugin.worker.spawn" && item.Asset == active.ExecutionRevision);
    }

    private static async Task SetOtherRidAsync(string receiptPath)
    {
        JsonObject receipt = JsonNode.Parse(await File.ReadAllTextAsync(receiptPath))!.AsObject();
        receipt["runtimeIdentifier"] = RuntimeInformation.RuntimeIdentifier == "win-x64" ? "linux-x64" : "win-x64";
        await File.WriteAllTextAsync(receiptPath, receipt.ToJsonString());
    }

    [Fact]
    public async Task PinnedMarketplaceReleaseWithIntactCacheCannotStartOnAnotherRid()
    {
        using TempDirectory profile = new();
        (string receiptPath, PluginReleaseSnapshot pinned) = await CreatePinnedMarketplaceReleaseAsync(profile.Path);

        // A profile copy keeps the package receipt, while its saved candidate and cache paths
        // can still refer to the original profile.
        using TempDirectory copied = new();
        string packageDirectory = Path.GetDirectoryName(receiptPath)!;
        await SetOtherRidAsync(CopyMarketplaceProfile(profile.Path, copied.Path, receiptPath));
        using PerformanceDiagnostics.DiagnosticRun trace = PerformanceDiagnostics.BeginRun("marketplace-rid", "", "");
        await using (DesktopSessionHost host = new(copied.Path))
        {
            await host.StartAsync();
            Assert.Null(host.StartupError);
            PluginSession plugins = host.Plugins!;
            PluginActivationSnapshot state = Assert.Single((await plugins.ProfileStore.ReadAsync()).Plugins, plugin => plugin.PluginId == TaggerId);
            Assert.Equal(pinned.ExecutionRevision, state.Pinned?.ExecutionRevision);
            Assert.Equal(Path.GetFileName(packageDirectory), state.Pinned?.Artifact.MarketplacePackageId);
            Assert.Equal(pinned.Artifact.AssemblyPath, state.Pinned?.Artifact.AssemblyPath);
            Assert.Null(state.Active);
            PluginWorkerException error = await Assert.ThrowsAsync<PluginWorkerException>(() => plugins.GetWorkerAsync(TaggerId, CancellationToken.None));
            Assert.Equal("source_unavailable", error.Code);
            Assert.Contains("different runtime identifier", error.Message, StringComparison.Ordinal);
            Assert.Empty(plugins.Runtime.GetSnapshots());
        }
        Assert.DoesNotContain(trace.Snapshot().Events, item => item.Phase == "plugin.worker.spawn" && item.Asset == pinned.ExecutionRevision);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("invalid")]
    [InlineData("removed-after-startup")]
    public async Task LegacyMarketplacePinWithIntactCacheRequiresItsOwnReadableReceipt(string receiptState)
    {
        using TempDirectory original = new();
        (string originalReceipt, PluginReleaseSnapshot pinned) = await CreatePinnedMarketplaceReleaseAsync(original.Path);
        using TempDirectory copied = new();
        bool removeAfterStartup = receiptState == "removed-after-startup";
        string profile = removeAfterStartup ? original.Path : copied.Path;
        string receipt = removeAfterStartup ? originalReceipt : CopyMarketplaceProfile(original.Path, profile, originalReceipt);
        await RemoveMarketplacePackageIdsAsync(new PluginProfileStore(profile).StorePath);
        if (receiptState == "missing") File.Delete(receipt);
        if (receiptState == "invalid") await File.WriteAllTextAsync(receipt, "{ invalid JSON");
        await ArtifactVerifier.VerifyAsync(pinned.Artifact, CancellationToken.None);

        using PerformanceDiagnostics.DiagnosticRun trace = PerformanceDiagnostics.BeginRun("marketplace-legacy-receipt", "", "");
        await using (DesktopSessionHost host = new(profile))
        {
            await host.StartAsync();
            Assert.Null(host.StartupError);
            PluginSession plugins = host.Plugins!;
            PluginActivationSnapshot state = Assert.Single((await plugins.ProfileStore.ReadAsync()).Plugins, plugin => plugin.PluginId == TaggerId);
            PluginReleaseSnapshot restored = Assert.IsType<PluginReleaseSnapshot>(state.Pinned);
            Assert.Equal(pinned.Artifact.AssemblyPath, restored.Artifact.AssemblyPath);
            Assert.Equal(pinned.Artifact.MarketplacePackageId, restored.Artifact.MarketplacePackageId);
            if (removeAfterStartup)
            {
                Assert.NotNull(state.Active);
                File.Delete(receipt);
            }
            else
            {
                Assert.Null(state.Active);
                Assert.Contains("no matching installation receipt", state.Problem, StringComparison.Ordinal);
            }

            foreach (Func<Task> start in new Func<Task>[]
            {
                () => plugins.GetWorkerAsync(TaggerId, CancellationToken.None),
                () => plugins.DescribeTestAsync(restored.Artifact),
                () => plugins.StartTestWorkerAsync(restored.Artifact, restored.Configuration)
            })
            {
                PluginWorkerException error = await Assert.ThrowsAsync<PluginWorkerException>(start);
                Assert.Equal("source_unavailable", error.Code);
                Assert.Contains("no matching installation receipt", error.Message, StringComparison.Ordinal);
            }
            Assert.Empty(plugins.Runtime.GetSnapshots());
        }
        Assert.DoesNotContain(trace.Snapshot().Events, item => item.Phase == "plugin.worker.spawn" && item.Asset == pinned.ExecutionRevision);
    }

    private static async Task<(string Receipt, PluginReleaseSnapshot Pinned)> CreatePinnedMarketplaceReleaseAsync(string profile)
    {
        ConfigureProfile(profile);
        using FakeHttp http = new();
        await using PluginCompilationService compiler = CreateCompiler(profile);
        await PublishTaggerInCatalogAsync(http, compiler, profile, "1.0.0");
        string receipt;
        await using (DesktopSessionHost host = new(profile))
        {
            await host.StartAsync();
            Assert.Null(host.StartupError);
            MarketplaceSession marketplace = CreateMarketplace(host, http);
            Assert.Equal(MarketplaceInstallResult.PluginRegistered, await InstallCatalogPluginAsync(marketplace, MarketplaceAvailability.Install));
            MarketplaceApprovedPlugin package = Assert.Single(await marketplace.ReadStartupPluginsAsync(CancellationToken.None));
            receipt = Path.Combine(Path.GetDirectoryName(package.ManifestPath)!, ".receipt.json");
        }
        await using (DesktopSessionHost host = new(profile))
        {
            await host.StartAsync();
            Assert.Null(host.StartupError);
            IPluginProfileStore store = host.Plugins!.ProfileStore;
            PluginProfileSnapshot snapshot = await store.ReadAsync();
            Assert.NotNull(Assert.Single(snapshot.Plugins, plugin => plugin.PluginId == TaggerId).Active);
            snapshot = await store.SelectRollbackAsync(TaggerId, snapshot.Revision);
            PluginReleaseSnapshot pinned = Assert.IsType<PluginReleaseSnapshot>(Assert.Single(snapshot.Plugins, plugin => plugin.PluginId == TaggerId).Pinned);
            await ArtifactVerifier.VerifyAsync(pinned.Artifact, CancellationToken.None);
            return (receipt, pinned);
        }
    }

    private static string CopyMarketplaceProfile(string original, string copy, string receipt)
    {
        ConfigureProfile(copy);
        IEnumerable<string> files = Directory.EnumerateFiles(Path.Combine(original, "plugin-state"), "*.json*")
            .Concat(Directory.EnumerateFiles(Path.GetDirectoryName(receipt)!, "*", SearchOption.AllDirectories));
        foreach (string source in files)
        {
            string target = Path.Combine(copy, Path.GetRelativePath(original, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
        return Path.Combine(copy, Path.GetRelativePath(original, receipt));
    }

    private static async Task RemoveMarketplacePackageIdsAsync(string statePath)
    {
        JsonObject envelope = JsonNode.Parse(await File.ReadAllTextAsync(statePath))!.AsObject();
        JsonNode payload = JsonNode.Parse(Convert.FromBase64String(envelope["payload"]!.GetValue<string>()))!;
        Assert.True(RemoveIds(payload) > 0);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        envelope["payload"] = Convert.ToBase64String(bytes);
        envelope["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        await File.WriteAllTextAsync(statePath, envelope.ToJsonString());

        static int RemoveIds(JsonNode? value) => value switch
        {
            JsonObject fields => (fields.Remove("marketplacePackageId") ? 1 : 0) + fields.Sum(field => RemoveIds(field.Value)),
            JsonArray items => items.Sum(RemoveIds),
            _ => 0
        };
    }

    private const string TaggerId = "fixture.marketplace.tagger";
    private static string TestApphost => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "MeowChan.exe" : "MeowChan");

    private static void ConfigureProfile(string profile) =>
        new Config { DownloadPath = Path.Combine(profile, "media"), AutomaticUpdateChecks = false, DownloadsPaused = true }.SaveConfig(profile);

    private static MarketplaceSession CreateMarketplace(DesktopSessionHost host, FakeHttp http)
    {
        PluginSession plugins = host.Plugins!;
        return new(host.ProfileLeaseForTests, plugins.ProfileStore, (IPluginBundleInstaller)plugins.CompilationService,
            plugins.LocalTaggerModels, plugins.DescribeTestAsync, () => new HttpClient(http, disposeHandler: false),
            appVersion: FixtureAppVersion);
    }

    private static PluginCompilationService CreateCompiler(string profile) => new(new PluginCompilerOptions(TestApphost,
        Path.Combine(AppContext.BaseDirectory, "plugin-compiler"), Path.Combine(profile, "plugin-cache"))
    { EntryArgument = ProcessEntry.CompilerSwitch });

    private static async Task PublishTaggerInCatalogAsync(FakeHttp http, PluginCompilationService compiler, string directory, string version)
    {
        string sourcePath = Path.Combine(directory, "MarketplaceTagger.cs");
        await File.WriteAllTextAsync(sourcePath, $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using MeowChan.PluginSdk;

            public sealed class MarketplaceTagger : ITaggerPlugin
            {
                public PluginDescription Describe()
                {
                    bool leaked = Environment.GetEnvironmentVariable("MEOWCHAN_MARKETPLACE_FIXTURE_SECRET") is not null ||
                        Environment.GetEnvironmentVariable("GITHUB_TOKEN") is not null ||
                        Environment.GetEnvironmentVariable("HTTPS_PROXY") is not null;
                    return new("{{TaggerId}}", "Marketplace tagger", "{{version}}", SdkContract.Version,
                        leaked ? "Worker inherited app variables." : "Worker environment is clean.", [], [], new("1", []), [])
                    {
                        Taggers = [new("fixture-tagger", "Fixture tagger", "Test declaration", TaggerContract.Version,
                            TaggerMediaKind.Image, ["image/png"], [], new("1", []))]
                    };
                }

                public Task<TaggerBatchResult> TagAsync(TaggerBatchRequest request, PluginCallContext context,
                    IProgress<TaggerBatchProgress>? progress = null, CancellationToken cancellationToken = default) =>
                    throw new NotSupportedException();
            }
            """);
        PluginBuildResult compiled = await compiler.BuildAsync(sourcePath);
        Assert.True(compiled.Succeeded, string.Join(Environment.NewLine, compiled.Diagnostics.Select(item => item.Message)));
        PluginArtifact artifact = Assert.IsType<PluginArtifact>(compiled.Artifact);
        byte[] assembly = await File.ReadAllBytesAsync(artifact.AssemblyPath);
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new PluginBundleManifest(1, "plugin.dll",
            artifact.AssemblySha256, artifact.SdkFingerprint, artifact.CompilerFingerprint, []));
        JsonObject entry = PluginEntry(TaggerId);
        entry["version"] = version;
        entry["files"] = new JsonArray(
            ArtifactFile("bundle", "plugin.plugin.json", "plugin.plugin.json", manifest.Length, MarketplaceStore.Hash(manifest)),
            ArtifactFile("assembly", "plugin.dll", "plugin.dll", assembly.Length, MarketplaceStore.Hash(assembly)));
        http.Content["index.json"] = Index(entry);
        http.Content["plugin.plugin.json"] = manifest;
        http.Content["plugin.dll"] = assembly;
    }

    private static async Task<MarketplaceInstallResult> InstallCatalogPluginAsync(MarketplaceSession marketplace, MarketplaceAvailability availability)
    {
        MarketplaceItem item = Assert.Single((await marketplace.LoadCatalogAsync(CancellationToken.None)).Items);
        Assert.Equal(availability, item.Availability);
        return await marketplace.InstallAsync(item.Entry, (_, _) => Task.FromResult(true), CancellationToken.None);
    }

    private static void AssertTaggerOnly(PluginDescription? description)
    {
        Assert.NotNull(description);
        Assert.Equal(SdkContract.Version, description.SdkVersion);
        Assert.Equal(PluginDeclarationStatus.Available, description.DeclarationStatus);
        Assert.Empty(description.Sources);
        Assert.Empty(description.Filters);
        Assert.Equal("fixture-tagger", Assert.Single(description.Taggers!).Key);
    }

    [Fact]
    public void CatalogOnlyFetchesOnClickAndDisablesInstallationForAnUnsupportedRid() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Fixture fixture = new();
        JsonObject incompatible = PluginEntry();
        incompatible["rids"] = new JsonArray("win-x64");
        fixture.Http.Content["index.json"] = Index(incompatible);
        MarketplaceWindow window = new(fixture.Session, CancellationToken.None);
        try
        {
            window.Show();
            Button load = Button("MarketplaceLoad");
            Button install = Button("MarketplaceInstall");
            PumpUntil(() => load.IsEnabled);
            Assert.Equal(0, fixture.Http.Requests);
            Assert.False(install.IsEnabled);
            Assert.Contains(window.GetVisualDescendants(), visual => visual is WindowChromeBar);
            load.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            ListBox list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
            PumpUntil(() => list.SelectedItem is MarketplaceItem && load.IsEnabled);
            Assert.Equal(1, fixture.Http.Requests);
            Assert.False(install.IsEnabled);
            Assert.Equal(Texts.T("marketplace.incompatible"), AutomationProperties.GetHelpText(install));
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Katalog laden", AutomationProperties.GetName(load));
            Assert.Equal("Marktplatz", window.Title);
        }
        finally { window.Close(); }

        Button Button(string name) => Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == name);
    });

    [Fact]
    public void MarketplaceSourceLimitDefaultsPersistsAndRejectsLoweringWithoutLosingUrls() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        string distribution = Path.Combine(profile.Path, "distribution");
        Directory.CreateDirectory(distribution);
        string path = Path.Combine(distribution, "marketplace-settings.json");
        File.WriteAllText(path, """
            {"schemaVersion":1,"sources":["https://github.com/user/repo-1"],"indexKiB":1024,"entries":256,"downloadMiB":1024}
            """);
        string urls = string.Join(Environment.NewLine, Enumerable.Range(1, 9).Select(i => $"https://github.com/user/repo-{i}"));
        Window owner = new();
        owner.Show();
        try
        {
            using (Fixture fixture = new(profile.Path))
            {
                var (window, shown) = Open(fixture.Session);
                SettingsNumberInput limit = Field<SettingsNumberInput>(window, "MarketplaceSourceLimit");
                TextBox sources = Field<TextBox>(window, "MarketplaceSources");
                Assert.Equal((1m, (decimal?)8m, 32m), (limit.Minimum, limit.Value, limit.Maximum));
                Assert.Equal("https://github.com/user/repo-1", sources.Text);
                sources.Text = urls;
                limit.Text = "9";
                Assert.Equal(Texts.T("marketplace.sourceHint", 9), AutomationProperties.GetHelpText(sources));
                Save(window);
                PumpUntil(() => shown.IsCompleted);
                shown.GetAwaiter().GetResult();
            }

            string saved = File.ReadAllText(path);
            using (Fixture fixture = new(profile.Path))
            {
                var (window, shown) = Open(fixture.Session);
                SettingsNumberInput limit = Field<SettingsNumberInput>(window, "MarketplaceSourceLimit");
                TextBox sources = Field<TextBox>(window, "MarketplaceSources");
                TextBlock conflict = Field<TextBlock>(window, "MarketplaceSourceLimitError");
                Assert.Equal(9m, limit.Value);
                Assert.Equal(urls, sources.Text);
                limit.Text = "8";
                Assert.True(conflict.IsVisible);
                Assert.Equal(Texts.T("marketplace.sourceLimitConflict", 9, 8), conflict.Text);
                Save(window);
                Assert.True(window.IsVisible);
                Assert.Equal(urls, sources.Text);
                Assert.Equal(saved, File.ReadAllText(path));
                window.Close();
                PumpUntil(() => shown.IsCompleted);
                shown.GetAwaiter().GetResult();
            }
        }
        finally { owner.Close(); }

        (Window Window, Task Shown) Open(MarketplaceSession session)
        {
            Task shown = MarketplaceSettingsWindow.ShowAsync(owner, session, () => true);
            PumpUntil(() => owner.OwnedWindows.Count > 0);
            return (Assert.Single(owner.OwnedWindows), shown);
        }

        static T Field<T>(Window window, string name) where T : Control =>
            Assert.Single(window.GetVisualDescendants().OfType<T>(), control => control.Name == name);

        static void Save(Window window) =>
            Field<Button>(window, "MarketplaceSettingsSave").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    private static void PumpUntil(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(() =>
    {
        Dispatcher.UIThread.RunJobs();
        return condition();
    }, TimeSpan.FromSeconds(10)));

    private static MarketplaceEntry[] Parse(byte[] bytes, MarketplaceSettings? settings = null) =>
        MarketplaceIndex.Parse(bytes, Source, settings ?? MarketplaceSettings.Default);

    private static byte[] Index(params JsonNode?[] entries) =>
        JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["schemaVersion"] = 1, ["entries"] = new JsonArray(entries) });

    private static JsonObject PluginEntry(string id = "fixture.plugin") => Entry("plugin", id, new JsonObject { ["code"] = "MIT" },
        ArtifactFile("bundle", "plugin.plugin.json", "plugin.plugin.json", 6, Sha),
        ArtifactFile("assembly", "plugin.dll", "plugin.dll", AssemblyBytes.Length, MarketplaceStore.Hash(AssemblyBytes)));

    private static JsonObject ModelEntry() => Entry("model-pack", "fixture.model", new JsonObject { ["weights"] = "Apache-2.0" },
        ArtifactFile("model-manifest", "manifest.json", "manifest.json", 32, Sha),
        ArtifactFile("weights", "model.onnx", "https://github.com/vendor/catalog/releases/download/v1/model.onnx", 128, Sha));

    private static JsonObject Entry(string kind, string id, JsonObject licenses, params JsonNode?[] files) => new()
    {
        ["kind"] = kind, ["id"] = id, ["name"] = "Fixture Package", ["publisher"] = "Fixture Publisher", ["official"] = true,
        ["version"] = "1.0.0", ["minAppVersion"] = "1.2.0", ["minSdkVersion"] = "1.1.0", ["rids"] = new JsonArray("any"),
        ["description"] = "A marketplace test package.", ["licenses"] = licenses, ["files"] = new JsonArray(files)
    };

    private static JsonObject ArtifactFile(string role, string path, string url, long bytes, string hash) => new()
    { ["role"] = role, ["path"] = path, ["url"] = url, ["bytes"] = bytes, ["sha256"] = hash };

    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory? _directory;
        private readonly ProfileLease _lease;
        private readonly ForbiddenImporter _installer = new();
        internal readonly FakeHttp Http = new();
        private int _probes;
        internal string Root { get; }
        internal MarketplaceSession Session { get; }
        internal PluginProfileStore Profile { get; }
        internal LocalTaggerModelStore Models { get; }

        internal Fixture(string? root = null)
        {
            if (root is null)
            {
                _directory = new();
                root = _directory.Path;
            }
            Root = root;
            _lease = ProfileLease.Acquire(Root);
            Profile = new(Root);
            Models = new(_lease);
            Session = NewSession();
        }

        internal MarketplaceSession NewSession(IPluginBundleInstaller? installer = null,
            Func<PluginArtifact, CancellationToken, Task<PluginDescription>>? describe = null) =>
            new(_lease, Profile, installer ?? _installer, Models, describe ?? ((_, _) =>
            {
                _probes++;
                throw new InvalidOperationException("Unapproved worker start.");
            }), () => new HttpClient(Http, disposeHandler: false), "linux-x64", appVersion: FixtureAppVersion);

        internal MarketplaceSession NewSessionWithoutAppVersionOverride() =>
            new(_lease, Profile, _installer, Models, (_, _) =>
            {
                _probes++;
                throw new InvalidOperationException("Unapproved worker start.");
            }, () => new HttpClient(Http, disposeHandler: false), "linux-x64");

        internal void AssertUnpublished()
        {
            Assert.Equal(0, _installer.Calls);
            Assert.Equal(0, _probes);
            Assert.False(Directory.Exists(Path.Combine(Root, "plugins")));
            Assert.False(Directory.Exists(Path.Combine(Root, "distribution", "packages")));
        }

        public void Dispose()
        {
            Http.Dispose();
            _lease.Dispose();
            _directory?.Dispose();
        }
    }

    private sealed class FakeHttp : HttpMessageHandler
    {
        internal Dictionary<string, byte[]> Content { get; } = new(StringComparer.Ordinal);
        internal int Requests { get; private set; }
        internal Func<string, CancellationToken, Task>? BeforeResponse { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            Assert.Equal("raw.githubusercontent.com", request.RequestUri!.Host);
            Assert.Equal(HttpMethod.Get, request.Method);
            string name = Path.GetFileName(request.RequestUri.AbsolutePath);
            if (BeforeResponse is { } beforeResponse) await beforeResponse(name, cancellationToken);
            return Content.TryGetValue(name, out byte[]? bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class ForbiddenImporter : IPluginBundleInstaller
    {
        internal int Calls { get; private set; }
        public IPluginBundleImportBatch BeginImportBatch() => throw new NotSupportedException();
        public Task<PluginBuildResult> ImportBundleAsync(string manifestPath, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("Unapproved import: " + manifestPath);
        }
    }
}
