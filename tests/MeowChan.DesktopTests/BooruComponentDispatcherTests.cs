using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Rendering;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruComponentDispatcherTests
{
    [Fact]
    public void HeadlessScopeClosesHiddenAndVetoedWindowsAndRestoresTheOuterRenderer() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable outer = BooruReviewTestPlatform.Enter();
        Window owner = new();
        owner.Show();
        var compositor = owner.PlatformImpl!.Compositor;
        var timerField = typeof(AvaloniaHeadlessPlatform).GetField("s_renderTimer", BindingFlags.Static | BindingFlags.NonPublic)!;
        Window hidden = null!, vetoed = null!;
        IRenderTimer timer = null!;

        void FailDuringSetup()
        {
            using IDisposable inner = BooruReviewTestPlatform.Enter();
            timer = (IRenderTimer)timerField.GetValue(null)!;
            hidden = new Window();
            hidden.Show();
            hidden.Hide();
            vetoed = new Window();
            vetoed.Closing += (_, e) => e.Cancel = true;
            vetoed.Show();
            throw new InvalidOperationException("synthetic setup failure");
        }

        Assert.Throws<InvalidOperationException>(FailDuringSetup);
        Assert.Null(hidden.PlatformImpl);
        Assert.Null(vetoed.PlatformImpl);
        Assert.Null(timer.Tick);
        Assert.True(owner.IsVisible);
        Assert.Same(compositor, owner.PlatformImpl!.Compositor);
        owner.Close();
    });

    [Fact]
    public void FooterLanguageObserverFollowsAttachmentLifetime() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var editor = new FooterLayoutEditor();
        bool Observed() => BooruComponentDispatcher.LanguageSubscribers().Any(handler => ReferenceEquals(handler.Target, editor));
        Assert.False(Observed());
        Window window = new() { Content = editor };
        window.Show();
        Assert.True(Observed());
        window.Content = null;
        Assert.False(Observed());
        Texts.SetLanguage("de");
        window.Content = editor;
        Assert.True(Observed());
        window.Close();
        Assert.False(Observed());
    });

    [Fact]
    public void WaitPumpsOnlyTheOwnedDispatcherForAsyncComponentWork() => BooruComponentDispatcher.Run(() =>
    {
        TaskCompletionSource<int> completion = new();
        Dispatcher.UIThread.Post(() => completion.SetResult(42));
        Assert.Equal(42, BooruComponentDispatcher.Wait(completion.Task));
    });

    [Fact]
    public void ADeadlineCancelsWorkAndJoinsTheOwnerBeforeAnotherFixtureStarts()
    {
        Thread? endedOwner = null;
        Dispatcher? endedDispatcher = null;
        bool dispatcherShutDown = false;
        bool disposed = false;
        TimeoutException failure = Assert.Throws<TimeoutException>(() => BooruComponentDispatcher.Run(() =>
        {
            endedOwner = Thread.CurrentThread;
            endedDispatcher = Dispatcher.UIThread;
            endedDispatcher.ShutdownFinished += (_, _) => dispatcherShutDown = true;
            try { BooruComponentDispatcher.Wait(Task.Delay(Timeout.Infinite, BooruComponentDispatcher.Cancellation)); }
            finally { disposed = true; }
        }, () => "the deliberately blocked operation", TimeSpan.FromSeconds(1)));

        Assert.Contains("the deliberately blocked operation", failure.Message);
        Assert.True(disposed);
        Assert.False(endedOwner!.IsAlive);
        Assert.True(dispatcherShutDown);
        BooruComponentDispatcher.Run(() => Assert.NotSame(endedDispatcher, Dispatcher.UIThread));
    }

    [Fact]
    public void DeadlinePumpsAsyncCancellationCleanupOnTheOwner()
    {
        bool cleaned = false;
        Assert.Throws<TimeoutException>(() => BooruComponentDispatcher.Run(async () =>
        {
            Dispatcher owner = Dispatcher.UIThread;
            try { await Task.Delay(Timeout.Infinite, BooruComponentDispatcher.Cancellation); }
            finally
            {
                await owner.InvokeAsync(() => cleaned = owner.CheckAccess(), DispatcherPriority.Background);
            }
        }, timeout: TimeSpan.FromSeconds(1)));
        Assert.True(cleaned);
    }

    [Fact]
    public void AsyncDeadlineCancelsWaitUntilReleasesHeldWorkAndStartsNextFixtureCleanly()
    {
        TaskCompletionSource heldTransport = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool transportReleased = false;
        bool workerFinished = false;
        bool asyncDisposedOnOwner = false;
        Thread? endedOwner = null;
        Dispatcher? endedDispatcher = null;
        bool dispatcherShutDown = false;

        TimeoutException failure = Assert.Throws<TimeoutException>(() => BooruComponentDispatcher.Run(async () =>
        {
            Dispatcher owner = Dispatcher.UIThread;
            endedOwner = Thread.CurrentThread;
            endedDispatcher = owner;
            owner.ShutdownFinished += (_, _) => dispatcherShutDown = true;

            await using AsyncCleanupProbe fixture = new(async () =>
            {
                BooruComponentDispatcher.RecordPhase("disposing async fixture");
                await owner.InvokeAsync(() => asyncDisposedOnOwner = owner.CheckAccess(),
                    DispatcherPriority.Background);
            });

            Task worker = Task.Run(async () =>
            {
                await heldTransport.Task;
                workerFinished = true;
            });
            try
            {
                await BooruComponentDispatcher.WaitUntilAsync(() => false, "never-ready source", TimeSpan.FromSeconds(30));
            }
            finally
            {
                BooruComponentDispatcher.RecordPhase("releasing held transport");
                transportReleased = heldTransport.TrySetResult();
                await worker;
            }
        }, timeout: TimeSpan.FromSeconds(1)));

        Assert.Contains("deadline hit during: waiting for never-ready source", failure.Message);
        Assert.True(transportReleased);
        Assert.True(workerFinished);
        Assert.True(asyncDisposedOnOwner);
        Assert.False(endedOwner!.IsAlive);
        Assert.True(dispatcherShutDown);
        BooruComponentDispatcher.Run(() =>
        {
            Assert.NotSame(endedDispatcher, Dispatcher.UIThread);
            Assert.Empty(BooruComponentDispatcher.LanguageSubscribers());
            Assert.True(Dispatcher.UIThread.CheckAccess());
        });
    }

    [Fact]
    public void DeadlineStopsDrainingAtTheActivePhaseAndShutsDownTheOwner()
    {
        bool laterJobRan = false;
        bool shutDown = false;
        TimeoutException failure = Assert.Throws<TimeoutException>(() => BooruComponentDispatcher.Run(() =>
        {
            Dispatcher owner = Dispatcher.UIThread;
            owner.ShutdownFinished += (_, _) => shutDown = true;
            CancellationToken deadline = BooruComponentDispatcher.Cancellation;
            owner.Post(() => Assert.True(deadline.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))), DispatcherPriority.Render);
            owner.Post(() => laterJobRan = true, DispatcherPriority.Background);
            BooruComponentDispatcher.Checkpoint("laying out the busy fixture");
            BooruComponentDispatcher.DrainJobs(DispatcherPriority.Background);
        }, timeout: TimeSpan.FromSeconds(1)));

        Assert.Contains("last phase: laying out the busy fixture", failure.Message);
        Assert.False(laterJobRan);
        Assert.True(shutDown);
    }

    [Fact]
    public void WorkbenchModelNotificationsRenderOnTheViewsDispatcher() => BooruComponentDispatcher.Run(() =>
    {
        // Setting a styled property forces the splitter's type initializer before the Booru docks are present.
        _ = new GridSplitter { ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        BooruUiHarness harness = new();
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        Dispatcher owner = Dispatcher.UIThread;
        owner.RunJobs();
        int renders = 0;
        view.ChromeChanged += () =>
        {
            owner.VerifyAccess();
            renders++;
        };

        BooruComponentDispatcher.Run(() =>
        {
            Assert.NotSame(owner, Dispatcher.UIThread);
            model.Search.SetMode(BooruInputMode.Post);
        });
        Assert.Equal(0, renders);
        owner.RunJobs();
        Assert.Equal(1, renders);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScopeRestoresPreviousObserversLanguageAndDispatcherEvenWhenTheTestThrows(bool fail)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        FieldInfo primary = typeof(Dispatcher).GetField("s_uiThread", flags)!;
        FieldInfo handlers = typeof(Texts).GetField("Changed", flags)!;
        FieldInfo counter = typeof(ShortcutService).GetField("_observersUntilPrune", flags)!;
        var refreshers = (List<WeakReference<Action>>)typeof(ShortcutService).GetField("Refreshers", flags)!.GetValue(null)!;
        object? dispatcherBefore = primary.GetValue(null), handlersBefore = handlers.GetValue(null);
        object? counterBefore = counter.GetValue(null);
        WeakReference<Action>[] refreshersBefore = refreshers.ToArray();
        string languageBefore = Texts.Language;
        var shortcutsBefore = ShortcutService.Current;
        var shortcutSectionBefore = ShortcutService.CurrentSection;
        long shortcutRevisionBefore = ShortcutService.Revision;
        var numberingBefore = MainPageOrder.Numbering;
        bool queuedCallbackRan = false;
        int ownShortcutRefreshes = 0;
        int ownLanguageChanges = 0;
        Action shortcut = () => ownShortcutRefreshes++;
        EventHandler changed = (_, _) => ownLanguageChanges++;

        void Probe() => BooruComponentDispatcher.Run(() =>
        {
            Assert.Empty(refreshers);
            ShortcutService.Observe(shortcut);
            Assert.True(MainPageOrder.SetNumbering(numberingBefore.Reverse().ToArray()));
            ShortcutService.Publish(new());
            Assert.Equal(1, ownShortcutRefreshes);
            Assert.Equal(shortcutRevisionBefore + 1, ShortcutService.Revision);
            Texts.Changed += changed;
            Texts.SetLanguage("de");
            Assert.Equal(1, ownLanguageChanges);
            Dispatcher.UIThread.Post(() => queuedCallbackRan = true);
            if (fail) throw new InvalidOperationException("synthetic fixture failure");
        });

        if (fail) Assert.Throws<InvalidOperationException>(Probe);
        else Probe();

        Assert.True(queuedCallbackRan);
        Assert.Same(dispatcherBefore, primary.GetValue(null));
        Assert.Same(handlersBefore, handlers.GetValue(null));
        Assert.Equal(counterBefore, counter.GetValue(null));
        Assert.Equal(refreshersBefore, refreshers);
        Assert.Same(shortcutsBefore, ShortcutService.Current);
        Assert.Same(shortcutSectionBefore, ShortcutService.CurrentSection);
        Assert.Equal(shortcutRevisionBefore, ShortcutService.Revision);
        Assert.Equal(numberingBefore, MainPageOrder.Numbering);
        Assert.Equal(languageBefore, Texts.Language);
        Assert.Equal(1, ownLanguageChanges); // Restore must not invoke ended test subscribers.
        GC.KeepAlive(shortcut);
        GC.KeepAlive(changed);
    }

    private sealed class AsyncCleanupProbe(Func<ValueTask> dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => dispose();
    }
}
