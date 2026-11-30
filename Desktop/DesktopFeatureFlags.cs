using System;
using System.Threading;

namespace MeowChan.Desktop;

internal static class DesktopFeatureFlags
{
    private static readonly AsyncLocal<(bool Marketplace, bool LocalTagger)?> TestOverride = new();

    internal static bool MarketplaceEnabled => TestOverride.Value?.Marketplace ?? Enabled("MEOWCHAN_ENABLE_MARKETPLACE");
    internal static bool LocalTaggerEnabled => TestOverride.Value?.LocalTagger ?? Enabled("MEOWCHAN_ENABLE_LOCAL_TAGGER");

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
