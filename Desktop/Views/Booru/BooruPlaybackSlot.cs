using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.PluginHost.Http;

namespace MeowChan.Desktop.Booru;

internal enum BooruPlaybackPriority { Hover, Inline, Window }

internal readonly record struct BooruPlaybackOptions(long AutoplayBytes, ReaderInlineVideoOptions Video,
    long HoverPixels = 0, TimeSpan Dwell = default)
{
    internal static BooruPlaybackOptions From(Config? config) => new(
        (long)Math.Clamp(config?.BooruVideoAutoplayMaxMiB ?? Config.BooruVideoAutoplayMaxMiBDefault,
            Config.BooruVideoAutoplayMaxMiBMinimum, Config.BooruVideoAutoplayMaxMiBMaximum) * 1024 * 1024,
        (config is null ? ReaderInlineVideoOptions.Default : ReaderInlineVideoOptions.From(config)) with
        { Repeat = true, SidebarLoop = true });
}

/// <summary>Serializes the network and decoder lifetime of Booru playback across all result surfaces.</summary>
internal sealed class BooruPlaybackCoordinator
{
    internal static BooruPlaybackCoordinator Shared { get; } = new();

    private BooruPlaybackSlot? _owner;
    private Task _drain = Task.CompletedTask;
    private object? _retainedAfterFailure;

    internal Task? Claim(BooruPlaybackSlot slot)
    {
        if (_owner is { } owner)
        {
            if (slot.Priority == BooruPlaybackPriority.Hover || owner.Priority > slot.Priority) return null;
            owner.Retire();
        }
        _owner = slot;
        return _drain;
    }

    internal void Release(BooruPlaybackSlot slot, Task cleanup)
    {
        if (!ReferenceEquals(_owner, slot)) return;
        _owner = null;
        if (_drain.IsCompletedSuccessfully) _drain = cleanup;
        else if (!ReferenceEquals(_drain, cleanup)) _drain = Task.WhenAll(_drain, cleanup);
    }

    internal void RetainFailedCleanup(object owner) => _retainedAfterFailure ??= owner;

    internal bool IsBlocked => _retainedAfterFailure is not null || _drain.IsFaulted;
}

/// <summary>Owns one attempted playback of the selected target, including Dwell, HTTP and the verified file.</summary>
internal sealed class BooruPlaybackSlot : IDisposable
{
    private readonly Control _host;
    private readonly BooruPlaybackCoordinator _coordinator;
    private readonly Func<BooruResultTarget, long, bool, long?, CancellationToken, Task<BooruPlaybackDownload>> _load;
    private readonly Func<BooruResultTarget, bool> _isCurrent;
    private readonly Func<BooruPlaybackOptions> _options;
    private readonly Func<GalleryEntry, CancellationToken, Task<bool>> _open;
    private readonly Action _conceal;
    private readonly Func<Task> _release;
    private readonly Func<bool> _motionReduced;
    private BooruResultTarget? _target;
    private bool _exposed, _attempted, _manual, _disposed, _visible;
    private long? _length;
    private long _attemptedLimit;
    private BooruPlaybackStatus _status;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "The running operation releases its token source in RunAsync after the transfer and decoder retire.")]
    private Run? _run;
    private Task _cleanup = Task.CompletedTask;

    private sealed class Run : IDisposable
    {
        internal readonly CancellationTokenSource Stop = new();
        internal Task Completion = Task.CompletedTask;
        public void Dispose() => Stop.Dispose();
    }

    internal BooruPlaybackSlot(Control host, BooruPlaybackPriority priority,
        Func<BooruResultTarget, long, bool, long?, CancellationToken, Task<BooruPlaybackDownload>> load,
        Func<BooruResultTarget, bool> isCurrent, Func<BooruPlaybackOptions> options,
        Func<GalleryEntry, CancellationToken, Task<bool>> open, Action conceal, Func<Task> release,
        BooruPlaybackCoordinator? coordinator = null, Func<bool>? motionReduced = null)
    {
        _host = host;
        _coordinator = coordinator ?? BooruPlaybackCoordinator.Shared;
        Priority = priority;
        _load = load;
        _isCurrent = isCurrent;
        _options = options;
        _open = open;
        _conceal = conceal;
        _release = release;
        _motionReduced = motionReduced ?? (() => MotionPolicy.Reduced);
        if (priority != BooruPlaybackPriority.Hover)
        {
            PlayButton = new() { Name = "BooruPlayMedia", IsVisible = false,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(PlayButton, PlayButton.Name);
            PlayButton.Click += (_, _) => TryPlayManually();
        }
        host.AttachedToVisualTree += OnAttached;
        host.DetachedFromVisualTree += OnDetached;
        if (host.IsAttachedToVisualTree()) MotionPolicy.Changed += OnMotionChanged;
        _ = new VideoPlaybackHost(host, shown =>
        {
            _visible = shown;
            if (!shown) Reset();
            Refresh();
        });
    }

    internal BooruPlaybackPriority Priority { get; }
    internal Button? PlayButton { get; }
    internal Task Cleanup => _cleanup;
    internal bool IsCurrent() => !_disposed && _visible && _exposed && _target is { } target && _isCurrent(target);

    internal void Present(BooruResultTarget? target, bool exposed)
    {
        if (_disposed) return;
        if (target?.Post.Playback is null) target = null;
        if (target?.Revision != _target?.Revision || !ReferenceEquals(target?.Post, _target?.Post) || exposed != _exposed)
        {
            Reset();
            _target = target;
            _exposed = exposed;
        }
        Refresh();
    }

    internal void Refresh()
    {
        if (!IsCurrent())
        {
            Reset();
            UpdateButton();
            return;
        }
        if (_run is null && !_manual && _status == BooruPlaybackStatus.OverLimit
            && _options().AutoplayBytes != _attemptedLimit)
        {
            _attempted = false;
            _status = BooruPlaybackStatus.Unavailable;
            _length = null;
        }
        if (!_attempted && !_motionReduced()) Start(manual: false);
        UpdateButton();
    }

    internal bool TryPlayManually()
    {
        if (PlayButton?.IsEffectivelyVisible != true) return false;
        Start(manual: true);
        return true;
    }

    private void Start(bool manual)
    {
        if (_run is not null || !IsCurrent() || _coordinator.IsBlocked) return;
        _attempted = true;
        _manual = manual;
        Run run = _run = new();
        BooruResultTarget target = _target!;
        BooruPlaybackOptions options = _options();
        _attemptedLimit = options.AutoplayBytes;
        run.Completion = OpenActions.StartObserved(() => RunAsync(run, target, options, manual), "booru.playback");
        UpdateButton();
    }

    private async Task RunAsync(Run run, BooruResultTarget target, BooruPlaybackOptions options, bool manual)
    {
        CancellationToken token = run.Stop.Token;
        CancellationTokenRegistration revoked = default;
        BooruPlaybackFile? file = null;
        bool attemptedPlayer = false;
        try
        {
            await Task.Yield(); // Publish the retirement task before claiming ownership.
            if (options.Dwell > TimeSpan.Zero) await Task.Delay(options.Dwell, token);
            if (!IsCurrent() || token.IsCancellationRequested || _coordinator.IsBlocked
                || (Priority == BooruPlaybackPriority.Hover && !VideoPlaybackCoordinator.Shared.IsIdle)
                || _coordinator.Claim(this) is not { } drain) return;
            await drain.WaitAsync(token);
            if (!IsCurrent() || token.IsCancellationRequested || _coordinator.IsBlocked) return;
            long? confirmedLength = _length;
            BooruPlaybackDownload result = await Task.Run(() => _load(target, options.AutoplayBytes, manual, confirmedLength, token), token);
            file = result.File;
            if (!IsCurrent() || token.IsCancellationRequested || result.Access.IsCancellationRequested) return;
            _status = result.Status;
            _length = result.Length;
            if (file is null) return;
            revoked = result.Access.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_run, run)) Reset();
            }, DispatcherPriority.Send));
            if (result.Access.IsCancellationRequested) return;
            attemptedPlayer = true;
            bool opened = await _open(BooruPlaybackEntry.Create(target.Post, file), token);
            if (!IsCurrent() || token.IsCancellationRequested || result.Access.IsCancellationRequested) return;
            if (opened)
            {
                UpdateButton();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            else _status = BooruPlaybackStatus.Failed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (GifRetirementException failure)
        {
            _coordinator.RetainFailedCleanup(new object?[] { failure.Owner, file });
            file = null;
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (ReferenceEquals(_run, run)) _status = BooruPlaybackStatus.Failed;
            throw;
        }
        finally
        {
            revoked.Dispose();
            try
            {
                if (attemptedPlayer)
                {
                    try
                    {
                        _conceal();
                        await _release();
                    }
                    catch
                    {
                        _coordinator.RetainFailedCleanup(new object?[] { this, file });
                        throw;
                    }
                }
                file?.Dispose();
            }
            finally
            {
                if (ReferenceEquals(_run, run))
                {
                    _run = null;
                    _coordinator.Release(this, run.Completion);
                    UpdateButton();
                }
                run.Dispose();
            }
        }
    }

    internal Task Retire()
    {
        if (_run is not { } run) return _cleanup;
        _run = null;
        _cleanup = _cleanup.IsCompletedSuccessfully ? run.Completion : Task.WhenAll(_cleanup, run.Completion);
        _conceal();
        run.Stop.Cancel();
        _coordinator.Release(this, _cleanup);
        UpdateButton();
        return _cleanup;
    }

    internal void Fail()
    {
        _status = BooruPlaybackStatus.Failed;
        Retire();
    }

    private void Reset()
    {
        _attempted = _manual = false;
        _status = BooruPlaybackStatus.Unavailable;
        _length = null;
        Retire();
    }

    private void UpdateButton()
    {
        if (PlayButton is not { } button) return;
        button.IsVisible = _run is null && IsCurrent()
            && (_status is BooruPlaybackStatus.OverLimit or BooruPlaybackStatus.Failed || _motionReduced());
        if (!button.IsVisible) return;
        long? oversizedLength = _status == BooruPlaybackStatus.OverLimit ? _length
            : _target?.Post.Playback?.ExpectedSize is long expected && expected > _options().AutoplayBytes ? expected : null;
        string label = oversizedLength is { } bytes
            ? Texts.T("booru.playback.playSized", (bytes / (1024d * 1024)).ToString("0.#", Texts.Culture))
            : Texts.T("booru.playback.play");
        string help = _status == BooruPlaybackStatus.Failed ? Texts.T("booru.playback.failed") : label;
        button.Content = label;
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, help);
        ToolTip.SetTip(button, help);
    }

    private void OnMotionChanged(object? sender, EventArgs args)
    {
        if (_motionReduced() && !_manual) Reset();
        Refresh();
    }

    private void OnAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args) => MotionPolicy.Changed += OnMotionChanged;
    private void OnDetached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args) => MotionPolicy.Changed -= OnMotionChanged;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host.AttachedToVisualTree -= OnAttached;
        _host.DetachedFromVisualTree -= OnDetached;
        MotionPolicy.Changed -= OnMotionChanged;
        _target = null;
        Reset();
        UpdateButton();
    }
}
