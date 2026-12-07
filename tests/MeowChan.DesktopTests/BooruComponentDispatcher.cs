using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Skia;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

// Used by nonparallel collections. Constructed controls must neither refresh another
// test's thread-owned controls nor outlive their dispatcher.
internal static class BooruComponentDispatcher
{
    private const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(10);

    [ThreadStatic]
    private static Owner? _current;

    internal static void Run(Action test, Func<string>? waitingFor = null, TimeSpan? timeout = null)
    {
        using Owner owner = new(test, waitingFor, timeout ?? Deadline);
        owner.Run();
    }

    internal static void Run(Func<Task> test, TimeSpan? timeout = null) => Run(() =>
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        Wait(test());
    }, timeout: timeout);

    internal static CancellationToken Cancellation => Current.Cancellation;

    internal static Delegate[] LanguageSubscribers() =>
        (Field(typeof(Texts), nameof(Texts.Changed)).GetValue(null) as Delegate)?.GetInvocationList() ?? [];

    private static Owner Current => _current
        ?? throw new InvalidOperationException("This operation must run on the component dispatcher.");

    internal static T Wait<T>(Task<T> task)
    {
        PumpUntilCompleted(task);
        return task.GetAwaiter().GetResult();
    }

    internal static void Wait(Task task)
    {
        PumpUntilCompleted(task);
        task.GetAwaiter().GetResult();
    }

    internal static void WaitUntil(Func<bool> condition, string expected) =>
        Wait(BooruTestSupport.WaitAsync(condition, expected));

    private static void PumpUntilCompleted(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        Dispatcher owner = Dispatcher.UIThread;
        owner.VerifyAccess();
        if (task.IsCompleted) return;
        // Keep pumping after the test deadline so the cancellation continuations and
        // async fixture disposal can finish on the dispatcher that owns them.
        Owner fixture = Current;
        DispatcherFrame frame = new();
        using CancellationTokenRegistration stop = fixture.CleanupDeadline.Register(() => frame.Continue = false);
        task.ConfigureAwait(false).GetAwaiter().OnCompleted(() => frame.Continue = false);
        owner.PushFrame(frame);
        if (!task.IsCompleted)
            Environment.FailFast("The component work did not finish its cancellation cleanup.");
    }

    private sealed class Owner : IDisposable
    {
        private readonly CancellationTokenSource _deadline;
        private readonly CancellationTokenSource _cleanupDeadline = new();
        private readonly TimeSpan _timeout;
        private readonly Thread _thread;
        private readonly Func<string>? _waitingFor;
        private ExceptionDispatchInfo? _failure;

        internal Owner(Action test, Func<string>? waitingFor, TimeSpan timeout)
        {
            _timeout = timeout;
            _waitingFor = waitingFor;
            _deadline = new();
            _thread = new Thread(() => Execute(test)) { IsBackground = true, Name = "Booru component dispatcher" };
        }

        internal CancellationToken Cancellation => _deadline.Token;
        internal CancellationToken CleanupDeadline => _cleanupDeadline.Token;

        internal void CheckDeadline()
        {
            if (Cancellation.IsCancellationRequested) throw Timeout();
        }

        private TimeoutException Timeout() => new("The component dispatcher timed out waiting for "
            + (_waitingFor?.Invoke() ?? "component work to finish") + ".");

        internal void Run()
        {
            _deadline.CancelAfter(_timeout);
            _cleanupDeadline.CancelAfter(_timeout + ShutdownGrace / 2);
            _thread.Start();
            if (!_thread.Join(_timeout + ShutdownGrace))
            {
                // VSTest executes this assembly in a separate testhost. If a callback refuses
                // to return, end that process before any test can inherit the live dispatcher.
                Environment.FailFast("The component dispatcher did not acknowledge cancellation and shut down.");
            }
            _failure?.Throw();
        }

        private void Execute(Action test)
        {
            _current = this;
            try
            {
                RunOnOwnedDispatcher(test);
                CheckDeadline();
            }
            catch (OperationCanceledException) when (Cancellation.IsCancellationRequested)
            {
                _failure = ExceptionDispatchInfo.Capture(Timeout());
            }
            catch (Exception exception) { _failure = ExceptionDispatchInfo.Capture(exception); }
            finally { _current = null; }
        }

        public void Dispose()
        {
            _cleanupDeadline.Dispose();
            _deadline.Dispose();
        }
    }

    private static void RunOnOwnedDispatcher(Action test)
    {
        FieldInfo primary = Field(typeof(Dispatcher), "s_uiThread");
        FieldInfo languageHandlers = Field(typeof(Texts), "Changed");
        object? previousDispatcher = primary.GetValue(null);
        object? previousHandlers = languageHandlers.GetValue(null);
        string language = Texts.Language;
        Dispatcher owner = Dispatcher.CurrentDispatcher;
        // Avalonia shares preedit and hyperlink decorations across dispatchers.
        FieldInfo decorationDispatcher = typeof(AvaloniaObject).GetField("<Dispatcher>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var decorations = TextDecorations.Underline.Concat(TextDecorations.Strikethrough)
            .Concat(TextDecorations.Overline).Concat(TextDecorations.Baseline)
            .Select(decoration => (Decoration: decoration, Previous: decoration.Dispatcher)).ToArray();
        using IDisposable scope = AvaloniaLocator.EnterScope();
        using ShortcutTestState shortcuts = new();
        try
        {
            // A fresh dispatcher is intentional: another test may have left a language-change
            // callback queued on the xunit worker's dispatcher. Running that stale callback here
            // would mutate controls owned by its original thread during fixture cleanup.
            languageHandlers.SetValue(null, null);
            primary.SetValue(null, owner);
            foreach (var entry in decorations) decorationDispatcher.SetValue(entry.Decoration, owner);
            // EnterScope alone inherits the parent's MediaContext and its animation clock.
            // Rendering and transitions must resolve services owned by this dispatcher.
            AvaloniaLocator.Current = AvaloniaLocator.CurrentMutable = new AvaloniaLocator();
            AvaloniaLocator.CurrentMutable.Bind<IAssetLoader>().ToConstant(new StandardAssetLoader());
            AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            SkiaPlatform.Initialize(); // Compiled bitmap icons, without native windows.
            BooruReviewTestPlatform.BindTextShaper();
            owner.Invoke(() =>
            {
                Texts.Initialize();
                Texts.SetLanguage("en");
                test();
            }, DispatcherPriority.Send);
        }
        finally
        {
            try
            {
                // Drain queued UI work after successful fixture disposal. On timeout, shutting
                // down cancels any remaining callbacks instead of re-entering the expired scope.
                try { if (!Current.Cancellation.IsCancellationRequested) owner.RunJobs(DispatcherPriority.Background); }
                finally
                {
                    // Avalonia's tray shutdown handler queries the application after the window fixture has disposed its scope.
                    if (Application.Current == null)
                        AvaloniaLocator.CurrentMutable.Bind<Application>().ToConstant(new Application());
                    owner.InvokeShutdown();
                }
            }
            finally
            {
                // Also handles constructor failures before a fixture can be disposed: only
                // this scope's registrations are removed, and every previous observer survives.
                languageHandlers.SetValue(null, null);
                try { Texts.SetLanguage(language); }
                finally
                {
                    languageHandlers.SetValue(null, previousHandlers);
                    primary.SetValue(null, previousDispatcher);
                    foreach (var entry in decorations) decorationDispatcher.SetValue(entry.Decoration, entry.Previous);
                }
            }
        }
    }

    private static FieldInfo Field(Type type, string name) => type.GetField(name, StaticPrivate)
        ?? throw new MissingFieldException(type.FullName, name);
}
