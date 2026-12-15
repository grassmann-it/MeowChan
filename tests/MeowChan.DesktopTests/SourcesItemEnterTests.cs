using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.PluginSdk;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

// P2-3 audit (goal delta 16 Nov 2026): the Sources page has the same shape as the media grid, a plain bubble KeyDown handler on a list whose own items may
// consume Enter first (Avalonia 12 ListBoxItem). The key is raised on the focused item, the route the keyboard takes: Enter on a watch row opens that watch
// (the button's action), Enter on a source card opens its details.
[Collection("Booru exact navigation")]
public sealed class SourcesItemEnterTests
{
    private const BindingFlags InstanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void EnterOnTheFocusedWatchRowOpensThatWatch() => Run(fixture =>
    {
        SelectingItemsControl watches = fixture.Page.FindControl<SelectingItemsControl>("SourceWatchesList")!;
        Assert.Equal(1, watches.ItemCount);
        watches.SelectedIndex = 0;

        fixture.Press(Container(watches, 0), Key.Enter);

        Assert.Equal(new DiagnosticTarget(DiagnosticTargetKind.Thread, 42), Assert.Single(fixture.OpenedWatches));
    });

    [Fact]
    public void EnterRaisedOnTheWatchListWithTheRowAsSourceStillOpensItBecauseTheListHandlerStays() => Run(fixture =>
    {
        SelectingItemsControl watches = fixture.Page.FindControl<SelectingItemsControl>("SourceWatchesList")!;
        watches.SelectedIndex = 0;

        watches.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = Container(watches, 0) });

        Assert.Single(fixture.OpenedWatches);
    });

    [Fact]
    public void EnterOnTheFocusedSourceCardOpensItsDetails() => Run(fixture =>
    {
        PluginSelectionList cards = fixture.Page.FindControl<PluginSelectionList>("SourceCards")!;
        Assert.Equal(2, cards.Matches.Count);
        FieldInfo showDetails = typeof(SourcesPage).GetField("_showDetails", InstanceNonPublic)!;
        cards.SelectId(cards.Matches[0].Id);
        showDetails.SetValue(fixture.Page, false);

        fixture.Press(Assert.IsType<ListBoxItem>(cards.ContainerFromIndex(cards.SelectedIndex)), Key.Enter);

        Assert.True((bool)showDetails.GetValue(fixture.Page)!, "Enter on the focused source card must open the details of the source.");
    });


    // Menu audit (16 Nov 2026): Avalonia 12's explicit ContextMenu.Open skips the menu's Opening event, which is where the card menu was composed,
    // so the keyboard route (the rebindable "Open context menu") showed an empty or stale menu. The entries are composed before it opens.
    [Fact]
    public void TheContextOpenKeyOnTheSelectedSourceCardComposesItsMenuBeforeOpening() => Run(fixture =>
    {
        PluginSelectionList cards = fixture.Page.FindControl<PluginSelectionList>("SourceCards")!;
        cards.SelectId(cards.Matches[0].Id);
        ListBoxItem card = Assert.IsType<ListBoxItem>(cards.ContainerFromIndex(cards.SelectedIndex));
        Assert.Null(card.ContextMenu);

        fixture.Press(card, Key.Apps);

        string[] tags = card.ContextMenu.Items.OfType<MenuItem>().Select(item => (string)item.Tag!).ToArray();
        Assert.Contains("sources.select", tags);
        Assert.Contains("location.open-source", tags);
    });

    [Fact]
    public void SelectSourceInACardMenuSelectsThatCardAndShowsItsDetails() => Run(fixture =>
    {
        PluginSelectionList cards = fixture.Page.FindControl<PluginSelectionList>("SourceCards")!;
        cards.SelectId(cards.Matches[0].Id);
        ListBoxItem other = Assert.IsType<ListBoxItem>(cards.ContainerFromIndex(cards.ItemCount - 1));
        FieldInfo showDetails = typeof(SourcesPage).GetField("_showDetails", InstanceNonPublic)!;
        showDetails.SetValue(fixture.Page, false);

        MenuItem select = fixture.CardMenuItem(other, "sources.select");
        Assert.True(select.IsEnabled);
        select.Command!.Execute(null);

        Assert.Equal((other.DataContext as PluginListRow)?.Id, cards.Current?.Id);
        Assert.True((bool)showDetails.GetValue(fixture.Page)!);
    });

    [Fact]
    public void OpenSourceAndSelectStayAvailableWhenNoSessionIsConnectedWhileRulesAndDiagnosticsAreNot() => Run(fixture =>
    {
        PluginSelectionList cards = fixture.Page.FindControl<PluginSelectionList>("SourceCards")!;
        cards.SelectId(cards.Matches[0].Id);
        ListBoxItem card = Assert.IsType<ListBoxItem>(cards.ContainerFromIndex(cards.SelectedIndex));
        MenuItem previousRules = fixture.CardMenuItem(card, "rules.edit-scope");
        Assert.True(previousRules.IsEnabled);

        fixture.Refresh(available: false);
        card = Assert.IsType<ListBoxItem>(cards.ContainerFromIndex(cards.SelectedIndex));
        Assert.True(fixture.CardMenuItem(card, "location.open-source").IsEnabled);
        Assert.True(fixture.CardMenuItem(card, "sources.select").IsEnabled);
        Assert.False(fixture.CardMenuItem(card, "rules.edit-scope").IsEnabled);
        Assert.False(fixture.CardMenuItem(card, "navigation.diagnostics").IsEnabled);
        Assert.False(fixture.Page.FindControl<Button>("SourceRulesButton")!.IsEnabled);
        var previousCommand = previousRules.Command!;
        Assert.False(previousCommand.CanExecute(previousRules.CommandParameter));
        previousCommand.Execute(previousRules.CommandParameter);
        Assert.Empty(fixture.OpenedRuleScopes);

        fixture.Refresh(available: true);
        card = Assert.IsType<ListBoxItem>(cards.ContainerFromIndex(cards.SelectedIndex));
        MenuItem rules = fixture.CardMenuItem(card, "rules.edit-scope");
        Assert.True(rules.IsEnabled);
        rules.Command!.Execute(rules.CommandParameter);
        Assert.Equal(Assert.IsType<PluginListRow>(card.DataContext).Id, Assert.Single(fixture.OpenedRuleScopes));
    });

    [Fact]
    public void ReadableStartupRulesAllowSourceDraftsBeforeTheSessionIsReady() => Run(fixture =>
    {
        fixture.Page.SetEarlySourcesState(rulesReadable: true, pluginsReady: false, sessionReady: false, chanSourcesUnreadable: false);
        PluginSelectionList cards = fixture.Page.FindControl<PluginSelectionList>("SourceCards")!;
        ListBoxItem card = Assert.IsType<ListBoxItem>(cards.ContainerFromIndex(cards.SelectedIndex));
        MenuItem rules = fixture.CardMenuItem(card, "rules.edit-scope");
        Assert.True(rules.IsEnabled);
        rules.Command!.Execute(rules.CommandParameter);
        Assert.Equal("4chan", Assert.Single(fixture.OpenedRuleScopes));
        Assert.False(fixture.CardMenuItem(card, "navigation.diagnostics").IsEnabled);
    }, available: false);

    [Fact]
    public void TheContextOpenKeyOnTheFocusedWatchRowComposesAndOpensItsMenu() => Run(fixture =>
    {
        SelectingItemsControl watches = fixture.Page.FindControl<SelectingItemsControl>("SourceWatchesList")!;
        watches.SelectedIndex = 0;
        Assert.Equal(0, watches.ContextMenu!.ItemCount);

        fixture.Press(Container(watches, 0), Key.Apps);

        Assert.Contains("watch.show-in-downloads", watches.ContextMenu.Items.OfType<MenuItem>().Select(item => (string)item.Tag!));
    });

    // S3 P2-4: the page had no key context. A saved archive command on the Menu key made "Open context menu" give way in the archive only, but the
    // page asked without a context and so counted it as given away here too: the menu key on a watch row did nothing. The page's host keeps it here.
    [Fact]
    public void TheMenuKeyStillOpensTheWatchRowsMenuAfterASavedArchiveCommandTookItInTheArchive() => Run(fixture =>
    {
        try
        {
            MeowChan.Desktop.Commands.ShortcutService.Publish(new MeowChan.Desktop.Commands.ShortcutBindingsSection()
                .Set("archive.refresh", [MeowChan.Desktop.Commands.ShortcutGesture.Parse("Apps")]));
            SelectingItemsControl watches = fixture.Page.FindControl<SelectingItemsControl>("SourceWatchesList")!;
            watches.SelectedIndex = 0;
            Assert.Equal(0, watches.ContextMenu!.ItemCount);

            // The page's KeyContextHost (SourcesPage.axaml.cs) sits on the page root; this fixture has no template, so the lists are not visual
            // descendants of the page and its tunnel handler never sees the key. The scope is entered here as the host does (the host itself: KeyContextHostTests).
            using (MeowChan.Desktop.Commands.EffectiveShortcutBindings.EnterKeyContext("sources"))
                fixture.Press(Container(watches, 0), Key.Apps);

            Assert.Contains("watch.show-in-downloads", watches.ContextMenu.Items.OfType<MenuItem>().Select(item => (string)item.Tag!));
        }
        finally { MeowChan.Desktop.Commands.ShortcutService.Publish(new MeowChan.Desktop.Commands.ShortcutBindingsSection()); }
    });

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void ASiteSwitchThatCannotBeSavedShowsTheSaveFailureInsteadOfCrashing(Type failure) => Run(fixture =>
    {
        fixture.Page.SetSourceSiteEnabled = (_, _) => throw (Exception)Activator.CreateInstance(failure)!;
        Type toggle = typeof(SourcesPage).GetNestedType("SiteToggle", InstanceNonPublic)!;
        Button button = new() { Tag = Activator.CreateInstance(toggle, "4chan", true) };

        typeof(SourcesPage).GetMethod("OnSourcePluginEnabledClick", InstanceNonPublic)!.Invoke(fixture.Page, [button, new RoutedEventArgs()]);
        for (int attempt = 0; attempt < 50; attempt++) Dispatcher.UIThread.RunJobs();

        Assert.False(fixture.Page.IsBusy);
        Assert.Equal(Texts.T("sources.site.saveFailed"), fixture.Page.FindControl<TextBlock>("SourcesActionError")!.Text);
    });

    private static Control Container(SelectingItemsControl list, int index) => list.ContainerFromIndex(index)
        ?? throw new InvalidOperationException("The row " + index + " has no container.");

    private static void Run(Action<Fixture> test, bool available = true) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<Avalonia.Platform.ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        using Fixture fixture = new(available);
        test(fixture);
    });

    private sealed class Fixture : IDisposable
    {
        private readonly Root _root = new();
        private readonly DesktopSessionView _view;

        internal SourcesPage Page { get; }
        internal List<DiagnosticTarget> OpenedWatches { get; } = new();
        internal List<string> OpenedRuleScopes { get; } = new();

        internal Fixture(bool available)
        {
            Texts.Initialize(); Texts.SetLanguage("en");
            Page = new SourcesPage(target => { OpenedWatches.Add(target); return true; }, OpenedRuleScopes.Add, _ => { }, () => { }, () => { });
            // No theme and no layout pass: the two lists get the bare presenter of the product's theme, and their containers are the sources of the key.
            foreach (string name in new[] { "SourceWatchesList", "SourceCards" })
            {
                SelectingItemsControl list = Page.FindControl<SelectingItemsControl>(name)!;
                list.ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel());
                list.Template = new FuncControlTemplate<SelectingItemsControl>((_, scope) =>
                {
                    ItemsPresenter presenter = new() { Name = "PART_ItemsPresenter", ItemsPanel = list.ItemsPanel };
                    presenter.RegisterInNameScope(scope);
                    return presenter;
                });
            }
            _root.Child = Page;
            DesktopThreadEntry thread = new(42, new ThreadSnapshot(new ResourceId("4chan", "g", "123"),
                "https://boards.4chan.org/g/thread/123", "Thread", "/media/123", ThreadActivity.Checking, ThreadSourceState.Active,
                new RequestPolicyProgress(RequestPolicyPhase.Sending, TimeSpan.Zero, 0), 3, 0,
                new Dictionary<string, FailureInfo>(), null, new DownloadCounts(0, 0)), "4chan", "g");
            _view = new([thread], [], [], DesktopSessionState.Ready, null);
            Refresh(available);
            Page.SelectSource("4chan");
            foreach (SelectingItemsControl list in new[] { Page.FindControl<SelectingItemsControl>("SourceWatchesList")!, Page.FindControl<SelectingItemsControl>("SourceCards")! })
            {
                list.ApplyTemplate();
                foreach (ItemsPresenter presenter in list.GetVisualDescendants().OfType<ItemsPresenter>()) presenter.ApplyTemplate();
            }
        }

        internal void Refresh(bool available) => Page.Refresh([Provider("4chan"), Provider("8kun")], _view, available);

        /// <summary>Composes the menu of <paramref name="card"/> the way its Opening does and returns the entry for <paramref name="commandId"/>.</summary>
        internal MenuItem CardMenuItem(ListBoxItem card, string commandId)
        {
            var row = Assert.IsType<PluginListRow>(card.DataContext);
            card.ContextMenu = MeowChan.Desktop.Controls.ContextMenuBuilder.Empty();
            Assert.True((bool)typeof(SourcesPage).GetMethod("BuildSourceContextMenu", InstanceNonPublic)!.Invoke(Page, [card, row.Id])!);
            return card.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, commandId));
        }

        internal void Press(Control source, Key key)
        {
            source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = source });
            for (int attempt = 0; attempt < 50; attempt++) Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            _root.Child = null;
            Page.EndLifetime();
        }

        private static ProviderDescriptor Provider(string id) => new(id, id,
            new Uri("https://" + (id == "4chan" ? "boards.4chan.org" : "8kun.top")),
            ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog, Array.Empty<string>(), null, false);

        private sealed class Root : Decorator, ILogicalRoot;
    }
}
