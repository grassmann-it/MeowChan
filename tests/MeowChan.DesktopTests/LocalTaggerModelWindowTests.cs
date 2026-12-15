using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Persistence;
using MeowChan.PluginHost.Taggers;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LocalTaggerModelWindowTests
{
    [Fact]
    public void WaitingForModelVerificationShowsCancelAndRefreshesTheDisplayedStatusInGerman()
        => BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            using ProfileLease lease = ProfileLease.Acquire(directory.Path);
            LocalTaggerModelStore store = new(lease);
            TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> read = store.WithVerifiedModelAsync(_ => release.Task, CancellationToken.None);

            LocalTaggerModelWindow window = new(store, CancellationToken.None);
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Local image tagger", window.Title);
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsVisible && text.Text == Texts.T("localTagger.engineUnavailable"));
                Button cancel = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, Texts.T("plugins.cancel")));
                Assert.True(cancel.IsVisible);
                Assert.Equal("LocalTaggerCancel", AutomationProperties.GetAutomationId(cancel));
                Assert.Same(cancel, window.FocusManager?.GetFocusedElement());
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.Text?.Contains(SizeText.Format(store.Settings.MaximumInputTensorBytes), StringComparison.Ordinal) == true);
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return !cancel.IsVisible;
                }, TimeSpan.FromSeconds(5)));
                Texts.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Lokaler Bildtagger", window.Title);
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsVisible && text.Text == Texts.T("localTagger.cancelled"));
            }
            finally
            {
                window.Close();
                release.TrySetResult(true);
                BooruComponentDispatcher.Wait(read);
            }
        });

    [Fact]
    public void ClosingWhileVerificationOwnsTheDialogRequestsCancellationAndWaitsForCompletion() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            using ProfileLease lease = ProfileLease.Acquire(directory.Path);
            LocalTaggerModelStore store = new(lease);
            TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> read = store.WithVerifiedModelAsync(_ => release.Task, CancellationToken.None);
            LocalTaggerModelWindow window = new(store, CancellationToken.None);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Button close = SidePanelDesignTests.ById<Button>(window, "LocalTaggerClose");
                Assert.False(close.IsVisible);
                Assert.True(close.IsCancel);
                Assert.True(SidePanelDesignTests.ById<Button>(window, "LocalTaggerImport").IsDefault);
                window.Close();
                Assert.True(window.IsVisible);
                await BooruTestSupport.WaitAsync(() => close.IsVisible, "verification cancellation to settle");
                Assert.True(window.IsVisible);
                Assert.False(Assert.Single(window.GetVisualDescendants().OfType<ProgressBar>()).IsIndeterminate);
                window.Close();
                Assert.False(window.IsVisible);
            }
            finally
            {
                release.TrySetResult(true);
                await read;
                if (window.IsVisible) window.Close();
            }
        });
}
