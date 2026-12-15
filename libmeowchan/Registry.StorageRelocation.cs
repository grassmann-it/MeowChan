using MeowChan.Persistence;

namespace MeowChan;

public sealed partial class Registry
{
    internal WorkStateStore? StorageRelocationWorkStore => _workStore as WorkStateStore;
}
