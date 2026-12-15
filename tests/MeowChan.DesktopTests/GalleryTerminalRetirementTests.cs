using System.Reflection;
using System.Runtime.CompilerServices;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class GalleryTerminalRetirementTests
{
    [Theory]
    [InlineData("ApplyOverlayPlacement")]
    [InlineData("LayoutContextPlacement")]
    [InlineData("LayoutContext")]
    [InlineData("CheckNativeOverlayTransparency")]
    public void TerminalViewerRejectsLatePlacementWithoutTouchingItsRetiredVisualTree(string operation)
    {
        // Deliberately no native window or initialized controls: a late callback
        // must return at the terminal admission guard, not mutate/reparent UI.
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        typeof(GalleryViewer).GetField("_terminalRetirement", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewer, true);
        typeof(GalleryViewer).GetMethod(operation, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewer, null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeOverlayCannotBeReopenedOrRestoredDuringTerminalRetirement(bool active)
    {
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        typeof(GalleryViewer).GetField("_terminalRetirement", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewer, true);
        typeof(GalleryViewer).GetMethod("UseNativeVideoOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewer, new object[] { active });
    }

    public static IEnumerable<object[]> RetiredInputCallbacks()
    {
        string[] operations = ["RememberPointer", "RefreshHoverGeometry", "RevealHoveredPanels",
            "OnOverlayPointerMoved", "OnIndicatorExpiry", "OnOverlayPointerMovedOrExited", "OnOverlayPointerPressed",
            "OnOverlayPointerReleased", "OnOverlayPointerCaptureLost", "OnOverlayPointerWheel", "OnOverlayTap",
            "OnViewerInteractionTick"];
        foreach (string operation in operations)
        foreach (string stoppedState in new[] { "_terminalRetirement", "_viewerInteractionStopped" })
            yield return new object[] { operation, stoppedState };
    }

    [Theory]
    [MemberData(nameof(RetiredInputCallbacks))]
    public void RetiredOrDetachedViewerIgnoresLatePointerAndTimerCallbacks(string operation, string stoppedState)
    {
        // No initialized visual tree or event payload: callbacks queued before
        // Stop/detach must return before touching either, not revive indicators,
        // reacquire the old pointer or perform screen-coordinate conversion.
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        typeof(GalleryViewer).GetField(stoppedState, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewer, true);
        MethodInfo method = typeof(GalleryViewer).GetMethod(operation, BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(viewer, new object?[method.GetParameters().Length]);
        Assert.Null(typeof(GalleryViewer).GetField("_lastPointer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewer));
        Assert.Null(typeof(GalleryViewer).GetField("_lastPointerScreen", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewer));
        Assert.Null(typeof(GalleryViewer).GetField("_indicatorExpiryTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewer));
    }

    [Fact]
    public void TerminalStopClosesViewerAndPlayerPlacementBeforeFirstAwait()
    {
        // Source-order contract only: do not instantiate a player/native drawable or
        // invoke UI-thread-only retirement from this otherwise framework-free suite.
        string source = ReadDesktopSource("GalleryViewer.cs");
        int start = source.IndexOf("internal async Task StopAsync()", StringComparison.Ordinal);
        Assert.True(start >= 0, "Viewer StopAsync declaration was not found.");
        string stop = WithoutLineComments(source[start..]);
        var firstAwait = System.Text.RegularExpressions.Regex.Match(stop, @"\bawait\b");
        Assert.True(firstAwait.Success, "StopAsync no longer has the expected asynchronous cleanup boundary.");
        string admission = stop[..firstAwait.Index];

        // The thread-tag write admission reads this flag from the store worker.
        int terminal = admission.IndexOf("Volatile.Write(ref _terminalRetirement, true);", StringComparison.Ordinal);
        int controls = admission.IndexOf("foreach (Control control", StringComparison.Ordinal);
        int placement = admission.IndexOf("GalleryControlTransfer.Cancel(control);", StringComparison.Ordinal);
        int filmstrip = admission.IndexOf("RetireFilmstrip();", StringComparison.Ordinal);
        int player = admission.IndexOf("_video?.RetireTransportPlacement();", StringComparison.Ordinal);
        int interaction = admission.IndexOf("StopViewerInteraction();", StringComparison.Ordinal);
        int unbind = admission.IndexOf("UnbindVideoPlaybackSignals();", StringComparison.Ordinal);
        int cancelLoads = admission.IndexOf("CancelLoads();", StringComparison.Ordinal);
        Assert.True(terminal >= 0 && controls > terminal && placement > controls
            && filmstrip > placement && player > filmstrip && interaction > player,
            "Close viewer admission and retire viewer, filmstrip, and player placements before stopping viewer interaction or awaiting cleanup.");
        Assert.True(unbind > interaction && cancelLoads > unbind,
            "Unbind playback signals and cancel pending loads after stopping viewer interaction and before awaiting cleanup.");
        foreach (string control in new[] { "_overlayFooterSlot", "_chrome", "_infoOverlay", "_contextPanel",
            "_helpPanel", "_favoriteConfirmPanel", "_controlsEdgeIndicator", "_postEdgeIndicator", "_close" })
            Assert.Contains(control, admission[controls..placement]);
        Assert.DoesNotContain("IsDisposed", admission);
    }

    [Fact]
    public void ExplicitTransportRetirementClosesAdmissionWithoutWaitingForPlayerDisposal()
    {
        string source = ReadDesktopSource("GalleryVideoPlayer.cs");
        int start = source.IndexOf("internal void RetireTransportPlacement()", StringComparison.Ordinal);
        Assert.True(start >= 0, "Explicit transport placement retirement was not found.");
        int end = source.IndexOf("private void DetachTransport()", start, StringComparison.Ordinal);
        Assert.True(end > start, "Transport retirement boundary was not found.");
        string retirement = WithoutLineComments(source[start..end]);
        int terminal = retirement.IndexOf("_transportPlacementRetired = true;", StringComparison.Ordinal);
        int cancel = retirement.IndexOf("GalleryControlTransfer.Cancel(_transportPanel);", StringComparison.Ordinal);
        Assert.True(terminal >= 0 && cancel > terminal,
            "Transport admission must close before cancellation can trigger visual-tree callbacks.");
        Assert.DoesNotContain("IsDisposed", retirement);
        Assert.DoesNotContain("await", retirement);
        Assert.DoesNotContain("if (", retirement);
    }

    private static string WithoutLineComments(string source) =>
        System.Text.RegularExpressions.Regex.Replace(source, @"//[^\r\n]*", string.Empty);

    private static string ReadDesktopSource(string name, [CallerFilePath] string testPath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testPath)!,
            "..", "..", "Desktop", name)));

}
