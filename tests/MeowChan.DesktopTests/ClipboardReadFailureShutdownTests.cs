using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ClipboardReadFailureShutdownTests
{
    [Fact]
    public void FailedImportInTheOpenWindowShowsTheClipboardError() => WithPendingRead(async (fixture, read, import) =>
    {
        read.Fail();
        await import.WaitAsync(BooruComponentDispatcher.Cancellation);

        Assert.True(fixture.Window.IsVisible);
        Assert.True(fixture.WindowField<bool>("_admissionFailure"));
        Assert.True(fixture.Find<WorkspaceBanner>("ShellActionErrorBanner").IsEffectivelyVisible);
        Assert.Equal(Texts.T("clipboard.readFailed"), fixture.Find<TextBlock>("ShellActionError").Text);
        SessionFeedback entry = Assert.Single(ClipboardErrors(fixture));
        Assert.Equal(FeedbackCategory.Error, entry.Category);
        Assert.Equal(Texts.T("clipboard.readFailed"), entry.Summary);
    });

    [Fact]
    public void LateClipboardReadFailureDuringHiddenShutdownDoesNotPublishFeedback() => WithPendingRead(async (fixture, read, import) =>
    {
        TaskCompletionSource releaseShutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(MainWindow).GetField("_galleryCleanupTask", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(fixture.Window, releaseShutdown.Task);
        Task shutdown = fixture.Window.DisposeAsync().AsTask();
        try
        {
            await BooruTestSupport.WaitAsync(() => !fixture.Window.IsVisible, "shutdown to hide the window");
            Assert.True(fixture.WindowField<bool>("_isClosing"));
            Assert.False(fixture.WindowField<bool>("_allowClose"));
            SessionFeedback? previous = fixture.WindowField<SessionFeedback?>("_shellFeedback");

            read.Fail();
            await import.WaitAsync(BooruComponentDispatcher.Cancellation);

            Assert.False(fixture.WindowField<bool>("_allowClose"));
            Assert.False(fixture.WindowField<bool>("_admissionFailure"));
            Assert.Empty(ClipboardErrors(fixture));
            Assert.Same(previous, fixture.WindowField<SessionFeedback?>("_shellFeedback"));
        }
        finally
        {
            releaseShutdown.TrySetResult();
            await shutdown.WaitAsync(BooruComponentDispatcher.Cancellation);
        }
    });

    private static IEnumerable<SessionFeedback> ClipboardErrors(DownloadWindowFixture fixture) =>
        fixture.WindowField<SessionFeedbackStore>("_feedback").Entries.Where(entry => entry.Operation == "clipboard.read");

    private static void WithPendingRead(Func<DownloadWindowFixture, PendingClipboard, Task, Task> exercise)
    {
        PendingClipboard read = new();
        DownloadWindowFixture.Run(async fixture =>
        {
            Assert.Same(read, fixture.Window.Clipboard);
            Task import = Assert.IsAssignableFrom<Task>(fixture.CallWindow("ImportClipboardAsync"));
            try
            {
                Assert.Equal(1, read.ReadCount);
                Assert.False(import.IsCompleted);
                await exercise(fixture, read, import);
            }
            finally
            {
                read.Fail();
                await import.WaitAsync(BooruComponentDispatcher.Cancellation);
            }
        }, () => AvaloniaLocator.CurrentMutable.Bind<IClipboard>().ToConstant(read));
    }

    private sealed class PendingClipboard : IClipboard
    {
        private readonly TaskCompletionSource<IAsyncDataTransfer?> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int ReadCount { get; private set; }

        internal void Fail() => _response.TrySetException(new InvalidOperationException("The test clipboard failed to read."));

        public Task<IAsyncDataTransfer?> TryGetDataAsync()
        {
            ReadCount++;
            return _response.Task;
        }

        public Task<IAsyncDataTransfer?> TryGetInProcessDataAsync() => throw new NotSupportedException();
        public Task SetDataAsync(IAsyncDataTransfer? dataTransfer) => throw new NotSupportedException();
        public Task ClearAsync() => throw new NotSupportedException();
        public Task FlushAsync() => throw new NotSupportedException();
    }
}
