using System;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop;

/// <summary>
/// The reader's view of the app-wide <see cref="MotionPolicy"/> (D1): <see cref="Reduced"/> is the policy's answer, so the jump
/// highlight follows the environment, the "Animations" setting and the operating system like everything else. Kept as a thin shell
/// so the reader and its tests keep one name; <c>MEOWCHAN_REDUCED_MOTION</c> and <c>MEOWCHAN_MOTION=off</c> both still work.
/// </summary>
internal static class ReaderMotion
{
    /// <summary>The nominal length of the jump highlight; what runs is <see cref="HighlightDuration"/> (factor applied, 300 ms at most).</summary>
    internal static readonly TimeSpan Highlight = TimeSpan.FromMilliseconds(400);

    /// <summary>TS-25: the highlight fade as it really runs: nominal length times the motion factor, never above the 300 ms ceiling.</summary>
    internal static TimeSpan HighlightDuration => MotionRuntime.Scaled(Highlight);

    /// <summary>True when the highlight must not fade: policy, factor 0 or the "Content" switch (the highlight then still shows, briefly, without a fade).</summary>
    internal static bool Reduced => MotionPolicy.IsOff || MotionRuntime.IsOff(MotionCategory.Content);

    /// <summary>True when this environment alone asks for reduced motion.</summary>
    internal static bool IsReduced(Func<string, string?> environment) => MotionPolicy.FromEnvironment(environment) == true;
}
