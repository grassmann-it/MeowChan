using System;
using System.Threading.Tasks;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// TS-40: what the owner of the studio gives it for the non-colour values: what is saved, what can be saved today, how a draft is put on the
/// live window (and the saved values back on rollback) and how a draft is committed. Without a host the studio is the plain colour dialog.
/// </summary>
internal sealed record ThemeStudioHost(ThemeStudioDimensions Saved, ThemeStudioCapabilities Capabilities,
    Action<ThemeStudioDimensions> ApplyLive, Func<ThemeStudioDimensions, Task> Commit);
