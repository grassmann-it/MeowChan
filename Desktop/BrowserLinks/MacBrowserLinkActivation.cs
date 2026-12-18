using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Serilog;

namespace MeowChan.Desktop;

internal sealed class MacBrowserLinkActivation
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly IActivatableLifetime _activatable;
    private readonly Queue<UrlCommand[]> _pending = new();
    private bool _draining;
    private bool _disposed;
    private int _pendingCount;

    internal MacBrowserLinkActivation(IClassicDesktopStyleApplicationLifetime desktop, IActivatableLifetime activatable)
    {
        _desktop = desktop;
        _activatable = activatable;
        _activatable.Activated += OnActivated;
        _desktop.Exit += OnExit;
    }

    internal bool HasPending => _pending.Count != 0;

    private void OnActivated(object? sender, ActivatedEventArgs args)
    {
        if (args is ProtocolActivatedEventArgs { Kind: ActivationKind.OpenUri } protocol &&
            UrlCommandParser.IsSchemeArgument(protocol.Uri.OriginalString))
        {
            string link = protocol.Uri.OriginalString;
            if (Dispatcher.UIThread.CheckAccess()) Receive(link);
            else Dispatcher.UIThread.Post(() => Receive(link));
        }
    }

    private void Receive(string link)
    {
        if (_disposed) return;
        // An empty batch represents an invalid scheme envelope, with no pending addresses.
        UrlCommandParser.TryParseLink(link, UrlCommandLimits.Maximum, out UrlCommand[] commands, out _);
        int cost = Math.Max(1, commands.Length);
        if (_pendingCount + cost > UrlCommandLimits.Maximum.Count)
        {
            if (_desktop.MainWindow is MainWindow main) main.ShowBrowserLinkError("urlLaunch.nativeRejected");
            return;
        }
        _pending.Enqueue(commands);
        _pendingCount += cost;
        if (_desktop.MainWindow is MainWindow window) StartDrain(window);
    }

    internal void StartDrain(MainWindow main)
    {
        if (_draining || !HasPending) return;
        _draining = true;
        OpenActions.Start(() => DrainAsync(main), "profile.activation.macos");
    }

    private async Task DrainAsync(MainWindow main)
    {
        try
        {
            while (ReferenceEquals(_desktop.MainWindow, main) && _pending.TryDequeue(out UrlCommand[]? commands))
            {
                _pendingCount -= Math.Max(1, commands.Length);
                if (commands.Length == 0) main.ShowBrowserLinkError("urlLaunch.nativeRejected");
                else
                {
                    await main.RunStartupUrlsAsync(new StartupUrlRequest(commands, results =>
                    {
                        if (Array.Exists(results, result => result is UrlResult.InvalidUrl or UrlResult.UrlTooLong or
                            UrlResult.TooManyUrls or UrlResult.Busy or UrlResult.Unavailable or UrlResult.Failed))
                            main.ShowBrowserLinkError("urlLaunch.nativeRejected");
                    }));
                }
            }
        }
        finally
        {
            _draining = false;
            if (_desktop.MainWindow is MainWindow next && next != main) StartDrain(next);
        }
    }

    internal async Task ForwardAsync(string owner)
    {
        while (_pending.TryDequeue(out UrlCommand[]? commands))
        {
            _pendingCount -= Math.Max(1, commands.Length);
            if (commands.Length == 0) continue;
            long started = Stopwatch.GetTimestamp();
            UrlResult[] results = await Task.Run(() =>
                ProfileActivation.ForwardAsync(owner, commands, Config.ReadProfileUrlLimits(owner), started, CancellationToken.None));
            Log.Debug("Forwarded macOS scheme activation with results {Results}.", results);
        }
    }

    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs args)
    {
        _activatable.Activated -= OnActivated;
        _desktop.Exit -= OnExit;
        _pending.Clear();
        _pendingCount = 0;
        _disposed = true;
    }
}
