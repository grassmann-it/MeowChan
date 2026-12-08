using System;
using System.Threading;

namespace MeowChan.Desktop;

internal static class DesktopFeatureFlags
{
    private static readonly AsyncLocal<(bool Marketplace, bool LocalTagger)?> TestOverride = new();

    // The marketplace ships in 1.4.0. Until then this is a build-time switch: no user setting, no environment opt-in.
    // All marketplace UI and network access stay behind it; the code is kept for 1.4.0.
    private const bool MarketplaceShipped = false;

    internal static bool MarketplaceEnabled => TestOverride.Value?.Marketplace ?? MarketplaceShipped;
    internal static bool LocalTaggerEnabled => TestOverride.Value?.LocalTagger ?? Enabled("MEOWCHAN_ENABLE_LOCAL_TAGGER");
    // Keep the manual archive dialog available for development after the 1.2.0 release.
    internal static bool ArchiveLocalFileCheckEnabled => false;

    private static bool Enabled(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { } value &&
        (value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));

    internal static IDisposable OverrideForTests(bool marketplace, bool localTagger)
    {
        var scope = new TestScope(TestOverride.Value);
        TestOverride.Value = (marketplace, localTagger);
        return scope;
    }

    private sealed class TestScope((bool Marketplace, bool LocalTagger)? previous) : IDisposable
    {
        public void Dispose() => TestOverride.Value = previous;
    }
}
