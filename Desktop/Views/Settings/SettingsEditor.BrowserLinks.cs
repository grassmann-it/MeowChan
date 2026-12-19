using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class SettingsEditor
{
    private readonly IBrowserLinkRegistration? _browserLinkRegistration;
    private BrowserLinkRegistrationStatus _browserLinkStatus = new(BrowserLinkRegistrationState.Unavailable);
    private bool _acceptBrowserLinks = Config.AcceptBrowserLinksDefault;
    private bool _browserLinkRegistrationBusy;
    private bool _browserLinkRegistrationFailed;

    public bool AcceptBrowserLinks
    {
        get => _acceptBrowserLinks;
        set => SetField(ref _acceptBrowserLinks, value, nameof(AcceptBrowserLinks));
    }

    public string BrowserLinksHeading => Texts.T("settings.topic.browserLinks");
    public string AcceptBrowserLinksLabel => Texts.T("settings.browserLinks.accept");
    public string AcceptBrowserLinksHint => Texts.T("settings.browserLinks.acceptHint");
    public string RegisterBrowserLinkLabel => Texts.T("settings.browserLinks.register");
    public string RemoveBrowserLinkLabel => Texts.T("settings.browserLinks.remove");
    public bool ShowBrowserLinkActions => _browserLinkRegistration?.CanRegister == true;
    public bool CanRegisterBrowserLinks => ShowBrowserLinkActions && !_browserLinkRegistrationBusy &&
        !BrowserSchemesChanged && _config.ActiveBrowserSchemes().Length != 0 &&
        _browserLinkStatus.State != BrowserLinkRegistrationState.Registered;
    public bool CanRemoveBrowserLinks => !_browserLinkRegistrationBusy && _browserLinkStatus.CanRemove;

    public string BrowserLinkStatusText => Texts.T(BrowserSchemesChanged ? "settings.browserLinks.saveFirst"
        : _browserLinkRegistrationFailed ? "settings.browserLinks.changeFailed"
        : _browserLinkRegistrationBusy ? "settings.browserLinks.checking"
        : _browserLinkStatus.State switch
        {
            BrowserLinkRegistrationState.Registered => "settings.browserLinks.registered",
            BrowserLinkRegistrationState.OtherPath => "settings.browserLinks.otherPath",
            BrowserLinkRegistrationState.NotRegistered => "settings.browserLinks.notRegistered",
            _ => "settings.browserLinks.unavailable"
        });

    private void RefreshBrowserLinkLabels()
    {
        UpdateBrowserSchemeLabels();
        Raise([nameof(BrowserLinksHeading), nameof(AcceptBrowserLinksLabel), nameof(AcceptBrowserLinksHint),
            nameof(RegisterBrowserLinkLabel), nameof(RemoveBrowserLinkLabel), nameof(BrowserLinkStatusText)]);
    }

    private void OnRegisterBrowserLinks(object? sender, RoutedEventArgs args)
    {
        if (!CanRegisterBrowserLinks) return;
        string[] schemes = _config.ActiveBrowserSchemes();
        OpenActions.Start(() => RefreshBrowserLinkRegistrationAsync(registration => registration.Register(schemes)), "browser-links.register");
    }

    private void OnRemoveBrowserLinks(object? sender, RoutedEventArgs args) =>
        OpenActions.Start(() => RefreshBrowserLinkRegistrationAsync(static registration => registration.Remove()), "browser-links.remove");

    private async Task RefreshBrowserLinkRegistrationAsync(Action<IBrowserLinkRegistration>? change = null)
    {
        if (_browserLinkRegistration is not { } registration || _browserLinkRegistrationBusy) return;
        _browserLinkRegistrationBusy = true;
        _browserLinkRegistrationFailed = false;
        RaiseBrowserLinkRegistration();
        try
        {
            if (change != null) await Task.Run(() => BrowserLinkRegistration.Change(registration, change));
        }
        catch (Exception error) when (IsBrowserLinkRegistrationError(error))
        {
            _browserLinkRegistrationFailed = true;
            Log.Warning(error, "Could not change the browser link registration.");
        }

        try
        {
            // Saving a draft can change the set during an outstanding status check.
            string[] schemes;
            do
            {
                schemes = _config.ActiveBrowserSchemes(!OperatingSystem.IsMacOS());
                _browserLinkStatus = await Task.Run(() => registration.Read(schemes));
            }
            while (!_isClosed && !schemes.SequenceEqual(_config.ActiveBrowserSchemes(!OperatingSystem.IsMacOS())));
        }
        catch (Exception error) when (IsBrowserLinkRegistrationError(error))
        {
            _browserLinkStatus = new(BrowserLinkRegistrationState.Unavailable, _browserLinkStatus.CanRemove);
            Log.Debug(error, "Could not read the browser link registration.");
        }
        finally
        {
            _browserLinkRegistrationBusy = false;
            if (!_isClosed) RaiseBrowserLinkRegistration();
        }
    }

    private static bool IsBrowserLinkRegistrationError(Exception error) => error is IOException or UnauthorizedAccessException
        or Win32Exception or InvalidOperationException or NotSupportedException or System.Security.SecurityException
        or DllNotFoundException or EntryPointNotFoundException;

    private void RaiseBrowserLinkRegistration() =>
        Raise([nameof(BrowserLinkStatusText), nameof(CanRegisterBrowserLinks), nameof(CanRemoveBrowserLinks)]);
}
