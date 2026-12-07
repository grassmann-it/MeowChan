using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Screenshot fixture with the real window backdrop and ordinary themed, opaque content.</summary>
internal sealed class WindowMaterialDemo : Window
{
    private WindowMaterialPresentation? _material;
    private WindowMaterialPreferences _settings;
    private readonly Grid _root;
    private readonly Border _caption;
    private readonly Border _sidebar;
    private readonly Border _settingsHeader;
    private readonly Border _dock;
    private readonly Button _popupButton = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _popupLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly MenuItem _popupItem = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sidebarTitle = Heading();
    private readonly TextBlock _cardsTitle = Heading();
    private readonly TextBlock _listTitle = Heading();
    private readonly TextBlock _sidebarDownloads = new();
    private readonly TextBlock _sidebarArchive = new();
    private readonly TextBlock _downloadCard = Heading();
    private readonly TextBlock _archiveCard = Heading();
    private readonly ListBox _list = new();

    internal WindowMaterialDemo(WindowMaterialPreferences settings)
    {
        Width = 740;
        Height = 460;
        MinWidth = 460;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!TransparencyBackgroundFallbackProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        var sidebar = new Border
        {
            Padding = new Thickness(16), BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new StackPanel { Spacing = 12, Children = { _sidebarTitle, _sidebarDownloads, _sidebarArchive } },
        };
        sidebar.Classes.Add("shell-bar");
        var cards = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
        var archiveCard = Card(_archiveCard);
        Grid.SetColumn(archiveCard, 1);
        cards.Children.Add(Card(_downloadCard));
        cards.Children.Add(archiveCard);
        var examples = new ScrollViewer
        {
            [!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background"),
            Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = { _cardsTitle, cards, _listTitle, _list } },
        };
        _settingsHeader = new Border { Padding = new Thickness(16, 8), BorderThickness = new Thickness(0, 0, 0, 1), Child = _status };
        _settingsHeader.Classes.Add("shell-bar");
        var content = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { _settingsHeader, examples } };
        Grid.SetRow(examples, 1);
        _popupButton.Content = WorkspaceIcons.WithFlyoutChevron(_popupLabel);
        _popupButton.Flyout = new MenuFlyout { Items = { _popupItem } };
        _dock = new Border { Padding = new Thickness(12, 4), BorderThickness = new Thickness(0, 1, 0, 0), Child = _popupButton };
        _dock.Classes.Add("shell-bar");
        var page = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("*,Auto"), Children = { sidebar, content, _dock },
        };
        Grid.SetColumn(content, 1);
        Grid.SetRow(_dock, 1);
        Grid.SetColumnSpan(_dock, 2);
        Grid root = WindowChrome.Frame(this, page);
        Content = _root = root;
        var caption = (WindowChromeBar)root.Children[0];
        _caption = caption.MaterialFrame;
        _sidebar = sidebar;
        DialogEscape.Attach(this);
        Apply(settings);
        RefreshLabels();
    }

    private static TextBlock Heading() => new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };

    private static Border Card(Control child)
    {
        var card = new Border { Padding = new Thickness(16, 24), Child = child };
        card.Classes.Add("workspace-section");
        return card;
    }

    internal void Apply(WindowMaterialPreferences settings)
    {
        _settings = settings;
        if (settings.WantsBackdrop)
        {
            _material ??= new(this, _root, RefreshStatus,
                new(WindowMaterialZones.TitleBar, _caption), new(WindowMaterialZones.Navigation, _sidebar),
                new(WindowMaterialZones.Docks, _dock), new(WindowMaterialZones.SettingsAndAbout, _settingsHeader));
            var visible = WindowChrome.ShowsCaption(WindowChrome.Mode)
                ? WindowMaterialPreferences.AllZones : WindowMaterialPreferences.AllZones & ~WindowMaterialZones.TitleBar;
            _material.Update(settings, visible);
        }
        else ReleaseMaterial();
        RefreshStatus();
    }

    internal void RefreshLabels()
    {
        Title = Texts.T(WindowMaterialTexts.Prefix + "demo");
        _sidebarTitle.Text = Texts.T(WindowMaterialTexts.Prefix + "sidebar");
        _cardsTitle.Text = Texts.T(WindowMaterialTexts.Prefix + "cards");
        _listTitle.Text = Texts.T(WindowMaterialTexts.Prefix + "list");
        // The dock button opens an ordinary opaque menu over the material dock; popups never use material.
        _popupLabel.Text = WindowMaterialTexts.Zone(WindowMaterialZones.Docks);
        AutomationProperties.SetName(_popupButton, _popupLabel.Text);
        _popupItem.Header = Texts.T(WindowMaterialTexts.Prefix + "demo");
        _sidebarDownloads.Text = _downloadCard.Text = Texts.T("nav.downloads");
        _sidebarArchive.Text = _archiveCard.Text = Texts.T("nav.archive");
        _list.ItemsSource = new[] { Texts.T("nav.downloads"), Texts.T("nav.archive"), Texts.T("nav.settings") };
        _list.SelectedIndex = 1;
        RefreshStatus();
    }

    private void RefreshStatus() => _status.Text = WindowMaterialTexts.Status(_settings, _material?.State ?? WindowMaterialState.Opaque);

    private void ReleaseMaterial()
    {
        _material?.Dispose();
        _material = null;
    }

    protected override void OnClosed(EventArgs e)
    {
        ReleaseMaterial();
        base.OnClosed(e);
    }
}
