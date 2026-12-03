using MeowChan.Booru;
using MeowChan.Desktop.Booru;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private BooruSearchMemoryStore? _booruSearchMemory;
    internal BooruSearchMemoryStore GetBooruSearchMemoryStore() => _booruSearchMemory ??= new(_profileLease);
    internal BooruSearchTabStore CreateBooruSearchTabStore() => new(_profileLease, _logger);
}
