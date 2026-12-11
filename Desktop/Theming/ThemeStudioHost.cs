using System;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// TS-40: what the owner of the studio gives it for the non-colour values: what is saved, what can be saved today, how a draft is put on the
/// live window (and the saved values back on rollback). Without a host the studio is the plain colour dialog.
/// </summary>
internal sealed record ThemeStudioHost(ThemeStudioDimensions Saved, ThemeStudioCapabilities Capabilities,
    Action<ThemeStudioDimensions> ApplyLive, Config? AssetConfig = null);
