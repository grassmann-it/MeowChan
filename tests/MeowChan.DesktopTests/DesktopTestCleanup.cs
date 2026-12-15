using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit.Sdk;

[assembly: MeowChan.DesktopTests.DesktopTestCleanup]

namespace MeowChan.DesktopTests;

// xUnit v2 invokes this for each executed Fact and each Theory row, including failed assertions.
public sealed class DesktopTestCleanupAttribute : BeforeAfterTestAttribute
{
    private static int _completed;

    public override void Before(MethodInfo methodUnderTest) => TestWindows.Enter();

    public override void After(MethodInfo methodUnderTest)
    {
        try { TestWindows.Current?.Dispose(); }
        finally
        {
            // Reclaim each case's short-lived objects and periodically drain promoted/native wrappers.
            if (Interlocked.Increment(ref _completed) % 32 == 0)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            }
            else GC.Collect(0, GCCollectionMode.Forced, blocking: true);
        }
    }
}

internal sealed class TestWindows : IDisposable
{
    private static readonly AsyncLocal<TestWindows?> Active = new();
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);
    // Same forced-close path as Avalonia's desktop lifetime shutdown, pinned to the test package.
    private static readonly Action<Window, WindowCloseReason, bool, bool> CloseIgnoringVeto =
        typeof(Window).GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<Window, WindowCloseReason, bool, bool>>();

    [SuppressMessage("Usage", "CA2213", Justification = "The enclosing scope owns its lifetime. This scope only restores it.")]
    private readonly TestWindows? _previous = Active.Value;
    private readonly List<Window> _open = new();
    private bool _disposed;

    static TestWindows()
    {
        Window.WindowOpenedEvent.AddClassHandler<Window>(static (window, _) => Current?.Track(window));
        Window.WindowClosedEvent.AddClassHandler<Window>(static (window, _) => Current?.Untrack(window));
    }

    internal static TestWindows? Current => Active.Value;

    internal static TestWindows Enter()
    {
        TestWindows scope = new();
        Active.Value = scope;
        return scope;
    }

    private void Track(Window window)
    {
        lock (_open)
            if (!_disposed && !_open.Contains(window)) _open.Add(window);
    }

    private void Untrack(Window window)
    {
        lock (_open) _open.Remove(window);
    }

    public void Dispose()
    {
        List<Exception> errors = new();
        try
        {
            while (true)
            {
                Window window;
                lock (_open)
                {
                    if (_open.Count == 0) break;
                    window = _open[^1]; // dialogs before their owners
                    _open.RemoveAt(_open.Count - 1);
                }
                try
                {
                    Dispatcher owner = window.Dispatcher;
                    if (owner.CheckAccess()) Close(window, owner);
                    else owner.Invoke(() => Close(window, owner), DispatcherPriority.Send, CancellationToken.None, CloseTimeout);
                }
                catch (Exception error) { errors.Add(error); }
            }
        }
        finally
        {
            lock (_open) _disposed = true;
            Active.Value = _previous;
        }
        if (errors.Count > 0) throw new AggregateException("Desktop test window cleanup failed.", errors);
    }

    private static void Close(Window window, Dispatcher owner)
    {
        if (window.PlatformImpl == null) return;
        try
        {
            if (window is MainWindow shell)
            {
                Task disposal = shell.DisposeAsync().AsTask();
                Stopwatch wait = Stopwatch.StartNew();
                while (!disposal.IsCompleted)
                {
                    if (wait.Elapsed >= CloseTimeout) throw new TimeoutException("Desktop test shell shutdown timed out.");
                    owner.RunJobs();
                    if (!disposal.IsCompleted) Thread.Sleep(1);
                }
                disposal.GetAwaiter().GetResult();
            }
        }
        finally
        {
            if (window.PlatformImpl != null) CloseIgnoringVeto(window, WindowCloseReason.WindowClosing, true, true);
        }
    }
}
