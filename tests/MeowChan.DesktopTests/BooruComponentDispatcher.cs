using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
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
    // Includes creating the window, all layout passes and closing it. Leave
    // room for both cleanup phases below the test host's 120 s inactivity limit.
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CleanupGrace = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(25);
    // The pinned Avalonia's public RunJobs drains without cancellation. The overload checks between jobs.
    private static readonly Action<Dispatcher, DispatcherPriority?, CancellationToken> RunJobsUntilCanceled =
        typeof(Dispatcher).GetMethod(nameof(Dispatcher.RunJobs), BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(DispatcherPriority?), typeof(CancellationToken)])!
            .CreateDelegate<Action<Dispatcher, DispatcherPriority?, CancellationToken>>();

    [ThreadStatic]
    private static Owner? _current;

    internal static void Run(Action test, Func<string>? waitingFor = null, TimeSpan? timeout = null,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "")
    {
        using Owner owner = new(test, waitingFor, timeout ?? Deadline, $"{Path.GetFileNameWithoutExtension(file)}.{caller}");
        owner.Run();
    }

    internal static void Run(Func<Task> test, TimeSpan? timeout = null,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") => Run(() =>
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        Wait(test(), "async test body");
    }, timeout: timeout, caller: caller, file: file);

    internal static CancellationToken Cancellation => Current.Cancellation;

    internal static Delegate[] LanguageSubscribers() =>
        (Field(typeof(Texts), nameof(Texts.Changed)).GetValue(null) as Delegate)?.GetInvocationList() ?? [];

    private static Owner Current => _current
        ?? throw new InvalidOperationException("This operation must run on the component dispatcher.");

    internal static void RecordPhase(string phase) => _current?.Record(phase);

    internal static void CheckDeadline() => Current.CheckDeadline();

    internal static void Checkpoint(string phase)
    {
        Owner owner = Current;
        owner.Record(phase);
        owner.CheckDeadline(phase);
    }

    // Keep an assertion visible in the TRX even when ownership cleanup also fails.
    internal static void RunWithCleanup(Action run, Action cleanup)
    {
        try { run(); }
        catch (Exception failure)
        {
            try { cleanup(); }
            catch (Exception cleanupFailure) { throw new AggregateException(failure, cleanupFailure); }
            throw;
        }
        cleanup();
    }

    internal static void DrainJobs(DispatcherPriority? priority = null)
    {
        Dispatcher owner = Dispatcher.UIThread;
        if (_current is not { } fixture)
        {
            owner.RunJobs(priority);
            return;
        }
        CancellationToken cancellation = fixture.Cancellation;
        if (!cancellation.IsCancellationRequested) RunJobsUntilCanceled(owner, priority, cancellation);
        fixture.CheckDeadline("draining queued UI jobs");
    }

    internal static void DrainCleanupJobs(DispatcherPriority priority)
    {
        Dispatcher owner = Dispatcher.UIThread;
        if (_current is not { } fixture)
        {
            owner.RunJobs(priority);
            return;
        }
        CancellationToken deadline = fixture.CleanupDeadline;
        if (!deadline.IsCancellationRequested) RunJobsUntilCanceled(owner, priority, deadline);
    }

    internal static T Wait<T>(Task<T> task, [CallerArgumentExpression(nameof(task))] string work = "task")
    {
        PumpUntilCompleted(task, work);
        return task.GetAwaiter().GetResult();
    }

    internal static void Wait(Task task, [CallerArgumentExpression(nameof(task))] string work = "task")
    {
        PumpUntilCompleted(task, work);
        task.GetAwaiter().GetResult();
    }

    internal static void WaitUntil(Func<bool> condition, string expected) =>
        Wait(WaitUntilAsync(condition, expected), expected);

    internal static async Task WaitUntilAsync(Func<bool> condition, string expected, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        Dispatcher owner = Dispatcher.UIThread;
        owner.VerifyAccess();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        CancellationToken cancellation = Cancellation;
        if (condition()) return;
        Checkpoint($"waiting for {expected}");
        DateTime end = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > end) throw new TimeoutException("Timed out waiting for " + expected);
            await Task.Delay(5, cancellation);
            if (condition()) return;
        }
    }

    private static void PumpUntilCompleted(Task task, string work)
    {
        ArgumentNullException.ThrowIfNull(task);
        Dispatcher owner = Dispatcher.UIThread;
        owner.VerifyAccess();
        if (task.IsCompleted) return;
        // Keep pumping after the test deadline so the cancellation continuations and
        // async fixture disposal can finish on the dispatcher that owns them.
        Owner fixture = Current;
        DispatcherFrame frame = new();
        void StopFrame()
        {
            frame.Continue = false;
            if (!owner.CheckAccess()) owner.Post(static () => { }, DispatcherPriority.Send);
        }
        using CancellationTokenRegistration stop = fixture.CleanupDeadline.Register(StopFrame);
        _ = task.ContinueWith(_ => StopFrame(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        fixture.Pump(owner, frame, task, work);
    }

    private sealed class Owner : IDisposable
    {
        private sealed record PendingWork(Task Task, string Label);

        private readonly CancellationTokenSource _deadline;
        private readonly CancellationTokenSource _cleanupDeadline = new();
        private readonly TimeSpan _timeout;
        private readonly Thread _thread;
        private readonly Func<string>? _waitingFor;
        private readonly string _name;
        private readonly string? _tracePath;
        private CancellationTokenRegistration _deadlineSnapshot;
        private long _started;
        private string _phase = "starting dispatcher thread";
        private string? _phaseAtDeadline;
        private PendingWork? _activeWait;
        private ExceptionDispatchInfo? _failure;

        internal Owner(Action test, Func<string>? waitingFor, TimeSpan timeout, string name)
        {
            _timeout = timeout;
            _waitingFor = waitingFor;
            MethodBase? testMethod = new StackTrace().GetFrames().Select(frame => frame.GetMethod())
                .FirstOrDefault(method => method?.IsDefined(typeof(FactAttribute), inherit: true) == true);
            if (testMethod != null) name = $"{testMethod.DeclaringType?.Name}.{testMethod.Name}";
            string? directory = Environment.GetEnvironmentVariable("MEOWCHAN_COMPONENT_TRACE_DIR");
            if (!string.IsNullOrEmpty(directory))
                _tracePath = Path.Combine(directory, $"component-dispatcher-{Environment.ProcessId}.log");
            _name = name;
            _deadline = new();
            _thread = new Thread(() => Execute(test)) { IsBackground = true, Name = "Booru component dispatcher" };
        }

        internal CancellationToken Cancellation => _deadline.Token;
        internal CancellationToken CleanupDeadline => _cleanupDeadline.Token;

        internal void CheckDeadline(string? operation = null)
        {
            if (Cancellation.IsCancellationRequested) throw Timeout(operation);
        }

        private TimeoutException Timeout(string? operation = null) => new("The component dispatcher timed out waiting for "
            + (_waitingFor?.Invoke() ?? operation ?? "component work to finish") + ". " + Describe());

        // The watchdog reads only this snapshot and never calls into UI code or arbitrary diagnostics callbacks.
        private string Describe()
        {
            long started = Volatile.Read(ref _started);
            string elapsed = started == 0 ? string.Empty
                : $", elapsed {Stopwatch.GetElapsedTime(started).TotalSeconds:F1}s/{_timeout.TotalSeconds:F0}s";
            string phase = Volatile.Read(ref _phase);
            string? deadlinePhase = Volatile.Read(ref _phaseAtDeadline);
            string deadlineNote = deadlinePhase is not null && !string.Equals(deadlinePhase, phase, StringComparison.Ordinal)
                ? $" (deadline hit during: {deadlinePhase})"
                : string.Empty;
            string description = $"Component {_name}, owner thread {_thread.ManagedThreadId}{elapsed}, last phase: {phase}{deadlineNote}.";
            return Volatile.Read(ref _activeWait) is { } wait
                ? description + $" Pumping {wait.Label} ({wait.Task.Status})."
                : description;
        }

        private void CaptureDeadlinePhase() =>
            Interlocked.CompareExchange(ref _phaseAtDeadline, Volatile.Read(ref _phase), null);

        internal void Record(string phase)
        {
            if (Cancellation.IsCancellationRequested) CaptureDeadlinePhase();
            Volatile.Write(ref _phase, phase);
            if (_tracePath == null) return;
            string line = $"{DateTimeOffset.UtcNow:O} {_name} [thread {_thread.ManagedThreadId}] {phase}";
            try { File.AppendAllText(_tracePath, line + Environment.NewLine); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Losing the optional trace must not interrupt dispatcher cleanup.
            }
        }

        internal void Pump(Dispatcher owner, DispatcherFrame frame, Task task, string work)
        {
            var previous = _activeWait;
            Volatile.Write(ref _activeWait, new PendingWork(task, work));
            try
            {
                owner.PushFrame(frame);
                if (!task.IsCompleted)
                    Environment.FailFast($"The component work did not finish its cancellation cleanup. {Describe()} "
                        + $"Deadline canceled: {Cancellation.IsCancellationRequested}. "
                        + $"Cleanup deadline canceled: {CleanupDeadline.IsCancellationRequested}.");
            }
            finally
            {
                Record($"finished pumping {work} ({task.Status})");
                Volatile.Write(ref _activeWait, previous);
            }
        }

        internal void Run()
        {
            Volatile.Write(ref _started, Stopwatch.GetTimestamp());
            _deadlineSnapshot = _deadline.Token.Register(CaptureDeadlinePhase);
            _deadline.CancelAfter(_timeout);
            _cleanupDeadline.CancelAfter(_timeout + CleanupGrace);
            _thread.Start();
            if (!_thread.Join(_timeout + ShutdownGrace))
            {
                // VSTest executes this assembly in a separate testhost. If a callback refuses
                // to return, end that process before any test can inherit the live dispatcher.
                Environment.FailFast("The component dispatcher did not acknowledge cancellation and shut down. " + Describe());
            }
            _failure?.Throw();
        }

        private void Execute(Action test)
        {
            _current = this;
            try
            {
                Record("setting up owned dispatcher and Avalonia scopes");
                RunOnOwnedDispatcher(test);
                CheckDeadline();
            }
            catch (OperationCanceledException) when (Cancellation.IsCancellationRequested)
            {
                _failure = ExceptionDispatchInfo.Capture(Timeout());
            }
            catch (Exception exception) { _failure = ExceptionDispatchInfo.Capture(exception); }
            finally
            {
                Record(_failure == null ? "owner completed" : $"owner failed ({_failure.SourceException.GetType().Name})");
                _current = null;
            }
        }

        public void Dispose()
        {
            _deadlineSnapshot.Dispose();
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
        RunWithCleanup(() =>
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
                RecordPhase("running component test body");
                test();
            }, DispatcherPriority.Send);
        }, () =>
        {
            try
            {
                // Drain queued UI work after successful fixture disposal. On timeout, shutting
                // down cancels any remaining callbacks instead of re-entering the expired scope.
                try
                {
                    RecordPhase("preparing dispatcher shutdown");
                    CancellationToken cancellation = Current.Cancellation;
                    if (!cancellation.IsCancellationRequested)
                    {
                        RecordPhase("draining queued UI jobs before dispatcher shutdown");
                        RunJobsUntilCanceled(owner, DispatcherPriority.Background, cancellation);
                    }
                }
                finally
                {
                    RecordPhase("shutting down owned dispatcher");
                    // Avalonia's tray shutdown handler queries the application after the window fixture has disposed its scope.
                    if (Application.Current == null)
                        AvaloniaLocator.CurrentMutable.Bind<Application>().ToConstant(new Application());
                    owner.InvokeShutdown();
                }
            }
            finally
            {
                RecordPhase("restoring language and dispatcher globals");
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
        });
    }

    private static FieldInfo Field(Type type, string name) => type.GetField(name, StaticPrivate)
        ?? throw new MissingFieldException(type.FullName, name);
}
