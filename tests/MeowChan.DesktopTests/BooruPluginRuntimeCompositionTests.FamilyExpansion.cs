using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MeowChan.DesktopTests;

public sealed partial class BooruPluginRuntimeCompositionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DeliveredFamilyExpansionRepairsOnlyTheBuildAndRequiresSeparateSourceOptIn(
        bool gelbooru, bool acceptBundledPlugins)
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        Directory.CreateDirectory(profile);
        string pluginId = gelbooru ? "meowchan.official.gelbooru02" : PluginId;
        string oldSource = gelbooru ? "safebooruorg" : "danbooru";
        string newSource = gelbooru ? "gelbooru" : "aibooru";
        string manifest = gelbooru ? "MeowChan.Plugin.Gelbooru02.plugin.json" : DanbooruManifest;
        string oldInstall = Path.Combine(folder.Path, "previous-install", "plugins");
        string app = ProcessEntry.PayloadDirectory();
        string targetPath = Path.Combine(app, "plugins", manifest);
        StagePredecessor(gelbooru, oldInstall, manifest, targetPath);
        using DesktopPluginFixtures transport = new() { RejectAll = true };
        Config config = new();
        config.SourceMediaIntegrityPermissions[SourceMediaIntegrityPermission.CreateKey(pluginId, oldSource)] =
            new(pluginId, oldSource, true, 1);
        var switches = new ChanSiteSwitches(profile);
        Assert.True(switches.EnableBundledDefaultsForNewProfile());
        Assert.True(switches.SetBooruEnabled(oldSource, true));
        Assert.True(switches.SetBooruEnabled(newSource, true)); // An unscoped preference is not upgrade consent.
        PluginProfileStore store = new(profile);
        PluginReleaseSnapshot prior = null!;
        PluginCandidateObservation oldObservation = null!;
        DeliveredCandidateProvenance oldProof = null!;
        await UseSessionAsync(false, async session =>
        {
            var old = Assert.Single((await session.Inventory.ScanAsync(oldInstall)).Candidates,
                candidate => candidate.Kind == PluginCandidateKind.PrebuiltManifest);
            var import = await ((IPluginBundleInstaller)session.CompilationService).ImportBundleAsync(old.Path);
            var artifact = Assert.IsType<PluginArtifact>(import.Artifact);
            var description = await session.DescribeTestAsync(artifact).WaitAsync(Deadline);
            Assert.Equal(pluginId, description.PluginId);
            var retained = Assert.Single(description.Sources);
            Assert.Equal(oldSource, retained.SourceId);
            Assert.Null(retained.Account);
            Assert.Equal(gelbooru ? "1.2.0" : "1.1.0", description.SdkVersion);
            oldProof = await PluginInstallationInventory.RecordDeliveredAsync(oldInstall, old, artifact, description);
            oldObservation = new(old.CandidateId, pluginId, artifact, description, CandidatePath: old.Path);
            var state = await store.ApplyBundledStartupAsync(
                [oldObservation], [oldProof], [oldSource], 0);
            state = await store.SelectCandidateAsync(pluginId, old.CandidateId, state.Revision);
            prior = Assert.IsType<PluginReleaseSnapshot>(Family(state).Active);
            Assert.Equal(pluginId, state.SelectedSourceOwners[oldSource]);
        });

        await UseSessionAsync(acceptBundledPlugins, async session =>
        {
            await session.StartAsync(default).WaitAsync(Deadline);
            var state = await store.ReadAsync();
            if (acceptBundledPlugins)
            {
                await AssertActivatedAsync(session);
                return;
            }
            Assert.Null(Family(state).Active);
            Assert.Null(Family(state).Pending);
            Assert.False(File.Exists(store.PreReselectionBackupPath));
            var preview = await session.ProfileStore.PreviewBundledRepairsAsync();
            var row = Assert.Single(preview.Rows, item => item.PluginId == pluginId);
            Assert.False(row.CanConfirm);
            Assert.False(row.CanReauthorize);
            Assert.True(PluginsPage.TryReadBundledChangeReview(row, out var review));
            Assert.Equal(newSource, review.AddedSourceId);
            Assert.Equal(new[] { oldSource }, review.Permissions.SourceIds);
            Assert.Contains(newSource, PluginsPage.CapabilitySummary(review.NewDescription));
            Assert.Contains(review.NewDescription.Sources.Single(source => source.SourceId == newSource).BaseUri.AbsoluteUri,
                PluginsPage.CapabilitySummary(review.NewDescription));
            AssertRejectedDeclarationVariants(review, row.SlotId, newSource);
            var target = Assert.Single(Family(state).Candidates, candidate => candidate.IsPresent);
            var targetObservation = new PluginCandidateObservation(target.CandidateId, pluginId, target.Artifact,
                target.Description, CandidatePath: target.CandidatePath);
            var installed = Assert.Single((await session.Inventory.ScanAsync(Path.GetDirectoryName(targetPath)!)).Candidates,
                candidate => candidate.Path == targetPath);
            var proof = await PluginInstallationInventory.RecordDeliveredAsync(Path.GetDirectoryName(targetPath)!,
                installed, target.Artifact!, target.Description!);
            await AssertBlockedAsync("unproven-old", hasOldProof: false, [proof], [oldSource]);
            await AssertBlockedAsync("unproven-new", hasOldProof: true, [], [oldSource]);
            await AssertBlockedAsync("unexpected-permission", hasOldProof: true, [proof], [oldSource, newSource]);

            var fencedStore = new PluginProfileStore(Path.Combine(folder.Path, "binding-fence"));
            var fenced = await fencedStore.ApplyBundledStartupAsync([oldObservation], [oldProof], [oldSource], 0);
            fenced = await fencedStore.ApplyBundledStartupAsync([targetObservation], [proof], [oldSource], fenced.Revision);
            var fencedRow = Assert.Single((await fencedStore.PreviewBundledRepairsAsync()).Rows);
            Assert.True(PluginsPage.TryReadBundledChangeReview(fencedRow, out var fencedReview));
            var fencedConfig = new BundledPluginChangeDraft(fencedReview).Configuration(out var fencedErrors);
            Assert.Empty(fencedErrors);
            fenced = await fencedStore.ConfirmBundledChangeAsync(fencedRow, fencedConfig, true, true, fenced.Revision);
            fenced = await fencedStore.ApplyBundledStartupAsync([targetObservation], [], [oldSource], fenced.Revision);
            Assert.Null(Family(fenced).Active); // Persisted target evidence does not stand in for live delivery.
            fenced = await fencedStore.ApplyBundledStartupAsync([targetObservation], [proof], [oldSource, newSource], fenced.Revision);
            Assert.Null(Family(fenced).Active); // No source exception can appear between consent and activation.
            Assert.Equal(prior.ExecutionRevision, Family(fenced).LastGood!.ExecutionRevision);

            async Task AssertBlockedAsync(string name, bool hasOldProof, DeliveredCandidateProvenance[] newProofs, string[] restricted)
            {
                var testStore = new PluginProfileStore(Path.Combine(folder.Path, name));
                var original = await testStore.ApplyBundledStartupAsync([oldObservation], hasOldProof ? [oldProof] : [], [], 0);
                var blocked = await testStore.ApplyBundledStartupAsync([targetObservation], newProofs, restricted, original.Revision);
                var choice = Assert.Single((await testStore.PreviewBundledRepairsAsync()).Rows);
                Assert.Null(Family(blocked).Active);
                Assert.Null(Family(blocked).Pending);
                Assert.False(choice.CanConfirm);
                Assert.False(choice.CanReauthorize);
                Assert.False(choice.CanReviewChanges);
                Assert.False(File.Exists(testStore.PreReselectionBackupPath));
            }

            var draft = new BundledPluginChangeDraft(review);
            var settings = draft.Configuration(out var errors);
            Assert.Empty(errors);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ProfileStore.ConfirmBundledChangeAsync(
                row, settings, true, false, preview.ProfileRevision)); // Old size/MD5 exception needs separate consent.
            byte[] before = await File.ReadAllBytesAsync(store.StorePath);
            var approval = new PluginMultiApproval(session.ProfileStore);
            await approval.SubmitAsync([new(PluginApprovalKind.ChangeReview, preview.ProfileRevision,
                Repair: row, ChangeConfiguration: settings, AcknowledgeChanges: true, AuthorizePermissions: true)], () => true);
            Assert.Equal(PluginApprovalState.Saved, Assert.Single(approval.Receipts).State);
            state = await store.ReadAsync();
            Assert.Null(Family(state).Active);
            Assert.Equal(row.NewExecutionRevision, Family(state).Pending!.ExecutionRevision);
            Assert.Equal(before, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
        });

        await UseSessionAsync(false, async session =>
        {
            await session.StartAsync(default).WaitAsync(Deadline);
            var state = await AssertActivatedAsync(session);
            await session.SetSourceSwitchesAsync(pluginId, newSource, enabled: true, pluginEnabled: true, state.Revision);
            Assert.True(session.BooruSources[newSource].IsSourceEnabled);
            await AssertNoAccountGrantAsync(session);
        });
        await UseSessionAsync(false, async session =>
        {
            await session.StartAsync(default).WaitAsync(Deadline);
            Assert.True(session.BooruSources[newSource].IsSourceEnabled);
            await AssertNoAccountGrantAsync(session);
            await store.SelectRollbackAsync(pluginId, (await store.ReadAsync()).Revision);
        });
        await UseSessionAsync(false, async session =>
        {
            await session.StartAsync(default).WaitAsync(Deadline);
            var family = Family(await store.ReadAsync());
            Assert.Equal(prior.ExecutionRevision, family.Active!.ExecutionRevision);
            Assert.Equal(prior.ExecutionRevision, family.Pinned!.ExecutionRevision);
            Assert.False(session.BooruSources.ContainsKey(newSource));
        });
        Assert.Empty(transport.Requests);

        async Task<PluginProfileSnapshot> AssertActivatedAsync(PluginSession session)
        {
            var state = await store.ReadAsync();
            var family = Family(state);
            var active = Assert.IsType<PluginReleaseSnapshot>(family.Active);
            Assert.Equal(ManifestAssemblyHash(targetPath), active.Artifact.AssemblySha256);
            Assert.Equal(prior.CandidateId, family.SelectedCandidateId);
            Assert.Equal(prior.ExecutionRevision, family.LastGood!.ExecutionRevision);
            Assert.Equal("1.2.0", active.Description.SdkVersion);
            Assert.Equal([oldSource, newSource], active.Description.Sources.Select(s => s.SourceId));
            Assert.Equal(SdkJson.Serialize(prior.Configuration.PluginSettings), SdkJson.Serialize(active.Configuration.PluginSettings));
            Assert.Equal(SdkJson.Serialize(prior.Configuration.SourceSettings[oldSource]),
                SdkJson.Serialize(active.Configuration.SourceSettings[oldSource]));
            Assert.Null(family.Pending);
            Assert.Equal(pluginId, state.SelectedSourceOwners[oldSource]);
            Assert.False(state.SelectedSourceOwners.ContainsKey(newSource));
            Assert.DoesNotContain(state.Grants, grant => grant.PluginId == pluginId);
            Assert.True(session.BooruSources[oldSource].IsSourceEnabled);
            Assert.False(session.BooruSources[newSource].IsSourceEnabled);
            Assert.Null(await session.BooruSources[newSource].GetWorkerAsync(default));
            await AssertNoAccountGrantAsync(session);
            return state;
        }

        async Task AssertNoAccountGrantAsync(PluginSession session)
        {
            foreach (var account in session.GetBooruAccounts().Where(account => account.Scope.PluginId == pluginId))
                Assert.Equal(BooruAccountGrant.None, (await account.StatusAsync(default)).Grants);
            Assert.Contains(session.GetBooruAccounts(), account => account.Source.SourceId == newSource);
        }

        PluginActivationSnapshot Family(PluginProfileSnapshot state) =>
            Assert.Single(state.Plugins, item => item.PluginId == pluginId);

        async Task UseSessionAsync(bool accept, Func<PluginSession, Task> action)
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            using SemaphoreSlim permissionGate = new(1, 1);
            DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
            try
            {
                // A real production session, but with no real network or vault.
                await using PluginSession session = new(profile, lease, config, queue, Serilog.Core.Logger.None,
                    transportFactory: transport.Client, sourcePermissionCommitGate: permissionGate, acceptBundledPlugins: accept);
                session.ConfigureBooruAccounts(lease, () => new AccountStore());
                await action(session);
            }
            finally { await queue.StopAllAsync(); }
        }
    }

    private static void AssertRejectedDeclarationVariants(BundledPluginChangeReview review, string? slot, string added)
    {
        var (before, after) = (review.PreviousDescription, review.NewDescription);
        var retained = after.Sources.Single(source => source.SourceId != added);
        var addition = after.Sources.Single(source => source.SourceId == added);
        Assert.Equal(added, BundledBooruFamilyExpansion.AddedSource(slot, before, after));
        Assert.Null(BundledBooruFamilyExpansion.AddedSource(BundledCandidateMigration.Slot("Foreign.plugin.json"), before, after));
        Assert.Null(BundledBooruFamilyExpansion.AddedSource(slot, before, after with { Sources = [addition] }));
        Assert.Null(BundledBooruFamilyExpansion.AddedSource(slot, before, after with
            { Sources = [retained with { BaseUri = new("https://example.invalid/") }, addition] }));
        Assert.Null(BundledBooruFamilyExpansion.AddedSource(slot, before, after with
            { Settings = after.Settings with { Version = "incompatible" } }));
    }

    private static void StagePredecessor(bool gelbooru, string install, string manifestName, string target)
    {
        Directory.CreateDirectory(install);
        if (!gelbooru)
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "MeowChan.sln"))) root = root.Parent;
            string fixture = Path.Combine(root!.FullName, "tests", "MeowChan.PluginRuntime.Tests", "Fixtures",
                "LegacyCompatibility", "1.1.0", "plugins");
            string oldManifest = Path.Combine(fixture, manifestName);
            var old = JsonSerializer.Deserialize<PluginBundleManifest>(File.ReadAllBytes(oldManifest))!;
            var destination = Path.Combine(install, old.AssemblyRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(Path.Combine(fixture, old.AssemblyRelativePath), destination);
            File.Copy(oldManifest, Path.Combine(install, manifestName));
            return;
        }

        // Exact predecessor implementation from 15ddc8465 (parent of d3fab9813).
        // Compile in the test against the same 1.2 SDK, rather than inventing a description from today's DLL.
        using Stream source = typeof(BooruPluginRuntimeCompositionTests).Assembly.GetManifestResourceStream(
            "MeowChan.DesktopTests.Fixtures.Gelbooru02.before-gelbooru.cs.txt")!;
        using MemoryStream bytes = new();
        source.CopyTo(bytes);
        Assert.Equal("0042e82c013572d14164b6c83cb15f670c58990ad07181230ceceb234fcfa714",
            Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray())));
        var targetManifest = JsonSerializer.Deserialize<PluginBundleManifest>(File.ReadAllBytes(target))!;
        string dll = Path.Combine(install, targetManifest.AssemblyRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        var references = Directory.GetFiles(Path.Combine(ProcessEntry.PayloadDirectory(), "plugin-compiler", "references"), "*.dll")
            .Append(typeof(IPlugin).Assembly.Location).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("MeowChan.Plugin.Gelbooru02",
            [CSharpSyntaxTree.ParseText(Encoding.UTF8.GetString(bytes.ToArray()))], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using (var output = File.Create(dll))
        {
            var result = compilation.Emit(output);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        }
        var manifest = targetManifest with { AssemblySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(dll))) };
        File.WriteAllBytes(Path.Combine(install, manifestName), JsonSerializer.SerializeToUtf8Bytes(manifest));
    }
}
