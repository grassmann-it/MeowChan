using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using MeowChan.Secrets;
using MeowChan.Tests.Shared;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MeowChan.DesktopTests;

public sealed partial class BooruPluginRuntimeCompositionTests
{
    [Theory]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, true, false, true, false)]
    [InlineData(true, false, false, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(false, false, true, true, false)]
    [InlineData(false, true, true, true, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, false, true)]
    public async Task DeliveredFamilyExpansionRepairsOnlyTheBuildAndRequiresSeparateSourceOptIn(
        bool gelbooru, bool acceptBundledPlugins, bool retainedDanbooruAccount, bool retainedIntegrityPermission,
        bool damagedReselectionDigest)
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        Directory.CreateDirectory(profile);
        if (damagedReselectionDigest) Configure(profile);
        string pluginId = gelbooru ? "meowchan.official.gelbooru02" : PluginId;
        string oldSource = gelbooru ? "safebooruorg" : "danbooru";
        string newSource = gelbooru ? "gelbooru" : "aibooru";
        string manifest = gelbooru ? "MeowChan.Plugin.Gelbooru02.plugin.json" : DanbooruManifest;
        string oldInstall = Path.Combine(folder.Path, "previous-install", "plugins");
        string app = ProcessEntry.PayloadDirectory();
        string targetPath = Path.Combine(app, "plugins", manifest);
        string targetHash = ManifestAssemblyHash(targetPath);
        StagePredecessor(gelbooru, retainedDanbooruAccount, oldInstall, manifest, targetPath);
        using DesktopPluginFixtures transport = new() { RejectAll = true };
        Config config = new();
        string[] oldRestrictions = retainedIntegrityPermission ? [oldSource] : [];
        if (retainedIntegrityPermission)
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
        AccountStore accountStore = new();
        BooruAccountScope? previousScope = null;
        string? previousReference = null;
        byte[]? previousReferenceBytes = null;
        const BooruAccountGrant priorGrants = BooruAccountGrant.Foreground | BooruAccountGrant.Watcher;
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
            Assert.Equal(gelbooru || retainedDanbooruAccount ? "1.2.0" : "1.1.0", description.SdkVersion);
            oldProof = await PluginInstallationInventory.RecordDeliveredAsync(oldInstall, old, artifact, description);
            oldObservation = new(old.CandidateId, pluginId, artifact, description, CandidatePath: old.Path);
            var state = await store.ApplyBundledStartupAsync(
                [oldObservation], [oldProof], oldRestrictions, 0);
            state = await store.SelectCandidateAsync(pluginId, old.CandidateId, state.Revision);
            // Model a completed predecessor start, not an old selection still pending
            // when the delivery disappears. Pending and Active have different authority.
            state = await store.ApplyBundledStartupAsync([oldObservation], [oldProof], oldRestrictions, state.Revision);
            prior = Assert.IsType<PluginReleaseSnapshot>(Family(state).Active);
            Assert.Null(Family(state).Pending);
            Assert.Equal(pluginId, state.SelectedSourceOwners[oldSource]);
            if (!retainedDanbooruAccount) Assert.Null(retained.Account);
            else
            {
                var descriptor = Assert.IsType<BooruAccountDescriptor>(retained.Account);
                previousScope = Assert.IsType<BooruAccountScope>(PluginSession.CreateBooruAccountScope(pluginId, prior.ExecutionRevision, retained));
                var accounts = session.LocalBooruAccounts!;
                Assert.Equal(BooruAccountState.Saved, (await accounts.SaveAsync(previousScope, descriptor,
                    new Dictionary<string, string> { ["login"] = "fixture-user", ["api-key"] = "fixture-key" })).State);
                Assert.Equal(BooruAccountGrant.Foreground,
                    (await accounts.GrantAsync(previousScope, descriptor, BooruAccountGrant.Foreground)).Grants);
                Assert.Equal(priorGrants, (await accounts.GrantAsync(previousScope, descriptor, BooruAccountGrant.Watcher)).Grants);
                Assert.Equal(BooruAccountState.Ready, (await accounts.GetStatusAsync(previousScope, descriptor)).State);
                previousReference = Path.Combine(profile, BooruSecretReference.FileName + "-" + previousScope.Slot);
                previousReferenceBytes = await File.ReadAllBytesAsync(previousReference);
            }
        });
        // A Release install is not part of the Debug startup inventory. Leave only the
        // retained profile/cache basis, not even the old manifest at its former path.
        File.Delete(Path.Combine(oldInstall, manifest));
        byte[] beforeStartup = await File.ReadAllBytesAsync(store.StorePath);

        if (damagedReselectionDigest)
        {
            // Model a retained backup binding with an intact original envelope and a damaged sidecar.
            string digestPath = store.PreReselectionBackupPath + ".sha256";
            byte[] wrongDigest = Encoding.ASCII.GetBytes(new string('0', 64) + "\n");
            await File.WriteAllBytesAsync(store.PreReselectionBackupPath, beforeStartup);
            await File.WriteAllBytesAsync(digestPath, wrongDigest);
            var envelope = JsonNode.Parse(beforeStartup)!.AsObject();
            var payload = JsonNode.Parse(Convert.FromBase64String(envelope["payload"]!.GetValue<string>()))!.AsObject();
            payload["reselectionBackupSha256"] = Convert.ToHexStringLower(SHA256.HashData(beforeStartup));
            byte[] bound = JsonSerializer.SerializeToUtf8Bytes(payload);
            envelope["payload"] = Convert.ToBase64String(bound);
            envelope["sha256"] = Convert.ToHexString(SHA256.HashData(bound));
            await File.WriteAllBytesAsync(store.StorePath, JsonSerializer.SerializeToUtf8Bytes(envelope));

            using DanbooruStub stub = new();
            DesktopSessionHost host = Create(profile, stub);
            try
            {
                await host.StartAsync().WaitAsync(Deadline);
                Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
                var deferred = Family(await store.ReadAsync());
                Assert.Null(deferred.Active);
                Assert.Equal(prior.CandidateId, deferred.SelectedCandidateId);
                Assert.Equal(prior.ExecutionRevision, deferred.LastGood!.ExecutionRevision);
                Assert.Contains("backup digest differs", deferred.Problem, StringComparison.Ordinal);
                Assert.DoesNotContain(newSource, host.Plugins!.BooruSources.Keys);
                Assert.Equal(beforeStartup, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
                Assert.Equal(wrongDigest, await File.ReadAllBytesAsync(digestPath));
            }
            finally { await StopAsync(host); }
            return;
        }

        await UseSessionAsync(acceptBundledPlugins, async session =>
        {
            await session.StartAsync(default).WaitAsync(Deadline);
            var state = await store.ReadAsync();
            Assert.False(Assert.Single(Family(state).Candidates, candidate => candidate.CandidateId == prior.CandidateId).IsPresent);
            if (acceptBundledPlugins || !retainedIntegrityPermission)
            {
                await AssertActivatedAsync(session);
                if (!retainedIntegrityPermission)
                {
                    Assert.Equal(beforeStartup, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
                    Assert.DoesNotContain((await store.PreviewBundledRepairsAsync()).Rows, row => row.PluginId == pluginId);
                }
                return;
            }
            AssertInactive(state, "before manual review");
            Assert.Null(Family(state).Pending);
            Assert.False(PluginActivationProblems.RequiresRepairReview(Family(state).Problem));
            Assert.False(File.Exists(store.PreReselectionBackupPath));
            var preview = await session.ProfileStore.PreviewBundledRepairsAsync();
            var row = Assert.Single(preview.Rows, item => item.PluginId == pluginId);
            Assert.False(row.CanConfirm);
            Assert.False(row.CanReauthorize);
            Assert.True(PluginsPage.TryReadBundledChangeReview(row, out var review));
            Assert.Equal(newSource, review.AddedSourceId);
            Assert.Equal(new[] { oldSource }, review.Permissions.SourceIds);
            string summary = PluginsPage.CapabilitySummary(review.NewDescription);
            Assert.Contains(newSource, summary);
            Assert.Contains(review.NewDescription.Sources.Single(source => source.SourceId == newSource).BaseUri.AbsoluteUri,
                summary);
            Assert.Contains(gelbooru ? "Search: /index.php?page=dapi&s=post&q=index&json=1" : "Search: /posts.json?tags={TagQuery}", summary);
            Assert.Contains(gelbooru ? "Post: /index.php" : "Post: /posts/{post}.json", summary);
            Assert.Contains(gelbooru ? "Query: API key (api_key → api_key)" : "Basic: Username (login)", summary);
            var offer = Assert.IsType<BundledChangeOffer>(BundledChangeOffer.Find(preview, state.Revision, Family(state)));
            Assert.Null(BundledChangeOffer.Find(preview, state.Revision + 1, Family(state)));
            Assert.Null(BundledChangeOffer.Find(preview, state.Revision, Family(state) with { PluginId = "other" }));
            var toggle = await DesktopSessionHost.ApplySourceToggleCoreAsync(session, pluginId, oldSource, true,
                Serilog.Core.Logger.None, default, state.Revision);
            Assert.False(toggle.Succeeded);
            Assert.True(toggle.NeedsRepairReview);
            Assert.False(toggle.NeedsRestart);
            Assert.Equal(state.Revision, toggle.ProfileRevision);
            Assert.Equal(state.Revision, (await store.ReadAsync()).Revision);
            AssertLocalRepairActions(session, oldSource, offer);
            AssertRejectedDeclarationVariants(review, row.SlotId, newSource);
            var target = Assert.Single(Family(state).Candidates, candidate => candidate.IsPresent);
            Assert.Equal(targetPath, target.CandidatePath);
            Assert.Equal(targetHash, target.Artifact!.AssemblySha256);
            var targetObservation = new PluginCandidateObservation(target.CandidateId, pluginId, target.Artifact,
                target.Description, CandidatePath: target.CandidatePath);
            var installed = Assert.Single((await session.Inventory.ScanAsync(Path.GetDirectoryName(targetPath)!)).Candidates,
                candidate => candidate.Path == targetPath);
            var proof = await PluginInstallationInventory.RecordDeliveredAsync(Path.GetDirectoryName(targetPath)!,
                installed, target.Artifact!, target.Description!);
            var declaration = review.NewDescription;
            var addition = declaration.Sources.Single(source => source.SourceId == newSource);
            var booru = addition.BooruProfile!;
            var search = booru.Endpoints.Single(endpoint => endpoint.Kind == BooruEndpointKind.Search);
            BooruEndpoint changedSearch = gelbooru
                ? search with { Parameters = search.Parameters.Select(p => p.Name == "json" ? p with { FixedValue = "0" } : p).ToArray() }
                : search with { PathTemplate = "/alternate-posts.json" };
            await AssertChangedTargetBlockedAsync("endpoint", addition with { BooruProfile = booru with
                { Endpoints = booru.Endpoints.Select(endpoint => endpoint == search ? changedSearch : endpoint).ToArray() } });
            await AssertChangedTargetBlockedAsync("account", addition with { Account = addition.Account! with
                { Operations = gelbooru
                    // The shipped gelbooru.com descriptor is Search | ReadPost; adding Watcher widens it and must be refused.
                    ? BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher
                    : BooruAccountOperations.Search | BooruAccountOperations.ReadPost } });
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
            AssertInactive(fenced, "startup without current delivery proof");
            fenced = await fencedStore.ApplyBundledStartupAsync([targetObservation], [proof], [oldSource, newSource], fenced.Revision);
            AssertInactive(fenced, "startup with a new source exception after consent");
            Assert.Equal(prior.ExecutionRevision, Family(fenced).LastGood!.ExecutionRevision);

            async Task AssertBlockedAsync(string name, bool hasOldProof, DeliveredCandidateProvenance[] newProofs, string[] restricted)
            {
                var testStore = new PluginProfileStore(Path.Combine(folder.Path, name));
                var original = await testStore.ApplyBundledStartupAsync([oldObservation], hasOldProof ? [oldProof] : [], [], 0);
                var blocked = await testStore.ApplyBundledStartupAsync([targetObservation], newProofs, restricted, original.Revision);
                var blockedPreview = await testStore.PreviewBundledRepairsAsync();
                var choice = Assert.Single(blockedPreview.Rows);
                AssertInactive(blocked, name);
                Assert.Null(Family(blocked).Pending);
                Assert.False(choice.CanConfirm);
                Assert.False(choice.CanReauthorize);
                Assert.False(choice.CanReviewChanges);
                Assert.Null(BundledChangeOffer.Find(blockedPreview, blocked.Revision, Family(blocked)));
                Assert.DoesNotContain((await testStore.PreviewBundledReselectionsAsync()).Rows, item => item.CanConfirm);
                Assert.False(File.Exists(testStore.PreReselectionBackupPath));
            }

            async Task AssertChangedTargetBlockedAsync(string name, SourceDescription changed)
            {
                var changedDescription = declaration with
                { Sources = declaration.Sources.Select(source => source.SourceId == newSource ? changed : source).ToArray() };
                Assert.Empty(SdkValidation.ValidateDescription(changedDescription));
                Assert.Null(BundledFamilyExpansion.AddedSource(row.SlotId, review.PreviousDescription, changedDescription));
                // Feed the real startup acceptance path an otherwise delivery-bound observation
                // (same installed bytes, independent reported description) to isolate the declaration check.
                var observation = targetObservation with { Description = changedDescription };
                var delivery = await PluginInstallationInventory.RecordDeliveredAsync(Path.GetDirectoryName(targetPath)!,
                    installed, target.Artifact!, changedDescription);
                await UseSessionAsync(true, async rejected =>
                {
                    var testStore = rejected.ProfileStore;
                    var original = await testStore.ApplyBundledStartupAsync([oldObservation], [oldProof], [oldSource], 0);
                    var blocked = await testStore.ApplyBundledStartupAsync([observation], [delivery], [oldSource], original.Revision);
                    var rejectedPreview = await testStore.PreviewBundledRepairsAsync();
                    var choice = Assert.Single(rejectedPreview.Rows);
                    Assert.False(choice.CanReviewChanges);
                    Assert.False(PluginsPage.TryReadBundledChangeReview(choice, out _));
                    Assert.False(choice.CanConfirm);
                    Assert.False(choice.CanReauthorize);
                    var candidateConfig = new BundledPluginChangeDraft(review).Configuration(out var configErrors);
                    Assert.Empty(configErrors);
                    await Assert.ThrowsAsync<InvalidOperationException>(() => testStore.ConfirmBundledChangeAsync(
                        choice, candidateConfig, true, true, rejectedPreview.ProfileRevision));
                    var accepted = await rejected.AutoAcceptBundledPluginsAsync([observation], [delivery], blocked, default);
                    Assert.Equal(blocked.Revision, accepted.Revision);
                    var unchanged = await testStore.ReadAsync();
                    Assert.Equal(blocked.Revision, unchanged.Revision);
                    Assert.Null(Family(unchanged).Pending);
                    AssertInactive(unchanged, "automatic acceptance of changed " + name);
                    Assert.False(File.Exists(testStore.PreReselectionBackupPath));
                }, Path.Combine(folder.Path, "changed-" + name));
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
            AssertInactive(state, "after saving manual review, before restart");
            Assert.Equal(row.NewExecutionRevision, Family(state).Pending!.ExecutionRevision);
            Assert.Equal(before, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
            Assert.Null(BundledChangeOffer.Find(await session.ProfileStore.PreviewBundledRepairsAsync(), state.Revision, Family(state)));
            var afterSave = await DesktopSessionHost.ApplySourceToggleCoreAsync(session, pluginId, oldSource, true,
                Serilog.Core.Logger.None, default, state.Revision);
            Assert.True(afterSave.NeedsRestart);
            Assert.False(afterSave.NeedsRepairReview);
            AssertPreviousReferenceUnchanged();
        });

        await UseSessionAsync(false, async session =>
        {
            await session.StartAsync(default).WaitAsync(Deadline);
            var state = await AssertActivatedAsync(session);
            // Verify the repaired family's added site is visible in SourcesPage and toggled through the real site switch,
            // even while SelectedCandidateId remains anchored to the old installation path.
            AssertSourcesPageSiteSwitch(session, pluginId, newSource);
            Assert.True(session.BooruSources[newSource].IsSourceEnabled);
            await AssertAccountBoundaryAsync(session);
        });
        await UseSessionAsync(false, async session =>
        {
            await session.StartAsync(default).WaitAsync(Deadline);
            Assert.True(session.BooruSources[newSource].IsSourceEnabled);
            await AssertAccountBoundaryAsync(session);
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
            Assert.Equal(targetHash, active.Artifact.AssemblySha256);
            Assert.Equal(retainedIntegrityPermission ? prior.CandidateId : active.CandidateId, family.SelectedCandidateId);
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
            await AssertAccountBoundaryAsync(session);
            return state;
        }

        async Task AssertAccountBoundaryAsync(PluginSession session)
        {
            var entries = session.GetBooruAccounts().Where(account => account.Scope.PluginId == pluginId).ToArray();
            var added = Assert.Single(entries, account => account.Source.SourceId == newSource);
            var addedStatus = await added.StatusAsync(default);
            Assert.Equal(BooruAccountState.Anonymous, addedStatus.State);
            Assert.Equal(BooruAccountGrant.None, addedStatus.Grants);
            Assert.False(File.Exists(Path.Combine(profile, BooruSecretReference.FileName + "-" + added.Scope.Slot)));
            if (previousScope is null)
            {
                foreach (var account in entries) Assert.Equal(BooruAccountGrant.None, (await account.StatusAsync(default)).Grants);
                return;
            }

            var retained = Assert.Single(entries, account => account.Source.SourceId == oldSource);
            Assert.NotEqual(previousScope.ExecutionRevision, retained.Scope.ExecutionRevision);
            Assert.Equal(previousScope.Slot, retained.Scope.Slot);
            Assert.NotEqual(previousScope.Slot, added.Scope.Slot);
            var retainedStatus = await retained.StatusAsync(default);
            Assert.Equal(priorGrants, retainedStatus.Grants);
            Assert.Equal(BooruAccountState.ConfirmationRequired, retainedStatus.State);
            var previousStatus = await session.LocalBooruAccounts!.GetStatusAsync(previousScope,
                prior.Description.Sources.Single().Account!);
            Assert.Equal(priorGrants, previousStatus.Grants);
            Assert.Equal(BooruAccountState.Ready, previousStatus.State);
            AssertPreviousReferenceUnchanged();
        }

        void AssertPreviousReferenceUnchanged()
        {
            if (previousReference is not null) Assert.Equal(previousReferenceBytes!, File.ReadAllBytes(previousReference));
        }

        PluginActivationSnapshot Family(PluginProfileSnapshot state) =>
            Assert.Single(state.Plugins, item => item.PluginId == pluginId);

        void AssertInactive(PluginProfileSnapshot state, string phase)
        {
            var active = Family(state).Active;
            Assert.True(active is null, $"{pluginId} ({phase}): unexpectedly active {active?.ExecutionRevision} " +
                $"with SHA-256 {active?.Artifact.AssemblySha256}; predecessor {prior.Artifact.AssemblySha256}, target {targetHash}.");
        }

        async Task UseSessionAsync(bool accept, Func<PluginSession, Task> action, string? sessionProfile = null)
        {
            string directory = sessionProfile ?? profile;
            using ProfileLease lease = ProfileLease.Acquire(directory);
            using SemaphoreSlim permissionGate = new(1, 1);
            await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
            try
            {
                // A real production session, but with no real network or vault.
                await using PluginSession session = new(directory, lease, config, queue, Serilog.Core.Logger.None,
                    transportFactory: transport.Client, sourcePermissionCommitGate: permissionGate, acceptBundledPlugins: accept);
                session.ConfigureBooruAccounts(lease, () => accountStore);
                await action(session);
            }
            finally { await queue.StopAllAsync(); }
        }
    }

    private static void AssertSourcesPageSiteSwitch(PluginSession session, string pluginId, string newSource) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            SourcesPage sources = new()
            {
                IsBooruSourceActive = (owner, id) =>
                    session.BooruSources.TryGetValue(id, out var composition) && composition.PluginId == owner && composition.IsSourceEnabled,
                GetSourceSiteEnabled = (owner, id) =>
                    session.BooruSiteEnabled(owner, id) ?? session.ChanSiteEnabled(owner, id),
                SetSourceSiteEnabled = (id, enabled) =>
                    Task.FromResult(session.SetBooruSiteEnabled(id, enabled) || session.SetChanSiteEnabled(id, enabled))
            };
            PluginsPage plugins = sources.PluginManagement;
            plugins.Attach(new PluginManagementServices(session.ProfileStore, session.CompilationService, session.Inventory,
                session.PluginDirectory, session.DescribeTestAsync, session.StartTestWorkerAsync, PluginProbe.ReadAsync)
            {
                GetSourceSiteEnabled = sources.GetSourceSiteEnabled
            });
            Window window = new() { Width = 1280, Height = 850, Content = sources };
            window.Show();
            try
            {
                await sources.ActivateAsync();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var list = Assert.IsType<PluginSelectionList>(sources.FindControl<PluginSelectionList>("SourceCards"));
                Assert.True(list.FocusId(newSource), $"Expected repaired family source '{newSource}' to appear in Sources list.");
                sources.SelectSource(newSource);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(sources.FindControl<Border>("SourcePluginBlock")!.IsVisible);
                Button toggle = sources.FindControl<Button>("SourcePluginEnabled")!;
                Assert.True(toggle.IsEffectivelyVisible);
                Assert.True(toggle.IsEffectivelyEnabled);
                Assert.Equal(Texts.T("sources.site.enable"), AutomationProperties.GetName(toggle));
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(
                    () => session.BooruSources[newSource].IsSourceEnabled
                        && AutomationProperties.GetName(toggle) == Texts.T("sources.site.disable"),
                    $"site switch enables '{newSource}' for {pluginId}");
            }
            finally
            {
                sources.EndLifetime();
                window.Close();
            }
        });

    private static void AssertLocalRepairActions(PluginSession session, string sourceId, BundledChangeOffer offer) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            SourcesPage sources = new();
            PluginsPage plugins = sources.PluginManagement;
            plugins.Attach(new PluginManagementServices(session.ProfileStore, session.CompilationService, session.Inventory,
                session.PluginDirectory, session.DescribeTestAsync, session.StartTestWorkerAsync, PluginProbe.ReadAsync));
            Window window = new() { Width = 1280, Height = 850, Content = sources };
            window.Show();
            try
            {
                await sources.ActivateAsync();
                sources.SelectSource(sourceId);
                await CheckAsync(sources.FindControl<Button>("SourcePluginReview")!);
                plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
                plugins.Select(offer.Row.OldCandidateId);
                await CheckAsync(plugins.FindControl<Button>("PluginReviewRepair")!);
            }
            finally
            {
                sources.EndLifetime();
                window.Close();
            }

            async Task CheckAsync(Button action)
            {
                window.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(action.IsEffectivelyVisible, action.Name);
                Assert.True(action.IsEffectivelyEnabled, action.Name);
                Assert.Equal(offer, Assert.IsType<BundledChangeOffer>(action.Tag));
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(child => child.IsVisible), action.Name!);
                Window dialog = Assert.Single(window.OwnedWindows, child => child.IsVisible);
                try
                {
                    dialog.UpdateLayout();
                    var controls = dialog.GetVisualDescendants().OfType<Control>().ToArray();
                    Assert.True(PluginsPage.TryReadBundledChangeReview(offer.Row, out var review));
                    var added = review.NewDescription.Sources.Single(source => source.SourceId == review.AddedSourceId);
                    string pickerEntry = $"{added.Name} · {Texts.T("plugins.state.disabled")}";
                    var hint = Assert.Single(controls.OfType<TextBlock>(), control =>
                        control.Text?.Contains(pickerEntry, StringComparison.Ordinal) == true);
                    Assert.Contains(Texts.T("nav.booru"), hint.Text!);
                    Assert.Contains(Texts.T("booru.disabledSource.enable"), hint.Text!);
                    var saves = controls.OfType<Button>().Where(control =>
                        AutomationProperties.GetAutomationId(control)?.StartsWith("BundledChangeReviewSave:", StringComparison.Ordinal) == true);
                    var save = Assert.Single(saves);
                    Assert.Equal("BundledChangeReviewSave:" + offer.Row.PluginId, AutomationProperties.GetAutomationId(save));
                    Assert.False(save.IsEnabled);
                    Checkbox("Changes").IsChecked = true;
                    Assert.False(save.IsEnabled); // Existing size/MD5 exception still needs a distinct acknowledgement.
                    Checkbox("Rights").IsChecked = true;
                    Assert.True(save.IsEnabled);

                    CheckBox Checkbox(string kind) => Assert.Single(controls.OfType<CheckBox>(), control =>
                        AutomationProperties.GetAutomationId(control) == $"BundledChangeReview{kind}:{offer.Row.PluginId}");
                }
                finally { dialog.Close(); }
                await BooruTestSupport.WaitAsync(() => !plugins.IsBusy, "review closed without saving");
            }
        });

    private static void AssertRejectedDeclarationVariants(BundledPluginChangeReview review, string? slot, string added)
    {
        var (before, after) = (review.PreviousDescription, review.NewDescription);
        var retained = after.Sources.Single(source => source.SourceId != added);
        var addition = after.Sources.Single(source => source.SourceId == added);
        Assert.Equal(added, BundledFamilyExpansion.AddedSource(slot, before, after));
        Assert.Null(BundledFamilyExpansion.AddedSource(BundledCandidateMigration.Slot("Foreign.plugin.json"), before, after));
        Assert.Null(BundledFamilyExpansion.AddedSource(slot, before, after with { Sources = [addition] }));
        Assert.Null(BundledFamilyExpansion.AddedSource(slot, before, after with
            { Sources = [retained with { BaseUri = new("https://example.invalid/") }, addition] }));
        Assert.Null(BundledFamilyExpansion.AddedSource(slot, before, after with
            { Settings = after.Settings with { Version = "incompatible" } }));
    }

    private static void StagePredecessor(bool gelbooru, bool retainedDanbooruAccount, string install, string manifestName, string target)
    {
        Directory.CreateDirectory(install);
        if (!gelbooru && !retainedDanbooruAccount)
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

        // Exact predecessor implementations from 15ddc8465 and 27feff8dc (parents
        // of the respective additions), including the older Danbooru account schema.
        // Compile in the test against the same 1.2 SDK, rather than inventing a description from today's DLL.
        string fixtureName = gelbooru ? "Gelbooru02.before-gelbooru.cs.txt" : "Danbooru.before-aibooru.cs.txt";
        string resourceName = "MeowChan.DesktopTests.Fixtures." + fixtureName;
        using Stream? source = typeof(BooruPluginRuntimeCompositionTests).Assembly.GetManifestResourceStream(resourceName);
        Assert.True(source is not null, $"Missing neutral fixture resource: {resourceName}");
        using MemoryStream bytes = new();
        source!.CopyTo(bytes);
        Assert.Equal(gelbooru ? "0042e82c013572d14164b6c83cb15f670c58990ad07181230ceceb234fcfa714"
                : "8ad896913ffd1ec0c88f24b493ee26ec8081b4a0bb6c67ae9b05b6614e5fbf4b",
            Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray())));
        var targetManifest = JsonSerializer.Deserialize<PluginBundleManifest>(File.ReadAllBytes(target))!;
        string dll = Path.Combine(install, targetManifest.AssemblyRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        var references = Directory.GetFiles(Path.Combine(ProcessEntry.PayloadDirectory(), "plugin-compiler", "references"), "*.dll")
            .Append(typeof(IPlugin).Assembly.Location).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(gelbooru ? "MeowChan.Plugin.Gelbooru02" : "MeowChan.Plugin.Danbooru",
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
