using System.Collections;
using System.Diagnostics;
using System.Reflection;
using MeowChan.Desktop;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

public sealed class SourcePolicyProjectionReuseTests(ITestOutputHelper output)
{
    [Fact]
    public async Task WarmAuthorityCaptureReusesClassificationsForAllThirtySources()
    {
        await using ProjectionFixture fixture = new();
        CountingInformation information = new();
        PluginDescription description = Describe("fixture.sources", information, 30);
        fixture.Install(description, "build-1");

        IReadOnlyList<PluginSourcePolicyAuthority> warm = fixture.Session.GetSourceMediaIntegrityAuthorities();
        Assert.Equal(30, warm.Count);
        Assert.Equal(30, information.Serializations);

        // The previous capture used the uncached classifier once per adapter under the session lock.
        Assert.Equal(warm.ToArray(), fixture.CaptureUncached().ToArray());
        var before = Measure(fixture.CaptureUncached, information);
        var after = Measure(fixture.Session.GetSourceMediaIntegrityAuthorities, information);
        Assert.Equal(3000, before.Serializations);
        Assert.Equal(0, after.Serializations);
        Assert.True(after.Bytes < before.Bytes);
        output.WriteLine($"100 captures, 30 sources: before {before.Microseconds:F2} µs/capture, {before.Bytes:N0} B/capture, {before.Serializations} fingerprints; "
            + $"after {after.Microseconds:F2} µs/capture, {after.Bytes:N0} B/capture, {after.Serializations} fingerprints.");
        var display = SourceWordingEvidence.DisplayClassifications(description, "build-1");
        foreach (PluginSourcePolicyAuthority authority in fixture.Session.GetSourceMediaIntegrityAuthorities())
            Assert.Same(Assert.Single(display, item => item.SourceId == authority.SourceId), authority.Classification);

        fixture.Activate(description, "build-2");
        int serializations = information.Serializations;
        var revised = fixture.Session.GetSourceMediaIntegrityAuthorities();
        Assert.Equal(serializations + 30, information.Serializations);
        Assert.Equal(warm.ToArray(), revised.ToArray());
        Assert.NotSame(warm[0].Classification, revised[0].Classification);
        Assert.Same(revised[0].Classification, fixture.Session.GetSourceMediaIntegrityAuthorities()[0].Classification);
        Assert.Equal(serializations + 30, information.Serializations);
    }

    [Fact]
    public async Task EqualSourceDescriptionFromAnotherActivationDoesNotInheritClassification()
    {
        await using ProjectionFixture fixture = new();
        PluginDescription description = Describe("fixture.sources", new CountingInformation(), 1);
        fixture.Install(description, "build-1");
        Assert.NotNull(fixture.Session.GetSourceMediaIntegrityAuthorities()[0].Classification);

        fixture.Activate(description with { Sources = [description.Sources[0] with { }] }, "build-2");

        var authority = Assert.Single(fixture.Session.GetSourceMediaIntegrityAuthorities());
        Assert.Null(authority.Classification);
    }

    [Fact]
    public async Task BuildReplacementSiteSwitchRevocationAndMissingActiveReleaseKeepLiveAuthority()
    {
        await using ProjectionFixture fixture = new();
        CountingInformation information = new();
        PluginDescription description = Describe(ChanSourceFamilies.Vichan, information, 2);
        fixture.Install(description, "build-1");
        string sourceId = description.Sources[0].SourceId;
        Assert.True(fixture.Session.SetChanSiteEnabled(sourceId, true));
        var original = fixture.Session.GetSourceMediaIntegrityAuthorities()[0];
        Assert.True(original.IsActive);
        Assert.Equal(SourceWordingMaturity.Experimental, original.Classification!.Maturity);

        var policy = Assert.IsType<SourceMediaIntegrityPolicyService>(fixture.Session.Sources[0].MediaIntegrityPolicy);
        await policy.SetPermissionAsync(true, policy.GetSnapshot().Revision, _ => { });
        Assert.True(policy.GetSnapshot().AllowProviderSizeMd5Mismatch);
        Assert.True(fixture.Session.SetChanSiteEnabled(sourceId, false));
        var disabled = fixture.Session.GetSourceMediaIntegrityAuthorities()[0];
        Assert.Equal(fixture.CaptureUncached()[0], disabled);
        Assert.False(disabled.IsActive);
        Assert.Same(original.Classification, disabled.Classification);
        Assert.True(policy.GetView().IsGranted);
        Assert.False(policy.GetSnapshot().AllowProviderSizeMd5Mismatch);

        Assert.True(fixture.Session.SetChanSiteEnabled(sourceId, true));
        await policy.SetPermissionAsync(false, policy.GetSnapshot().Revision, _ => { });
        var revoked = fixture.Session.GetSourceMediaIntegrityAuthorities()[0];
        Assert.Equal(original, revoked);
        Assert.False(policy.GetView().IsGranted);
        Assert.False(policy.GetSnapshot().AllowProviderSizeMd5Mismatch);

        PluginDescription replacement = description with
        {
            Sources = [description.Sources[0] with { Name = "Replacement", Maturity = SourceMaturity.Unspecified }, description.Sources[1]]
        };
        fixture.Activate(replacement, "build-2");
        Assert.Null(fixture.Session.GetSourceMediaIntegrityAuthorities()[0].Classification);
        fixture.Install(replacement, "build-2");
        var current = fixture.Session.GetSourceMediaIntegrityAuthorities()[0];
        Assert.Equal(fixture.CaptureUncached()[0], current);
        Assert.Equal(sourceId, current.SourceId);
        Assert.True(current.IsActive);
        Assert.Equal("Replacement", current.Classification!.SourceName);
        Assert.Equal(SourceWordingMaturity.Unclassified, current.Classification.Maturity);
        Assert.False(policy.GetSnapshot().AllowProviderSizeMd5Mismatch);

        PluginActivationSnapshot active = fixture.Activations[description.PluginId];
        fixture.Activations[description.PluginId] = active with { Active = null, LastGood = active.Active };
        Assert.All(fixture.Session.GetSourceMediaIntegrityAuthorities(), authority =>
        {
            Assert.False(authority.IsActive);
            Assert.Null(authority.Classification);
        });
        fixture.Activations.Clear();
        Assert.All(fixture.Session.GetSourceMediaIntegrityAuthorities(), authority => Assert.Null(authority.Classification));
    }

    private static (double Microseconds, long Bytes, int Serializations) Measure(
        Func<IReadOnlyList<PluginSourcePolicyAuthority>> capture, CountingInformation information)
    {
        const int captures = 100;
        int serializations = information.Serializations;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < captures; i++) _ = capture();
        return (Stopwatch.GetElapsedTime(started).TotalMicroseconds / captures,
            (GC.GetAllocatedBytesForCurrentThread() - bytes) / captures, information.Serializations - serializations);
    }

    private static PluginDescription Describe(string pluginId, CountingInformation information, int count) =>
        new(pluginId, "Fixture sources", "1.0.0", SdkContract.Version, "Authority capture fixture.",
            Enumerable.Range(0, count).Select(i =>
            {
                string host = $"source{i}.example";
                return new SourceDescription($"source{i}", $"Source {i}", new($"https://{host}/"),
                    SourceCapabilities.ThreadRead,
                    [new(SourceResourceKind.Thread, host, "/{board}/thread/{thread}", IsCanonical: true)],
                    [new(host, HttpHostPurpose.Metadata)], new("1", []))
                { Maturity = i % 2 == 0 ? SourceMaturity.Experimental : SourceMaturity.Unspecified };
            }).ToArray(), [], new("1", []), information);

    // The fingerprint serializes Information once. No authority lookup reads that collection.
    private sealed class CountingInformation : IReadOnlyList<InformationEntry>
    {
        private readonly InformationEntry[] _items = [new("fixture", "Fixture", InformationKind.Text, "projection")];
        public int Serializations { get; set; }
        public int Count => _items.Length;
        public InformationEntry this[int index] => _items[index];
        public IEnumerator<InformationEntry> GetEnumerator()
        {
            Serializations++;
            return ((IEnumerable<InformationEntry>)_items).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Supply the already-validated activation and adapters that startup would publish.
    // Capture and switch operations still go through the running session.
    private sealed class ProjectionFixture : IAsyncDisposable
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly TempDirectory _profile = new();
        private readonly ProfileLease _lease;
        private readonly DownloadQueue _queue = new(1, 1024);
        private readonly HttpClient _media = new();
        private readonly Dictionary<PluginSourceImageBoard, string> _owners;
        private readonly Dictionary<string, SourceMediaIntegrityPolicyService> _policies = new(StringComparer.Ordinal);
        private readonly object _state;
        private readonly Func<PluginSourceImageBoard, bool> _isSourceActive;
        public PluginSession Session { get; }
        public Dictionary<string, PluginActivationSnapshot> Activations { get; }

        public ProjectionFixture()
        {
            _lease = ProfileLease.Acquire(_profile.Path);
            Session = new(_profile.Path, _lease, new Config(), _queue, Serilog.Core.Logger.None,
                transportFactory: () => new HttpClient());
            _state = (object)typeof(PluginSession).GetField("_state", Fields)!.GetValue(Session)!;
            _owners = (Dictionary<PluginSourceImageBoard, string>)typeof(PluginSession).GetField("_sourceOwners", Fields)!.GetValue(Session)!;
            Activations = (Dictionary<string, PluginActivationSnapshot>)typeof(PluginSession).GetField("_active", Fields)!.GetValue(Session)!;
            _isSourceActive = typeof(PluginSession).GetMethod("IsSourceMediaIntegrityActive", Fields)!
                .CreateDelegate<Func<PluginSourceImageBoard, bool>>(Session);
        }

        public void Activate(PluginDescription description, string executionRevision)
        {
            PluginArtifact artifact = new("compilation", executionRevision, "fixture.dll", "assembly", "sdk", "compiler", []);
            PluginReleaseSnapshot release = new("candidate", artifact, description,
                new("config", new("1", []), new Dictionary<string, SettingsSnapshot>()));
            Activations[description.PluginId] = new(description.PluginId, true, 1, release.CandidateId,
                release, null, null, null, [], null);
        }

        public void Install(PluginDescription description, string executionRevision)
        {
            Activate(description, executionRevision);
            foreach (PluginSourceImageBoard previous in Session.Sources) previous.Dispose();
            _owners.Clear();
            PluginSourceImageBoard[] sources = description.Sources.Select(source =>
            {
                if (!_policies.TryGetValue(source.SourceId, out var policy))
                    _policies.Add(source.SourceId, policy = new(_profile.Path, description.PluginId, source.SourceId));
                PluginSourceImageBoard adapter = new(description, source.SourceId,
                    _ => throw new InvalidOperationException("Authority capture must not start a worker."), _media)
                { MediaIntegrityPolicy = policy };
                _owners.Add(adapter, description.PluginId);
                return adapter;
            }).ToArray();
            typeof(PluginSession).GetProperty(nameof(PluginSession.Sources), Fields)!.SetValue(Session, sources);
            typeof(PluginSession).GetField("_liveInventoryReady", Fields)!.SetValue(Session, true);
            ((CountingInformation)description.Information).Serializations = 0;
        }

        public IReadOnlyList<PluginSourcePolicyAuthority> CaptureUncached()
        {
            lock (_state)
                return Array.AsReadOnly(Session.Sources.Select(source =>
                {
                    string owner = _owners[source];
                    PluginReleaseSnapshot? active = Activations.TryGetValue(owner, out var activation) ? activation.Active : null;
                    SourceWordingClassification? classification = active is { } release &&
                        release.Description.Sources.Any(description => ReferenceEquals(description, source.Description))
                        ? SourceWordingEvidence.Classify(release.Description, source.Description, release.ExecutionRevision)
                        : null;
                    return new PluginSourcePolicyAuthority(owner, source.Name, source.Description.Maturity,
                        _isSourceActive(source), classification);
                }).ToArray());
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            await _queue.DisposeAsync();
            _media.Dispose();
            _lease.Dispose();
            _profile.Dispose();
        }
    }
}
