using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace MeowChan;

public partial class MainWindow
{
    // These members keep the existing selection and shutdown wiring compatible.
    // Whole threads cannot be restored from media trash, so the former route is inert.
    private Window? _archiveDeletionDialog => null;
    internal bool IsArchiveDeletionRunning => false;

    private Task<bool> ConfirmCloseDuringArchiveDeletionAsync() => Task.FromResult(true);

    private Task DeleteArchivePermanentlyAsync(IReadOnlyList<ResourceId> selection, Control? origin) => Task.CompletedTask;
}
