using System;
using MeowChan.Desktop;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;
using Xunit;

namespace MeowChan.DesktopTests;

/// <summary>
/// P-077: a filter binding rechecks its grant before every staged read. The grant
/// resolution is shared for one immutable profile snapshot, and a revoke or change
/// publishes a new snapshot that the very next check resolves again.
/// </summary>
public sealed class FilterGrantRevisionTests
{
    private const string Plugin = "meowchan.filter.animation-format";
    private const string Key = "animation-format";
    private const FilterDataAccess Image = FilterDataAccess.CandidateMetadata | FilterDataAccess.OriginalImage;

    [Fact]
    public void RepeatedChecksOnOneSnapshotResolveOnce()
    {
        FilterGrantCache cache = new();
        PluginProfileSnapshot profile = Profile(Grant("4chan", Image, 1));
        PluginGrantAuthorizationSnapshot first = cache.Resolve(profile, Plugin, Key, "4chan", "g", "global");
        for (int read = 0; read < 1000; read++)
        {
            Assert.Same(first, cache.Resolve(profile, Plugin, Key, "4chan", "g", "global"));
        }

        Assert.True(first.Allows(Image));
        Assert.Equal(1, cache.Resolutions);
    }

    [Fact]
    public void RevokingBetweenReadsIsSeenByTheNextCheck()
    {
        FilterGrantCache cache = new();
        PluginGrantSnapshot granted = Grant("4chan", Image, 1);
        PluginProfileSnapshot before = Profile(granted);
        PluginGrantAuthorizationSnapshot bound = cache.Resolve(before, Plugin, Key, "4chan", "g", "global");
        Assert.Equal(bound.Revision, cache.Resolve(before, Plugin, Key, "4chan", "g", "global").Revision);

        // The session replaces the immutable snapshot on every grant change.
        PluginProfileSnapshot revoked = before with { Grants = new[] { granted with { Access = FilterDataAccess.None, Revision = 2 } } };
        PluginGrantAuthorizationSnapshot afterRevoke = cache.Resolve(revoked, Plugin, Key, "4chan", "g", "global");
        Assert.NotEqual(bound.Revision, afterRevoke.Revision);
        Assert.False(afterRevoke.Allows(Image));

        // A regrant with equal access still has a different revision token.
        PluginProfileSnapshot regranted = before with { Grants = new[] { granted with { Revision = 3 } } };
        PluginGrantAuthorizationSnapshot afterRegrant = cache.Resolve(regranted, Plugin, Key, "4chan", "g", "global");
        Assert.True(afterRegrant.Allows(Image));
        Assert.NotEqual(bound.Revision, afterRegrant.Revision);
        Assert.Equal(3, cache.Resolutions);
    }

    [Fact]
    public void FullCacheKeepsHitsUntilTheNextDistinctKey()
    {
        FilterGrantCache cache = new();
        PluginProfileSnapshot profile = Profile(Grant("4chan", Image, 1));
        PluginGrantAuthorizationSnapshot bound = Fill(cache, profile);
        Assert.Same(bound, cache.Resolve(profile, Plugin, Key, "4chan", "g", "rule-0"));
        Assert.Equal(256, cache.Resolutions);

        Assert.True(cache.Resolve(profile, Plugin, Key, "4chan", "g", "rule-256").Allows(Image));
        Assert.Equal(257, cache.Resolutions);
        var rebound = cache.Resolve(profile, Plugin, Key, "4chan", "g", "rule-0");
        Assert.NotSame(bound, rebound);
        Assert.Equal(bound.Revision, rebound.Revision);
        Assert.Equal(258, cache.Resolutions);
    }

    [Fact]
    public void FullCacheResolvesTheSameKeyAgainOnRevokeAndRegrant()
    {
        FilterGrantCache cache = new();
        var granted = Grant("4chan", Image, 1);
        var before = Profile(granted);
        PluginGrantAuthorizationSnapshot bound = Fill(cache, before);
        var revoked = before with { Grants = new[] { granted with { Access = FilterDataAccess.None, Revision = 2 } } };
        var denied = Fill(cache, revoked);
        Assert.False(denied.Allows(Image));
        Assert.NotEqual(bound.Revision, denied.Revision);
        Assert.Equal(512, cache.Resolutions);

        var regranted = before with { Grants = new[] { granted with { Revision = 3 } } };
        var allowed = cache.Resolve(regranted, Plugin, Key, "4chan", "g", "rule-0");
        Assert.True(allowed.Allows(Image));
        Assert.NotEqual(bound.Revision, allowed.Revision);
        Assert.NotEqual(denied.Revision, allowed.Revision);
        Assert.Equal(513, cache.Resolutions);
    }

    private static PluginGrantAuthorizationSnapshot Fill(FilterGrantCache cache, PluginProfileSnapshot profile)
    {
        var first = cache.Resolve(profile, Plugin, Key, "4chan", "g", "rule-0");
        for (int index = 1; index < 256; index++)
            cache.Resolve(profile, Plugin, Key, "4chan", "g", "rule-" + index);
        return first;
    }

    [Fact]
    public void AnUnrelatedGrantChangeKeepsTheBindingRevision()
    {
        FilterGrantCache cache = new();
        PluginGrantSnapshot granted = Grant("4chan", Image, 1);
        PluginProfileSnapshot before = Profile(granted);
        string revision = cache.Resolve(before, Plugin, Key, "4chan", "g", "global").Revision;
        PluginProfileSnapshot other = Profile(granted, Grant("lainchan", Image, 5));
        Assert.Equal(revision, cache.Resolve(other, Plugin, Key, "4chan", "g", "global").Revision);
        Assert.Equal(2, cache.Resolutions);
    }

    [Fact]
    public void ScopesAreResolvedAndCachedSeparately()
    {
        FilterGrantCache cache = new();
        PluginProfileSnapshot profile = Profile(Grant("4chan", Image, 1, board: "g"));
        Assert.True(cache.Resolve(profile, Plugin, Key, "4chan", "g", "global").Allows(Image));
        Assert.False(cache.Resolve(profile, Plugin, Key, "4chan", "v", "global").Allows(Image));
        Assert.False(cache.Resolve(profile, Plugin, Key, "lainchan", "g", "global").Allows(Image));
        Assert.False(cache.Resolve(profile, Plugin, "other-filter", "4chan", "g", "global").Allows(Image));
        Assert.True(cache.Resolve(profile, Plugin, Key, "4chan", "g", "global").Allows(Image));
        Assert.Equal(4, cache.Resolutions);
    }

    private static PluginGrantSnapshot Grant(string source, FilterDataAccess access, long revision, string? board = null) =>
        new(Plugin, Key, new PluginGrantScope(source, board), access, revision);

    private static PluginProfileSnapshot Profile(params PluginGrantSnapshot[] grants) =>
        new(1, Array.Empty<PluginActivationSnapshot>(), grants);
}
