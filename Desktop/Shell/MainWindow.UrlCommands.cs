using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private Window? _urlPreview;

    private sealed class ExternalUrlAdmission(string[] urls, CancellationToken token)
    {
        internal string[] Urls { get; } = urls;
        internal CancellationToken Token { get; } = token;
        internal UrlResult[] Results { get; } = new UrlResult[urls.Length];

        internal void Finish(UrlResult fallback)
        {
            for (int index = 0; index < Results.Length; index++)
                if (Results[index] == default) Results[index] = fallback;
        }
    }

    private static UrlResult ToUrlResult(AdmissionStatus? status) => status switch
    {
        AdmissionStatus.Added => UrlResult.Added,
        AdmissionStatus.AlreadyPresent => UrlResult.AlreadyPresent,
        AdmissionStatus.ArchiveOncePending => UrlResult.ArchiveOncePending,
        AdmissionStatus.Invalid => UrlResult.InvalidUrl,
        AdmissionStatus.Unsupported => UrlResult.Unsupported,
        _ => UrlResult.Failed
    };

    internal Task RunStartupUrlsAsync(StartupUrlRequest request) =>
        request.RunAsync(WaitForUrlStartupAsync(request.FirstCommand), commands => ProfileActivation.DispatchValidatedAsync(commands,
            _config.GetProfileUrlLimits(), CancellationToken.None, DispatchUrlCommandsAsync));

    private async Task<UrlResult?> WaitForUrlStartupAsync(UrlCommand? command)
    {
        if (DeclineBrowserLinks(command)) return UrlResult.BrowserLinksDisabled;
        await _restoreTask;
        await StartupProfileDecision;
        if (_firstRunSetupSettled != null) await _firstRunSetupSettled;
        UrlResult readiness = UrlReadiness();
        if (readiness == UrlResult.SetupRequired)
            ShowNotification(Texts.T("admission.results"), Texts.T("urlLaunch.setupRequired"), NotificationType.Warning,
                operation: "profile.activation.setup");
        return readiness == UrlResult.Ready ? null : readiness;
    }

    private UrlResult UrlReadiness()
    {
        if (_isClosing) return UrlResult.Canceled;
        if (_session.State == DesktopSessionState.RecoveryFailed) return UrlResult.StartupFailed;
        if (!_restoreCompleted || !StartupProfileDecision.IsCompleted) return UrlResult.Starting;
        if (_firstRunSetupSettled is { IsCompleted: false } || FirstRunSetupCoordinator.CanOffer(_config, _session.State))
            return UrlResult.SetupRequired;
        return _importing || WorkspaceCommandBusy || HasBlockingProfileDecision || HasVisibleShellDialog(_urlPreview) || HasBlockingPageDecision()
            ? UrlResult.Busy : UrlResult.Ready;
    }

    internal async Task<UrlResult[]> DispatchUrlCommandsAsync(UrlCommand[] commands, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        UrlResult readiness = UrlReadiness();
        if (commands.Length == 0) return [readiness];
        if (DeclineBrowserLinks(commands[0]))
            return ProfileActivation.Repeat(UrlResult.BrowserLinksDisabled, commands.Length);
        if (!_isClosing) RestoreFromReopen(activateVisible: true);
        if (readiness != UrlResult.Ready) return ProfileActivation.Repeat(readiness, commands.Length);

        var results = new UrlResult[commands.Length];
        var preview = new List<string>();
        _importing = true;
        try
        {
            UpdateInteractionState();
            for (int index = 0; index < commands.Length;)
            {
                token.ThrowIfCancellationRequested();
                if (_isClosing)
                {
                    Array.Fill(results, UrlResult.Canceled, index, results.Length - index);
                    break;
                }
                if (commands[index].Action == UrlAction.Open)
                {
                    string url = commands[index].Url;
                    try
                    {
                        if (await TryOpenUrlViewAsync(url, token)) results[index] = UrlResult.Opened;
                        else
                        {
                            preview.Add(url);
                            results[index] = UrlResult.Preview;
                        }
                    }
                    catch (DesktopSessionBusyException) { results[index] = UrlResult.Busy; }
                    catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                    {
                        results[index] = UrlResult.Failed;
                        ShowNotification(Texts.T("notification.error"), Texts.T("admission.failed"), NotificationType.Error,
                            operation: "profile.activation.open");
                    }
                    index++;
                    continue;
                }

                int end = index + 1;
                while (end < commands.Length && commands[end].Action == UrlAction.Add) end++;
                if (_selectedPage != WorkspacePage.Downloads && !NavigateWorkspaceCore(WorkspacePage.Downloads,
                    activateArchive: false, openDisabledBooru: false, rememberPage: false))
                {
                    Array.Fill(results, UrlResult.Busy, index, end - index);
                }
                else
                {
                    var external = new ExternalUrlAdmission(Array.ConvertAll(commands[index..end], command => command.Url), token);
                    await SubmitInputAsync(null, external: external);
                    external.Finish(_isClosing ? UrlResult.Canceled : UrlResult.Failed);
                    external.Results.CopyTo(results, index);
                }
                index = end;
            }
            token.ThrowIfCancellationRequested();
            if (preview.Count > 0 && !_isClosing) ShowUrlPreview(preview);
            else if (preview.Count > 0)
                for (int index = 0; index < results.Length; index++)
                    if (results[index] == UrlResult.Preview) results[index] = UrlResult.Canceled;
            return results;
        }
        finally
        {
            _importing = false;
            if (!_isClosing) UpdateInteractionState();
        }
    }

    private bool DeclineBrowserLinks(UrlCommand? command)
    {
        if (command == null || _config.ResolveBrowserLink(command)) return false;
        if (!_isClosing) RestoreFromReopen(activateVisible: true);
        ShowBrowserLinkError("urlLaunch.browserLinksDisabled");
        return true;
    }

    internal void ShowBrowserLinkError(string key)
    {
        if (!_isClosing)
            ShowNotification(Texts.T("settings.topic.browserLinks"), Texts.T(key), NotificationType.Warning,
                operation: "profile.activation.browserLink");
    }

    private async Task<bool> TryOpenUrlViewAsync(string url, CancellationToken token)
    {
        if (RecognizeBooruAddresses([url]).TryGetValue(0, out BooruSourceAddress? address))
        {
            BooruWorkbenchServices? services = _session.ActiveBooruServices.FirstOrDefault(source =>
                source.Search.ProviderId == address.SourceId && source.Content?.HasChoice == true);
            if (services == null || !CanOpenBooru ||
                !NavigateWorkspaceCore(WorkspacePage.Booru, activateArchive: false, openDisabledBooru: false, rememberPage: false) ||
                _booruPage is not { } page) return false;
            await page.SearchTabsReady.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (_isClosing || _selectedPage != WorkspacePage.Booru || !ReferenceEquals(_booruPage, page)) return false;
            return address.Kind == DanbooruAddressKind.Post
                ? page.View.TryPrepareExactInput(services.Search, BooruInputMode.Post, address.PostId!)
                : OpenBooruSearchDraft(page, address.PrefilledQuery(out _), services, address.IsSafebooru).Opened;
        }

        string? canonical = (await _session.ClassifyAdmissionAsync(url))?.Url;
        token.ThrowIfCancellationRequested();
        if (_isClosing || _largeReaderOpen || canonical == null ||
            _threadRows.Values.FirstOrDefault(row => string.Equals(row.Url, canonical, StringComparison.Ordinal)) is not { } thread ||
            NothingCaptured(thread)) return false;
        await OpenDownloadReaderAsync(thread.Snapshot.Id, origin: null);
        return _largeReaderOpen;
    }

    private void ShowUrlPreview(IReadOnlyList<string> urls)
    {
        _urlPreview?.Close();
        var text = new SelectableTextBlock
        {
            Text = string.Join(Environment.NewLine, urls),
            TextWrapping = TextWrapping.Wrap, Focusable = true, Margin = new Thickness(12)
        };
        Window preview = DialogWindow.Create(Texts.T("urlLaunch.preview"), DialogSize.S, modal: false, heightToContent: true);
        DialogWindow.Frame(preview, new ScrollViewer { Content = text }, modal: false);
        _urlPreview = preview;
        preview.Closed += (_, _) =>
        {
            if (ReferenceEquals(_urlPreview, preview)) _urlPreview = null;
        };
        preview.Show(this);
    }
}
