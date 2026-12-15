using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

/// <summary>
/// Real watcher-card controls in a headless workbench, with delayed in-memory navigation and link ports.
/// </summary>
[Collection("Localization")]
public sealed class BooruLinkLifetimeTests
{
    private const string WatcherId = "w-link";
    private const string PostId = "42";
    private const string Url = "https://danbooru.donmai.us/posts/42";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledHostNavigationCannotPublishALateMissingOrFailureNotice(bool fault) => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> release = NewSource<bool>();
        Action? cancelNotice = null;
        view.ShowInMedia = (_, _) =>
        {
            cancelNotice = view.CaptureLinkActionCancellation();
            return release.Task;
        };
        await fixture.ShowWatcherAsync();
        Click(fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix));
        Assert.NotNull(cancelNotice);
        cancelNotice(); // The workbench remains alive; user takeover retired only this host request.
        if (fault) release.SetException(new InvalidOperationException("retired navigation"));
        else release.SetResult(false);
        await AwaitClickHandlersAsync();
        Assert.False(LinkNote(view).IsVisible);
    });

    [Fact]
    public void OldHostCancellationCannotInvalidateANewerNavigationNotice() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> first = NewSource<bool>();
        TaskCompletionSource<bool> second = NewSource<bool>();
        Action? cancelFirst = null;
        int calls = 0;
        view.ShowInMedia = (_, _) =>
        {
            if (++calls == 1)
            {
                cancelFirst = view.CaptureLinkActionCancellation();
                return first.Task;
            }
            return second.Task;
        };
        await fixture.ShowWatcherAsync();
        Button action = fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix);
        Click(action);
        Click(action);
        Assert.Equal(2, calls);
        Assert.NotNull(cancelFirst);
        cancelFirst(); // CAS must leave the second action's revision intact.
        second.SetResult(false);
        // The first handler is deliberately still awaiting its host. Wait for the second
        // handler's causal completion, not for both (which would deadlock this test).
        await AwaitClickHandlersAsync(remainingOperations: 1);
        string missing = Texts.T("booru.crossLinks.missingLocal", PostId);
        Assert.Equal(missing, LinkNote(view).Text);
        first.SetException(new InvalidOperationException("old host retired"));
        await AwaitClickHandlersAsync();
        Assert.Equal(missing, LinkNote(view).Text);
    });

    [Fact]
    public void CurrentMissingLocalNavigationStillReportsTheMissingOriginal() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        view.ShowInMedia = (_, _) => Task.FromResult(false);
        await fixture.ShowWatcherAsync();
        Click(fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix));
        await AwaitClickHandlersAsync();
        Assert.Equal(Texts.T("booru.crossLinks.missingLocal", PostId), LinkNote(view).Text);

        fixture.RevokeContent();
        await BooruTestSupport.WaitAsync(() => !LinkNote(view).IsVisible, "the notice to retire with the watcher finding");
    });

    [Fact]
    public void DisposingDuringShowInMediaNavigationSuppressesTheLateMissingNotice() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> started = NewSource<bool>();
        TaskCompletionSource<bool> release = NewSource<bool>();
        view.ShowInMedia = (identity, _) =>
        {
            Assert.Equal(PostId, identity.PostId);
            started.TrySetResult(true);
            return release.Task;
        };
        await fixture.ShowWatcherAsync();
        Button action = fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix);

        Click(action);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        view.Dispose();
        release.SetResult(false);
        await AwaitClickHandlersAsync();

        Assert.False(LinkNote(view).IsVisible);
    });

    [Fact]
    public void ShowInMediaNavigationExceptionShowsAnHonestActiveFailureNotice() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> invoked = NewSource<bool>();
        view.ShowInMedia = (_, _) =>
        {
            invoked.TrySetResult(true);
            return Task.FromException<bool>(new InvalidOperationException("retired media page"));
        };
        await fixture.ShowWatcherAsync();
        Button action = fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix);

        Click(action);
        await invoked.Task.WaitAsync(TimeSpan.FromSeconds(2));
        string failure = Texts.T("booru.crossLinks.navigationFailed", PostId);
        await AwaitClickHandlersAsync();

        Assert.Equal(failure, LinkNote(view).Text);
        Assert.NotEqual(Texts.T("booru.crossLinks.missingLocal", PostId), LinkNote(view).Text);
    });

    [Fact]
    public void AStaleShowInMediaExceptionCannotReplaceANewerNotice() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> started = NewSource<bool>();
        TaskCompletionSource<bool> release = NewSource<bool>();
        view.ShowInMedia = async (_, _) =>
        {
            started.TrySetResult(true);
            await release.Task;
            throw new InvalidOperationException("retired media page");
        };
        await fixture.ShowWatcherAsync();
        Button action = fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix);

        Click(action);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        view.AddTagToSearch("cat");
        string currentNotice = Texts.T("booru.ui.tags.addedToSearch", "cat");
        Assert.Equal(currentNotice, LinkNote(view).Text);

        release.SetResult(true);
        await AwaitClickHandlersAsync();

        Assert.Equal(currentNotice, LinkNote(view).Text);
        Assert.NotEqual(Texts.T("booru.crossLinks.navigationFailed", PostId), LinkNote(view).Text);
        Assert.NotEqual(Texts.T("booru.crossLinks.missingLocal", PostId), LinkNote(view).Text);
    });

    [Fact]
    public void DisposingDuringShowInMediaExceptionSuppressesTheFailureNotice() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> started = NewSource<bool>();
        TaskCompletionSource<bool> release = NewSource<bool>();
        view.ShowInMedia = async (_, _) =>
        {
            started.TrySetResult(true);
            await release.Task;
            throw new InvalidOperationException("disposed media page");
        };
        await fixture.ShowWatcherAsync();
        Button action = fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix);

        Click(action);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        view.Dispose();
        release.SetResult(true);
        await AwaitClickHandlersAsync();

        Assert.False(LinkNote(view).IsVisible);
        Assert.NotEqual(Texts.T("booru.crossLinks.navigationFailed", PostId), LinkNote(view).Text);
        Assert.NotEqual(Texts.T("booru.crossLinks.missingLocal", PostId), LinkNote(view).Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposingDuringOpenOrCopySuppressesBothLateNotices(bool copying) => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> started = NewSource<bool>();
        TaskCompletionSource<bool> release = NewSource<bool>();
        int calls = 0;
        Task Hold(string url)
        {
            Assert.Equal(Url, url);
            ++calls;
            started.TrySetResult(true);
            return release.Task;
        }
        fixture.Harness.Links.OnOpen = Hold;
        fixture.Harness.Links.OnCopy = Hold;
        await fixture.ShowWatcherAsync();
        Button open = fixture.Action(BooruWorkbenchView.WatcherOpenPrefix);
        Button copy = fixture.Action(BooruWorkbenchView.WatcherCopyPrefix);

        Click(copying ? copy : open);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        view.Dispose();
        release.SetResult(true);
        await AwaitClickHandlersAsync();
        Assert.False(LinkNote(view).IsVisible);

        // The detached controls cannot start another open or copy on the retired view.
        Click(open);
        Click(copy);
        await AwaitClickHandlersAsync();
        Assert.Equal(1, calls);
        Assert.False(LinkNote(view).IsVisible);
    });

    [Fact]
    public void OlderOpenCompletionCannotClearANewerCopyNotice() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        TaskCompletionSource<bool> openStarted = NewSource<bool>();
        TaskCompletionSource<bool> copyStarted = NewSource<bool>();
        TaskCompletionSource<bool> openRelease = NewSource<bool>();
        TaskCompletionSource<bool> copyRelease = NewSource<bool>();
        fixture.Harness.Links.OnOpen = url =>
        {
            Assert.Equal(Url, url);
            openStarted.TrySetResult(true);
            return openRelease.Task;
        };
        fixture.Harness.Links.OnCopy = url =>
        {
            Assert.Equal(Url, url);
            copyStarted.TrySetResult(true);
            return copyRelease.Task;
        };
        await fixture.ShowWatcherAsync();

        Click(fixture.Action(BooruWorkbenchView.WatcherOpenPrefix));
        await openStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Click(fixture.Action(BooruWorkbenchView.WatcherCopyPrefix));
        await copyStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        copyRelease.SetResult(true);
        await AwaitClickHandlersAsync(remainingOperations: 1);
        string copied = Texts.T("booru.media.copied");
        Assert.Equal(copied, LinkNote(view).Text);
        Assert.DoesNotContain(Url, LinkNote(view).Text!);

        openRelease.SetResult(true);
        await AwaitClickHandlersAsync();
        Assert.Equal(copied, LinkNote(view).Text);
    });

    [Fact]
    public void ExistingOpenAndCopyFailureNoticesRemainLocalAndExplicit() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        BooruWorkbenchView view = fixture.View;
        fixture.Harness.Links.OnOpen = _ => Task.FromException(new InvalidOperationException("browser unavailable"));
        fixture.Harness.Links.OnCopy = _ => Task.FromException(new InvalidOperationException("clipboard unavailable"));
        await fixture.ShowWatcherAsync();

        Click(fixture.Action(BooruWorkbenchView.WatcherOpenPrefix));
        await AwaitClickHandlersAsync();
        Assert.Equal(Texts.T("booru.ui.link.openFailed"), LinkNote(view).Text);
        Click(fixture.Action(BooruWorkbenchView.WatcherCopyPrefix));
        await AwaitClickHandlersAsync();
        Assert.Equal(Texts.T("booru.ui.link.copyFailed"), LinkNote(view).Text);
    });

    [Fact]
    public void AWatcherActionCannotRunAfterItsContentRuleChangesDuringAuthorization() => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        await fixture.ShowWatcherAsync();
        Button copy = fixture.Action(BooruWorkbenchView.WatcherCopyPrefix);
        Button open = fixture.Action(BooruWorkbenchView.WatcherOpenPrefix);
        int authorizations = 0;
        fixture.Harness.Watchers.OnOpenFinding = (id, identity) =>
        {
            Assert.Equal(WatcherId, id);
            Assert.Equal(BooruPostKey.FromLegacy("danbooru", PostId), identity);
            ++authorizations;
            fixture.RevokeContent();
            return true;
        };

        Click(copy);
        Click(open);
        await AwaitClickHandlersAsync();
        Assert.Equal(1, authorizations);
        Assert.Empty(fixture.Harness.Links.Copied);
        Assert.Empty(fixture.Harness.Links.Opened);
        Assert.False(LinkNote(fixture.View).IsVisible);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevokingAWatcherFindingDuringMediaNavigationSuppressesItsLateNotice(bool fault) => OnDispatcher(async () =>
    {
        using Fixture fixture = new();
        TaskCompletionSource<bool> release = NewSource<bool>();
        Func<bool>? stillCurrent = null;
        fixture.View.ShowInMedia = (_, current) =>
        {
            stillCurrent = current;
            return release.Task;
        };
        await fixture.ShowWatcherAsync();
        Click(fixture.Action(BooruWorkbenchView.WatcherShowInMediaPrefix));
        Assert.True(Assert.IsType<Func<bool>>(stillCurrent)());

        fixture.RevokeContent();
        Assert.False(stillCurrent!());
        if (fault) release.SetException(new InvalidOperationException("old watcher finding"));
        else release.SetResult(false);
        await AwaitClickHandlersAsync();
        Assert.False(LinkNote(fixture.View).IsVisible);
    });

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class Fixture : IDisposable
    {
        private readonly BooruWorkspaceContent _content;
        private readonly Window _window;
        internal BooruUiHarness Harness { get; } = new();
        internal BooruWorkbenchView View { get; }

        internal Fixture()
        {
            BooruContentSettings settings = new(BooruPostClaimRating.General, string.Empty, []);
            _content = new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
            Harness.Watchers.Seed(BooruUiFixtures.Watcher(WatcherId, "cat", clock: Harness.Clock, hits: 1, localLinks: 1) with
            {
                LatestPostId = PostId, LatestPostSaved = true, FindingsFilter = _content.Snapshot.Filter
            });
            BooruWorkbenchServices services = new(Harness.Search, Harness.Queue, Harness.Watchers, Harness.Previews,
                Harness.Clock, Harness.Links.Actions) { Content = _content };
            View = new(services) { CanNavigateWatcher = search => ReferenceEquals(search, Harness.Search) };
            _window = new Window { Content = View };
            _window.Show();
            _window.PlatformImpl!.Activated?.Invoke();
        }

        private Border? Card => View.GetVisualDescendants().OfType<Border>()
            .SingleOrDefault(card => card.Name == "BooruWatcher:" + WatcherId);

        internal async Task ShowWatcherAsync()
        {
            await View.ActivateAsync();
            View.ShowWatchers(Harness.Search);
            await BooruTestSupport.WaitAsync(() => Card is { IsEffectivelyVisible: true }, "the watcher card");
            Border card = Assert.IsType<Border>(Card);
            ContextMenu menu = BooruResultActionsTests.OpenContext(_window, card);
            Assert.True(BooruResultActionsTests.Item(menu, BooruWorkbenchView.MenuOpenPost).IsEffectivelyEnabled);
            Assert.True(BooruResultActionsTests.Item(menu, BooruWorkbenchView.MenuCopyLink).IsEffectivelyEnabled);
            menu.Close();
            ContextGestures.Settle(_window);
        }

        // Retain the action controls so tests can also replay them after the view retires.
        internal Button Action(string prefix) => Assert.Single(Assert.IsType<Border>(Card).GetVisualDescendants().OfType<Button>(),
            button => button.Name == prefix + WatcherId);

        internal void RevokeContent()
        {
            BooruContentSettings blocked = _content.Snapshot.Settings with { GlobalBlacklist = "rating:g" };
            _content.Publish(new(BooruContentProfileState.Ready, blocked, new(2, blocked)));
        }

        public void Dispose()
        {
            _window.Close();
            View.Dispose();
        }
    }

    private static TextBlock LinkNote(BooruWorkbenchView view) =>
        Assert.Single(view.Footer.GetVisualDescendants().OfType<TextBlock>()
            .Where(control => control.Name == BooruWorkbenchView.LinkNoteName));

    private static TaskCompletionSource<T> NewSource<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Use a fresh dispatcher for the controls and their async click handlers. Pumping the xunit
    // worker's dispatcher could also run callbacks queued by a previous test.
    private static void OnDispatcher(Func<Task> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        Dispatcher owner = Dispatcher.CurrentDispatcher;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new ActionContext(owner));
            Task pending = test();
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!pending.IsCompleted)
            {
                owner.RunJobs();
                if (DateTime.UtcNow >= deadline) throw new TimeoutException("Workbench test dispatcher did not finish.");
                if (!pending.IsCompleted) Thread.Sleep(1);
            }
            pending.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
    });

    // async-void Click handlers announce completion through SynchronizationContext. Wait for
    // that causal completion, rather than checking an unchanged notice before the handler ran.
    private static async Task AwaitClickHandlersAsync(int remainingOperations = 0)
    {
        ActionContext context = Assert.IsType<ActionContext>(SynchronizationContext.Current);
        while (context.PendingOperations != remainingOperations) await Task.Delay(1);
    }

    private sealed class ActionContext(Dispatcher owner) : SynchronizationContext
    {
        internal int PendingOperations { get; private set; }
        public override void OperationStarted() => PendingOperations++;
        public override void OperationCompleted() => PendingOperations--;
        public override void Post(SendOrPostCallback callback, object? state) => owner.Post(() =>
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try { callback(state); }
            finally { SetSynchronizationContext(previous); }
        });
    }
}
