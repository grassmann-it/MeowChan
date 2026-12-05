using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;
using MeowChan.Plugins.Examples.VichanFamily;

namespace MeowChan.DesktopTests;

public sealed class VichanFamilyExpansionTests
{
    private const string Family = ChanSourceFamilies.Vichan;
    private const string Manifest = "MeowChan.Plugin.VichanFamily.plugin.json";
    private const string Added = "dobrochan";
    private static readonly string[] ReleasedSites = ["lainchan", "leftypol", "sushichan", "uboachan", "wizchan"];

    [Theory]
    [InlineData("1.1.0", false)]
    [InlineData("1.1.0", true)]
    [InlineData("1.2.0", false)]
    [InlineData("1.2.0", true)]
    public async Task ActiveVichanFamilyCanReviewTheSamePathUpgradeWithoutEnablingDobrochan(
        string predecessorSdk, bool startupAcceptance)
    {
        await WithSessionAsync(async (session, install) =>
        {
            var store = session.ProfileStore;
            var switches = session.SiteSwitches;
            Assert.True(switches.EnableBundledDefaultsForNewProfile());
            foreach (string id in ReleasedSites)
                Assert.True(switches.SetEnabled(Family, id, id != "wizchan"));
            Assert.True(switches.SetEnabled(Family, Added, true)); // An unscoped preference is not repair consent.
            string profile = Path.GetDirectoryName(install)!;
            string switchPath = Path.Combine(profile, ChanSiteSwitches.FileName);
            byte[] switchFile = File.ReadAllBytes(switchPath);
            string[] oldRestrictions = ["lainchan"];
            PluginDescription target = new VichanFamilyPlugin().Describe();
            var old = await StageAsync(install, Predecessor(predecessorSdk));
            var prior = await store.ApplyBundledStartupAsync([old.Observation], [old.Proof], oldRestrictions, 0);
            prior = await store.SelectCandidateAsync(Family, old.Observation.CandidateId, prior.Revision);
            Assert.Equal(old.Proof.ExecutionRevision, Assert.Single(prior.Plugins).Pending?.ExecutionRevision);
            // Start the selected predecessor before replacing its manifest at the same path.
            prior = await store.ApplyBundledStartupAsync([old.Observation], [old.Proof], oldRestrictions, prior.Revision);
            var previous = Assert.Single(prior.Plugins);
            Assert.True(previous.Enabled);
            Assert.Null(previous.Pinned);
            Assert.Null(previous.Pending);
            var activePredecessor = Assert.IsType<PluginReleaseSnapshot>(previous.Active);
            Assert.Equal(old.Proof.ExecutionRevision, activePredecessor.ExecutionRevision);
            Assert.Equal(ReleasedSites, activePredecessor.Description.Sources.Select(s => s.SourceId));
            Assert.Equal(Family, prior.SelectedSourceOwners["lainchan"]);
            AssertRetainedSiteStates(previous);

            var next = await StageAsync(install, target);
            Assert.Equal(old.Observation.CandidateId, next.Observation.CandidateId);
            Assert.Equal(old.Proof.CandidatePath, next.Proof.CandidatePath);
            Assert.NotEqual(old.Proof.ExecutionRevision, next.Proof.ExecutionRevision);
            var blocked = await store.ApplyBundledStartupAsync([next.Observation], [next.Proof], oldRestrictions, prior.Revision);
            Assert.Null(Assert.Single(blocked.Plugins).Active);
            var row = Assert.Single((await store.PreviewBundledRepairsAsync()).Rows);
            Assert.True(PluginsPage.TryReadBundledChangeReview(row, out var review));
            Assert.Equal(Added, review.AddedSourceId);
            Assert.Equal(predecessorSdk, review.PreviousDescription.SdkVersion);
            Assert.Equal("1.2.0", review.NewDescription.SdkVersion);
            Assert.Equal(oldRestrictions, review.Permissions.SourceIds);
            Assert.Empty(review.Permissions.FilterGrants);
            Assert.False(row.CanConfirm);
            Assert.False(row.CanReauthorize);

            // Persisted evidence does not substitute for the verified candidate on this start.
            var unverified = await session.AutoAcceptBundledPluginsAsync([next.Observation], [], blocked, default);
            Assert.Equal(blocked.Revision, unverified.Revision);
            Assert.Null(Assert.Single((await store.ReadAsync()).Plugins).Pending);

            PluginProfileSnapshot repaired;
            if (startupAcceptance)
            {
                repaired = await session.AutoAcceptBundledPluginsAsync([next.Observation], [next.Proof], blocked, default);
            }
            else
            {
                var configuration = new BundledPluginChangeDraft(review).Configuration(out var errors);
                Assert.Empty(errors);
                await Assert.ThrowsAsync<InvalidOperationException>(() => store.ConfirmBundledChangeAsync(
                    row, configuration, true, false, blocked.Revision));
                var pending = await store.ConfirmBundledChangeAsync(row, configuration, true, true, blocked.Revision);
                Assert.Null(Assert.Single(pending.Plugins).Active);
                Assert.Equal(next.Proof.ExecutionRevision, Assert.Single(pending.Plugins).Pending?.ExecutionRevision);
                repaired = await store.ApplyBundledStartupAsync([next.Observation], [next.Proof], oldRestrictions, pending.Revision);
            }

            AssertRepaired(repaired);
            var restarted = await store.ApplyBundledStartupAsync([next.Observation], [next.Proof], oldRestrictions, repaired.Revision);
            AssertRepaired(restarted);
            Assert.Empty((await store.PreviewBundledRepairsAsync()).Rows);
            Assert.Equal(switchFile, File.ReadAllBytes(switchPath));
            Assert.Equal(oldRestrictions, ChanFamilyUpgradeTests.ReadRestrictedSourceIds(profile));

            var active = Assert.Single(restarted.Plugins);
            Assert.True(switches.SetEnabled(Family, Added, true, requiresOptIn: true));
            Assert.Equal(PluginSourceUnavailableReason.None, session.AdapterState(active, true, Added, out _));
            Assert.True(new ChanSiteSwitches(profile).IsEnabled(Family, Added, requiresOptIn: true));

            void AssertRepaired(PluginProfileSnapshot snapshot)
            {
                var plugin = Assert.Single(snapshot.Plugins);
                Assert.Equal(next.Proof.ExecutionRevision, plugin.Active?.ExecutionRevision);
                Assert.Equal(old.Proof.ExecutionRevision, plugin.LastGood?.ExecutionRevision);
                Assert.Equal(previous.SelectedCandidateId, plugin.SelectedCandidateId);
                Assert.Equal(Added, plugin.BundledSourceOptIn);
                Assert.True(plugin.Enabled);
                Assert.Null(plugin.Pinned);
                Assert.Null(plugin.Problem);
                Assert.Equal(SdkJson.Serialize(prior.SelectedSourceOwners), SdkJson.Serialize(snapshot.SelectedSourceOwners));
                Assert.DoesNotContain(Added, snapshot.SelectedSourceOwners.Keys);
                Assert.Empty(snapshot.Grants);
                AssertRetainedSiteStates(plugin);
                Assert.Equal(PluginSourceUnavailableReason.SiteDisabled, session.AdapterState(plugin, true, Added, out _));
            }

            void AssertRetainedSiteStates(PluginActivationSnapshot plugin)
            {
                foreach (string id in ReleasedSites)
                {
                    var expected = id == "wizchan" ? PluginSourceUnavailableReason.SiteDisabled : PluginSourceUnavailableReason.None;
                    Assert.Equal(expected, session.AdapterState(plugin, plugin.Enabled, id, out _));
                }
            }
        }, retainRight: true);
    }

    [Theory]
    [InlineData("added-route")]
    [InlineData("retained-origin")]
    [InlineData("retained-capability")]
    [InlineData("retained-host-purpose")]
    [InlineData("retained-other-archive-route")]
    [InlineData("prior-right")]
    [InlineData("foreign-slot")]
    [InlineData("older-sdk")]
    public async Task VichanExpansionDoesNotReviewUnexpectedDeclarationsOrPriorDobrochanRights(string variant)
    {
        await WithSessionAsync(async (session, install) =>
        {
            var store = session.ProfileStore;
            PluginDescription target = new VichanFamilyPlugin().Describe();
            string manifest = variant == "foreign-slot" ? "Foreign.plugin.json" : Manifest;
            string predecessorSdk = variant == "older-sdk" ? "1.0.0" : "1.2.0";
            var old = await StageAsync(install, Predecessor(predecessorSdk), manifest);
            var prior = await store.ApplyBundledStartupAsync([old.Observation], [old.Proof], [], 0);
            Assert.NotNull(Assert.Single(prior.Plugins).Active);
            target = target with
            {
                Sources = target.Sources.Select(source => (variant, source.SourceId) switch
                {
                    ("added-route", Added) => source with
                    {
                        Routes = source.Routes.Select(route => route.Kind == SourceResourceKind.Thread
                            ? route with { NormalizeDecimalThreadId = false } : route).ToArray()
                    },
                    ("retained-other-archive-route", "wizchan") => source with
                    {
                        Routes = source.Routes.Select(route => route.PathTemplate == "/{board}/archive/res/{thread}.html"
                            ? route with { PathTemplate = "/{board}/backup/res/{thread}.html" } : route).ToArray()
                    },
                    ("retained-origin", "lainchan") => source with { BaseUri = new Uri("https://lainchan.org/other/") },
                    ("retained-capability", "lainchan") => source with { Capabilities = source.Capabilities | SourceCapabilities.Previews },
                    ("retained-host-purpose", "lainchan") => source with
                    {
                        HttpHosts = source.HttpHosts.Select(host => host with
                            { Purpose = host.Purpose | HttpHostPurpose.PreviewMedia }).ToArray()
                    },
                    _ => source
                }).ToArray()
            };
            Assert.Empty(SdkValidation.ValidateDescription(target));
            var next = await StageAsync(install, target, manifest);
            var blocked = await store.ApplyBundledStartupAsync([next.Observation], [next.Proof],
                variant == "prior-right" ? [Added] : [], prior.Revision);
            var row = Assert.Single((await store.PreviewBundledRepairsAsync()).Rows);
            Assert.False(row.CanReviewChanges);
            var accepted = await session.AutoAcceptBundledPluginsAsync([next.Observation], [next.Proof], blocked, default);
            Assert.Equal(blocked.Revision, accepted.Revision);
            var plugin = Assert.Single(accepted.Plugins);
            Assert.Null(plugin.Active);
            Assert.Null(plugin.Pending);
            Assert.Null(plugin.BundledSourceOptIn);
            Assert.Equal(old.Proof.ExecutionRevision, plugin.LastGood?.ExecutionRevision);
        });
    }

    // Frozen declaration from INT-D (f6d415af9). The 1.1.3 source declares the same five sites with SDK 1.1.0.
    private static PluginDescription Predecessor(string sdkVersion)
    {
        (string Id, string Name, string Host)[] sites =
        [
            ("lainchan", "Lainchan", "lainchan.org"),
            ("leftypol", "Leftypol", "leftypol.org"),
            ("sushichan", "SushiChan", "sushigirl.cafe"),
            ("uboachan", "Uboachan", "uboachan.net"),
            ("wizchan", "Wizchan", "wizchan.org")
        ];
        SettingsSchema schema = new("1", []);
        SourceDescription[] sources = sites.Select(site =>
        {
            bool lainchan = site.Id == "lainchan";
            List<UrlRoute> routes = [new(SourceResourceKind.Board, site.Host, "/{board}/", IsCanonical: true)];
            if (site.Id == "wizchan")
                routes.Add(new(SourceResourceKind.Board, site.Host, "/{board}/index.html", AllowTrailingSlash: false));
            routes.Add(new(SourceResourceKind.Thread, site.Host, "/{board}/res/{thread}.html", IsCanonical: true, AllowTrailingSlash: false)
            { ThreadIdentifierKind = lainchan ? RouteIdentifierKind.PortableSegment : RouteIdentifierKind.Decimal });
            return new SourceDescription(site.Id, site.Name, new Uri($"https://{site.Host}/"),
                SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia,
                routes, [new(site.Host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)], schema, PostOrderKind.DecimalPostId)
            { Maturity = lainchan ? SourceMaturity.Unspecified : SourceMaturity.Experimental };
        }).ToArray();
        return new(Family, "vichan family", "1.0.0", sdkVersion,
            "Reads threads and board catalogs of vichan-based imageboards, including post text and original-file links.",
            sources, [], schema,
            [
                new("support", "Accepted links", InformationKind.Text,
                    "Accepts board and thread links from " + string.Join(", ", sites.Select(site => site.Host)) + "."),
                new("limitations", "Limitations", InformationKind.Text,
                    "No automatic board list or previews. Catalogs may be incomplete. Archived threads are not detected."),
                .. sites.Select(site => new InformationEntry("site." + site.Id, site.Name, InformationKind.Text,
                    "Accepts board and thread links from " + site.Host + ".", SourceId: site.Id))
            ], Author: "MeowChan contributors", DocumentationUrl: new Uri("https://github.com/vichan-devel/vichan"));
    }

    private static async Task WithSessionAsync(Func<PluginSession, string, Task> test, bool retainRight = false)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using SemaphoreSlim gate = new(1, 1);
        using DesktopPluginFixtures offline = new() { RejectAll = true };
        Config config = new();
        if (retainRight)
            config.SourceMediaIntegrityPermissions[SourceMediaIntegrityPermission.CreateKey(Family, "lainchan")] =
                new(Family, "lainchan", true, 1);
        await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: offline.Client, sourcePermissionCommitGate: gate);
            await test(session, Path.Combine(profile.Path, "test-install"));
            Assert.Empty(offline.Requests);
        }
        finally { await queue.StopAllAsync(); }
    }

    // Deliver two distinct synthetic byte sequences at the exact same manifest path. The
    // real inventory and hash verification run; the bytes are never loaded as an assembly.
    private static async Task<(PluginCandidateObservation Observation, DeliveredCandidateProvenance Proof)> StageAsync(
        string install, PluginDescription description, string manifest = Manifest)
    {
        Directory.CreateDirectory(install);
        const string assembly = "fixture.dll";
        byte[] bytes = SdkJson.Serialize(description);
        string sha = CompilerWire.Hash(bytes), sdk = new('b', 64), compiler = new('c', 64);
        string compilation = CompilerWire.HashParts("prebuilt-v1", sha, sdk, compiler);
        string execution = CompilerWire.HashParts("artifact-v1", compilation);
        string cache = Directory.CreateDirectory(Path.Combine(install, "cache", execution)).FullName;
        string cachedAssembly = Path.Combine(cache, assembly);
        await File.WriteAllBytesAsync(cachedAssembly, bytes);
        await File.WriteAllBytesAsync(Path.Combine(install, assembly), bytes);
        await File.WriteAllBytesAsync(Path.Combine(install, manifest),
            JsonSerializer.SerializeToUtf8Bytes(new PluginBundleManifest(1, assembly, sha, sdk, compiler, [])));
        var candidate = Assert.Single((await new PluginInstallationInventory().ScanAsync(install)).Candidates,
            item => item.Kind == PluginCandidateKind.PrebuiltManifest);
        PluginArtifact artifact = new(compilation, execution, cachedAssembly, sha, sdk, compiler, [], cache);
        var proof = await PluginInstallationInventory.RecordDeliveredAsync(install, candidate, artifact, description);
        return (new(candidate.CandidateId, Family, artifact, description, CandidatePath: candidate.Path), proof);
    }
}
