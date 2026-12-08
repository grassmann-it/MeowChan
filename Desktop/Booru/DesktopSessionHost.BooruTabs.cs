using MeowChan.Booru;
using MeowChan.Desktop.Booru;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal ClosedBooruSearchTab ClosedBooruSearchTab { get; } = new();
    private BooruSearchMemoryStore? _booruSearchMemory;
    internal BooruSearchMemoryStore GetBooruSearchMemoryStore() => _booruSearchMemory ??= new(_profileLease,
        Config.GetEffectiveBooruSearchMemoryLimits);
    internal BooruSearchTabStore CreateBooruSearchTabStore() =>
        Plugins?.CreateBooruSearchTabStore(_profileLease) ?? new(_profileLease, _logger);
}
