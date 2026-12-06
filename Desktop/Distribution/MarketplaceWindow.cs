using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Contracts;

namespace MeowChan.Desktop.Distribution;

internal sealed class MarketplaceWindow : Window
{
    private readonly MarketplaceSession _session;
    private readonly CancellationToken _lifetime;
    private readonly ListBox _list = new() { Name = "MarketplaceEntries" };
    private readonly Button _load = new() { Name = "MarketplaceLoad" };
    private readonly Button _install = new() { Name = "MarketplaceInstall", Classes = { "primary" } };
    private readonly Button _cancel = new() { Name = "MarketplaceCancel" };
    private readonly Button _close = new() { Name = "MarketplaceClose" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MarketplaceEmpty", string.Empty, sentenceName: "MarketplaceEmptyText");
    private MarketplaceCatalog _catalog = new([], 0);
    private CancellationTokenSource? _operation;
    private string? _statusKey;
    private bool _closed;

    internal MarketplaceWindow(MarketplaceSession session, CancellationToken lifetime)
    {
        _session = session;
        _lifetime = lifetime;
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_status, "marketplace.status");
        _list.ItemTemplate = new FuncDataTemplate<MarketplaceItem>((item, _) => item is null ? null : Row(item));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        Grid body = new() { Children = { _list, _empty } };
        // Reload manages the catalog, so it stands at the left edge; the body gets the frame's bottom inset.
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body),
            DialogFooter.Build(_install, [_close, _cancel], _status, statusAbove: true, leading: [_load]), fillBody: true), modal: true);
        DialogEscape.Attach(this, () =>
        {
            if (_operation is not { } operation) return false;
            operation.Cancel();
            return true;
        });
        _list.SelectionChanged += (_, _) => Render();
        _load.Click += async (_, _) => await LoadAsync();
        _install.Click += async (_, _) => await InstallAsync();
        _cancel.Click += (_, _) => _operation?.Cancel();
        _close.Click += (_, _) => Close();
        Opened += async (_, _) => await ReadAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _operation?.Cancel();
            Texts.Changed -= LanguageChanged;
        };
        Texts.Changed += LanguageChanged;
        Render();
    }

    internal Task ReadAsync() => RunAsync(null, async token => ShowCatalog(await _session.ReadCatalogAsync(token)));
    internal Task LoadAsync() => RunAsync("marketplace.loading", async token => ShowCatalog(await _session.LoadCatalogAsync(token)));

    private async Task InstallAsync()
    {
        if (_list.SelectedItem is not MarketplaceItem item) return;
        await RunAsync("marketplace.installing", async token =>
        {
            MarketplaceInstallResult result = await _session.InstallAsync(item.Entry, ConfirmAsync, token);
            if (result != MarketplaceInstallResult.Declined)
                ShowCatalog(await _session.ReadCatalogAsync(token));
            _statusKey = result switch
            {
                MarketplaceInstallResult.PluginInstalled => item.Availability == MarketplaceAvailability.Update
                    ? "marketplace.pluginUpdated" : "marketplace.pluginInstalled",
                MarketplaceInstallResult.PluginRegistered => item.Availability == MarketplaceAvailability.Update
                    ? "marketplace.pluginSelect" : "marketplace.pluginReady",
                MarketplaceInstallResult.ModelInstalled => "marketplace.modelInstalled",
                _ => "marketplace.declined"
            };
        });
    }

    private async Task<bool> ConfirmAsync(MarketplaceItem item, CancellationToken token)
    {
        // The download and profile reads use worker threads. Avalonia owns the prompt and its focus.
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_closed || token.IsCancellationRequested) return false;
            MarketplaceEntry entry = item.Entry;
            string text = entry.Kind == MarketplaceKind.Plugin ? Texts.T("marketplace.consentPlugin") : Texts.T("marketplace.consentModel");
            string urls = string.Join(", ", entry.Files.Select(file => file.Url.IdnHost).Distinct(StringComparer.OrdinalIgnoreCase));
            DialogPrompt.Parts prompt = DialogPrompt.Build(Texts.T("marketplace.confirm"), entry.Name + "\n" + Details(item) +
                "\n\n" + Texts.T("marketplace.downloadHosts", urls) + "\n\n" + text,
                Texts.T(item.Availability == MarketplaceAvailability.Update ? "marketplace.update" : "marketplace.install"),
                Texts.T("action.cancel"), entry.Kind == MarketplaceKind.Plugin, "marketplace.consent");
            using CancellationTokenRegistration registration = token.Register(() =>
                Dispatcher.UIThread.Post(() => { if (prompt.Window.IsVisible) prompt.Window.Close(false); }));
            return await prompt.Window.ShowDialog<bool>(this);
        });
    }

    private void ShowCatalog(MarketplaceCatalog catalog)
    {
        if (_closed) return;
        MarketplaceEntry? selected = (_list.SelectedItem as MarketplaceItem)?.Entry;
        _catalog = catalog;
        _list.ItemsSource = catalog.Items;
        _list.SelectedItem = selected is null ? catalog.Items.FirstOrDefault() :
            catalog.Items.FirstOrDefault(item => item.Entry.Repository == selected.Repository &&
                item.Entry.Id == selected.Id && item.Entry.Kind == selected.Kind) ?? catalog.Items.FirstOrDefault();
        _statusKey = catalog.FailedSources > 0 ? "marketplace.catalogError" : null;
    }

    private async Task RunAsync(string? activity, Func<CancellationToken, Task> work)
    {
        if (_closed || _operation != null) return;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _operation = operation;
        _statusKey = activity;
        Render();
        try { await work(operation.Token); }
        catch (OperationCanceledException)
        {
            _statusKey = operation.IsCancellationRequested ? "marketplace.declined" :
                activity == "marketplace.installing" ? "marketplace.installError" : "marketplace.catalogError";
        }
        catch (Exception error) when (MarketplaceStore.IsDataError(error) || error is HttpRequestException
            or InvalidOperationException or PluginWorkerException)
        {
            _statusKey = activity == "marketplace.installing" ? "marketplace.installError" : "marketplace.catalogError";
        }
        finally
        {
            _operation = null;
            Render();
        }
    }

    private void LanguageChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        MarketplaceItem? selected = _list.SelectedItem as MarketplaceItem;
        _list.ItemsSource = null;
        _list.ItemsSource = _catalog.Items;
        _list.SelectedItem = selected;
        Render();
    });

    private void Render()
    {
        if (_closed) return;
        Title = Texts.T("marketplace.title");
        TextButton(_load, "marketplace.load");
        TextButton(_close, "action.close");
        TextButton(_cancel, "plugins.cancel");
        MarketplaceItem? item = _list.SelectedItem as MarketplaceItem;
        TextButton(_install, item?.Availability == MarketplaceAvailability.Update ? "marketplace.update" : "marketplace.install");
        AutomationProperties.SetHelpText(_install, item is null ? string.Empty : Texts.T(AvailabilityKey(item)));
        _load.IsEnabled = _operation == null;
        _install.IsEnabled = _operation == null && item?.Availability is MarketplaceAvailability.Install or MarketplaceAvailability.Update;
        _cancel.IsVisible = _operation != null;
        _list.IsVisible = _catalog.Items.Length != 0;
        AutomationProperties.SetName(_list, Texts.T("marketplace.title"));
        _empty.IsVisible = !_list.IsVisible;
        _empty.Show(Texts.T("marketplace.empty"));
        _status.Text = _statusKey is null ? string.Empty : Texts.T(_statusKey);
        _status.IsVisible = _statusKey != null;
    }

    internal static void TextButton(Button button, string key)
    {
        string text = Texts.T(key);
        button.Content = text;
        AutomationProperties.SetName(button, text);
    }

    private static Control Row(MarketplaceItem item)
    {
        MarketplaceEntry entry = item.Entry;
        return new StackPanel
        {
            Spacing = 4, Margin = new Thickness(4),
            Children =
            {
                new TextBlock { Text = entry.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = entry.Description, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Details(item), TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } }
            }
        };
    }

    private static string Details(MarketplaceItem item)
    {
        MarketplaceEntry entry = item.Entry;
        string classification = Texts.T(entry.Official ? "marketplace.official" : "marketplace.community");
        return string.Join('\n',
            Texts.T(entry.Kind == MarketplaceKind.Plugin ? "marketplace.plugin" : "marketplace.model") + " · " + entry.Publisher + " · " + classification,
            Texts.T("marketplace.versions", entry.Version, item.InstalledVersion ?? "—") + " · " + SizeText.Format(entry.Bytes),
            Texts.T(AvailabilityKey(item)) + " · " + Texts.T("marketplace.requires", entry.MinAppVersion, entry.MinSdkVersion, string.Join(", ", entry.Rids)),
            Licenses(entry.Licenses), entry.Repository.AbsoluteUri);
    }

    private static string Licenses(MarketplaceLicenses licenses) => string.Join(" · ", new[]
    {
        licenses.Code is { } code ? Texts.T("marketplace.code", code) : null,
        licenses.Runtime is { } runtime ? Texts.T("marketplace.runtime", runtime) : null,
        licenses.Weights is { } weights ? Texts.T("marketplace.weights", weights) : null
    }.OfType<string>());

    private static string AvailabilityKey(MarketplaceItem item) => item.Availability switch
    {
        MarketplaceAvailability.Incompatible => "marketplace.incompatible",
        MarketplaceAvailability.Conflict => "marketplace.conflict",
        _ => "marketplace.compatible"
    };
}
