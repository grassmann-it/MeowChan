using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;
using MeowChan.Rules;
using MeowChan.Storage;
using MeowChan.Tags;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class WorkspacePopupToggleTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("SourcesMoreButton")]
    [InlineData("DiagnosticMoreButton")]
    [InlineData("SettingsMoreButton")]
    [InlineData("PluginsMoreButton")]
    public void WorkspaceMoreSupportsItsKeyboardRouteAndClosesOnTheSecondPointerClickAndEscape(string id) => OnUi(async () =>
    {
        using TempDirectory? temp = id == "PluginsMoreButton" ? new() : null;
        await using RulesPage rules = new() { IsAvailable = true };
        using DiagnosticsPage diagnostics = new();
        SettingsEditor settings = new(new Config());
        using PluginsPage plugins = new();
        List<string> openedSourceRules = [];
        SourcesPage sources = new(_ => false, openedSourceRules.Add, _ => { }, () => { }, () => { });
        const string sourceId = "keyboard-fixture";
        ProviderDescriptor source = new(sourceId, "Keyboard fixture source", new Uri("https://keyboard.example.test/"),
            ProviderCapabilities.ThreadWatch, ["keyboard.example.test"], null, true);
        sources.Refresh([source], new DesktopSessionView([], [], [], DesktopSessionState.Ready, null), true);
        sources.ApplyWorkView(WorkView.Barebones, true);
        sources.SelectSource(sourceId);
        rules.ApplyWorkView(WorkView.Barebones, true);
        rules.EditScope(MediaRuleScope.Global);
        diagnostics.ApplyWorkView(WorkView.Barebones);
        plugins.ApplyWorkView(WorkView.Barebones, true);
        if (temp != null) plugins.Attach(await TwoSourcePluginAsync(temp.Path));
        Control page = id switch
        {
            "RulesMoreButton" => rules,
            "SourcesMoreButton" => sources,
            "DiagnosticMoreButton" => diagnostics,
            "SettingsMoreButton" => settings,
            _ => plugins
        };
        Window window = Show(page);
        try
        {
            Button opener = Find<Button>(window, id);
            VerifyPopup(window, opener, () => MenuFor(window, opener) != null, focusable: true);

            Assert.True(opener.IsTabStop && opener.Focus(NavigationMethod.Tab));
            PressAtFocus(window, Key.Space);
            ContextMenu menu = Assert.IsType<ContextMenu>(MenuFor(window, opener));
            Assert.True(menu.IsOpen);
            if (id == "PluginsMoreButton")
            {
                Assert.False(plugins.FindControl<Button>("PluginsRefresh")!.IsEffectivelyVisible);
                Assert.False(plugins.FindControl<Button>("PluginsFolder")!.IsEffectivelyVisible);
                const string repairId = "plugins.repair.review";
                string[] commands = ["plugins.list.filter", "plugins.list.selection", "plugins.refresh", "plugins.folder"];
                Assert.Equal(commands.Append(repairId), menu.Items.OfType<MenuItem>().Select(item => AutomationProperties.GetAutomationId(item)));
                foreach (string command in commands)
                {
                    MenuItem item = Find<MenuItem>(menu, command);
                    Assert.True(item.IsEffectivelyVisible);
                    Assert.Equal(CommandCatalog.Get(command).Icon, MenuIcons.KeyOf(item));
                }
                MenuItem repair = Find<MenuItem>(menu, repairId);
                Assert.True(repair.IsEffectivelyVisible && repair.IsEffectivelyEnabled);
                Control icon = Assert.IsAssignableFrom<Control>(repair.Icon);
                Assert.True(icon.IsAttachedToVisualTree() && icon.IsEffectivelyVisible);
                Assert.Equal("check", MenuIcons.KeyOf(icon));
                Assert.True(repair.Focus(NavigationMethod.Directional));
                PressAtFocus(window, Key.Enter);
                Assert.False(menu.IsOpen);
                await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible), "the bundled repair review");
                Window review = Assert.Single(window.OwnedWindows, dialog => dialog.IsVisible);
                Assert.Equal(Texts.T(repairId), review.Title);
                review.Close();
                await BooruTestSupport.WaitAsync(() => !plugins.IsBusy, "the plugin page after closing the repair review");
            }
            else if (id == "DiagnosticMoreButton")
            {
                MenuItem[] actions = menu.GetVisualDescendants().OfType<MenuItem>()
                    .Where(item => item.IsEffectivelyVisible).ToArray();
                Assert.Collection(actions,
                    item => Assert.Equal("diagnostics.copy", CommandBindings.ActionId(item)),
                    item => Assert.Equal("diagnostics.retry-filtered", CommandBindings.ActionId(item)));
                // There is no selected diagnostic or retryable target in this fixture.
                Assert.All(actions, item => Assert.False(item.IsEffectivelyEnabled));
            }
            else if (id == "SettingsMoreButton")
            {
                Assert.True(Find<MenuItem>(menu, "settings.transfer.export").IsFocused);
            }
            else
            {
                MenuItem item = Find<MenuItem>(menu, "rules.edit-scope");
                Assert.True(item.Focus(NavigationMethod.Directional));
                PressAtFocus(window, Key.Enter);
                Assert.Equal(sourceId, Assert.Single(openedSourceRules));
            }
            if (menu.IsOpen) PressAtFocus(window, Key.Escape);
            Assert.False(menu.IsOpen);
        }
        finally
        {
            window.Close();
            diagnostics.EndLifetime();
            sources.EndLifetime();
            settings.EndLifetime();
        }
    });

    [Fact]
    public void CompactPluginsMenuKeepsFilterChoicesAndSelectionAcrossResize() => OnUi(() =>
    {
        using PluginsPage page = new();
        Window window = Show(page, width: 1280);
        try
        {
            var type = page.FindControl<ComboBox>("PluginCategory")!;
            var status = page.FindControl<ComboBox>("PluginListFilter")!;
            var search = page.FindControl<SearchBox>("PluginListSearch")!;
            var select = page.FindControl<Button>("PluginListSelect")!;
            var more = page.FindControl<Button>("PluginsMoreButton")!;
            search.Text = "fixture";
            Assert.True(status.Focus(NavigationMethod.Tab));

            Resize(800);
            Assert.All(new Control[] { type, status, select }, control => Assert.False(control.IsEffectivelyVisible));
            Assert.Same(more, window.FocusManager!.GetFocusedElement());

            ContextMenu menu = OpenMore();
            MenuItem imageFilters = Choose(menu, "plugins.list.type", (int)SourcesPluginsFilter.AllPlugins, (int)SourcesPluginsFilter.ImageFilters);
            imageFilters.Command!.Execute(null);
            Assert.Equal(SourcesPluginsFilter.ImageFilters, page.Filter);
            Assert.False(menu.IsOpen);

            menu = OpenMore();
            MenuItem active = Choose(menu, "plugins.list.status", 0, (int)PluginListFilter.Active);
            active.Command!.Execute(null);
            Assert.Equal((int)PluginListFilter.Active, status.SelectedIndex);
            Assert.False(menu.IsOpen);

            menu = OpenMore();
            MenuItem selectItems = Find<MenuItem>(menu, "plugins.list.selection");
            Assert.Equal(Texts.T("plugins.list.selection"), AutomationProperties.GetName(selectItems));
            selectItems.Command!.Execute(null);
            menu.Close();
            menu = OpenMore();
            Assert.Equal(Texts.T("plugins.list.done"), AutomationProperties.GetName(Find<MenuItem>(menu, "plugins.list.selection")));
            Assert.True(Find<MenuItem>(menu, "plugins.list.selectMatches").IsEnabled);
            menu.Close();

            Resize(1920);
            Assert.All(new Control[] { type, status, select }, control => Assert.True(control.IsEffectivelyVisible));
            Assert.Equal(Texts.T("plugins.list.done"), AutomationProperties.GetName(select));
            Assert.Equal(SourcesPluginsFilter.ImageFilters, page.Filter);
            Assert.Equal((int)PluginListFilter.Active, status.SelectedIndex);
            Assert.Equal("fixture", search.Text);

            ContextMenu OpenMore()
            {
                Click(window, more);
                return Assert.IsType<ContextMenu>(page.PluginSurfaceMenu);
            }

            void Resize(int width)
            {
                BooruReviewTestPlatform.Resize(window, width);
                Layout(window);
                Assert.Equal(width, window.ClientSize.Width, precision: 1);
            }

            static MenuItem Choose(ContextMenu root, string group, int selected, int target)
            {
                var choices = Find<MenuItem>(root, group).Items.OfType<MenuItem>().ToArray();
                Assert.Equal(group + "." + selected, AutomationProperties.GetAutomationId(Assert.Single(choices, item => item.IsChecked)));
                Assert.All(choices, item => Assert.Equal(MenuItemToggleType.Radio, item.ToggleType));
                return Assert.Single(choices, item => AutomationProperties.GetAutomationId(item) == group + "." + target);
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void RulesTemplatesUseTheOnlyToolbarSlotWithPointerAndKeyboardAndCanBeHiddenAgain() => OnUi(async () =>
    {
        await using RulesPage page = new() { IsAvailable = true };
        page.ApplyWorkView(WorkView.Barebones, true);
        page.EditScope(MediaRuleScope.Global);
        Window window = Show(page);
        try
        {
            Button opener = Find<Button>(window, "RulesMoreButton");
            Border templates = Assert.IsType<Border>(page.FindControl<Border>("RuleTemplatesCard"));
            Assert.False(templates.IsEffectivelyVisible);
            Assert.Equal(Texts.T("templates.title"), AutomationProperties.GetName(opener));
            Assert.True(opener.Focusable && opener.IsTabStop);

            Click(window, opener);
            Assert.True(templates.IsEffectivelyVisible);
            Assert.Null(MenuFor(window, opener));

            Assert.True(opener.Focus(NavigationMethod.Tab));
            PressAtFocus(window, Key.Space);
            Assert.False(templates.IsEffectivelyVisible);
            Assert.Null(MenuFor(window, opener));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DiagnosticsFilterTogglePreservesTheQueryAndReturnsToResults() => OnUi(() =>
    {
        using DiagnosticsPage page = new();
        page.ApplyWorkView(WorkView.Barebones);
        Window window = Show(page);
        try
        {
            Expander filters = Find<Expander>(window, "DiagnosticFiltersSection");
            Assert.False(filters.IsExpanded);
            Click(window, filters, y: 12);
            Assert.True(filters.IsExpanded);
            Click(window, filters, y: 12);
            Assert.False(filters.IsExpanded);

            PressCommand(window, "input.focus-diagnostics-search");
            TextBox query = Find<TextBox>(window, "DiagnosticTextFilter");
            Assert.True(query.IsKeyboardFocusWithin);
            query.Text = "fixture";
            PressCommand(window, "input.focus-diagnostics-search");
            Assert.False(filters.IsExpanded);
            Assert.Equal("fixture", query.Text);
            Assert.True(Find<DataGrid>(window, "DiagnosticsGrid").IsKeyboardFocusWithin);

            PressCommand(window, "input.focus-diagnostics-search");
            Assert.True(filters.IsExpanded);
            TextPresenter presenter = Assert.Single(query.GetVisualDescendants().OfType<TextPresenter>());
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");
            PressCommand(window, "input.focus-diagnostics-search");
            PressAtFocus(window, Key.Escape);
            Assert.True(filters.IsExpanded && query.IsKeyboardFocusWithin);
            Assert.Equal("fixture", query.Text);
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
            Press(window, Key.Escape);
            Assert.False(filters.IsExpanded);
            Assert.Equal("fixture", query.Text);
        }
        finally { window.Close(); page.EndLifetime(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void SettingsCompactSectionsCloseByClickReboundShortcutAndEscape() => OnUi(() =>
    {
        SettingsEditor editor = new(new Config());
        ShortcutBindingsSection before = ShortcutService.CurrentSection;
        ShortcutService.Publish(before.Set("sections.open-navigation", [ShortcutGesture.Parse("Primary+Shift+J")]));
        Window window = Show(editor, 740);
        try
        {
            Expander sections = Find<Expander>(window, "SettingsSections");
            Click(window, sections, y: 12);
            Assert.True(sections.IsExpanded);
            Click(window, sections, y: 12);
            Assert.False(sections.IsExpanded);
            sections.Focus();
            PressCommand(window, "sections.open-navigation");
            Assert.True(sections.IsExpanded);
            PressCommand(window, "sections.open-navigation");
            Assert.False(sections.IsExpanded);
            editor.OpenSectionNavigation();
            Press(window, Key.Escape);
            Assert.False(sections.IsExpanded);
        }
        finally
        {
            window.Close();
            editor.EndLifetime();
            ShortcutService.Publish(before);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void SettingsMoreShortcutReachesExportAndResetAndTheConfirmationReturnsFocusToSettings() => OnUi(() =>
    {
        SettingsEditor editor = new(new Config());
        Window window = Show(editor);
        try
        {
            Button opener = Find<Button>(window, "SettingsMoreButton");
            Assert.True(opener.Focusable && opener.IsTabStop);
            editor.FocusSearch();
            for (int step = 0; step < 4 && !opener.IsFocused; step++) PressAtFocus(window, Key.Tab);
            Assert.True(opener.IsFocused);
            PressAtFocus(window, Key.Enter);
            ContextMenu tabMenu = Assert.IsType<ContextMenu>(MenuFor(window, opener));
            Assert.Contains(":focus-visible", Find<MenuItem>(tabMenu, "settings.transfer.export").Classes);
            PressAtFocus(window, Key.Escape);
            Assert.False(tabMenu.IsOpen);
            Assert.True(opener.IsFocused);
            editor.FocusSearch();
            PressCommand(window, SettingsEditor.MoreActionsCommandId);
            ContextMenu menu = Assert.IsType<ContextMenu>(MenuFor(window, opener));
            MenuItem export = Find<MenuItem>(menu, "settings.transfer.export");
            Assert.True(export.IsFocused && export.IsEnabled);
            PressCommand(window, SettingsEditor.MoreActionsCommandId);
            Assert.False(menu.IsOpen);

            PressCommand(window, SettingsEditor.MoreActionsCommandId);
            menu = Assert.IsType<ContextMenu>(MenuFor(window, opener));
            MenuItem reset = Find<MenuItem>(menu, "settings.reset.all");
            Assert.True(reset.Focus());
            PressAtFocus(window, Key.Enter);
            Assert.False(menu.IsOpen);
            Button cancel = Assert.Single(window.OpenedPopups.SelectMany(popup =>
                    popup.Child?.GetVisualDescendants().OfType<Button>() ?? []),
                button => AutomationProperties.GetAutomationId(button) == "settings.reset.cancel");
            IInputElement? focused = window.FocusManager?.GetFocusedElement();
            string? focusedId = focused is StyledElement element ? AutomationProperties.GetAutomationId(element) : null;
            Assert.True(cancel.IsFocused,
                $"Reset cancellation focus: type={focused?.GetType().Name ?? "<none>"}, AutomationId={focusedId ?? "<none>"}");
            PressAtFocus(window, Key.Enter);
            Assert.False(cancel.IsEffectivelyVisible);
            Assert.True(editor.IsKeyboardFocusWithin);
            Assert.True(opener.IsFocused);
        }
        finally { window.Close(); editor.EndLifetime(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void TaggingGroupStampAndEmptyHelpUseTheirOwnOpeningButtons() => OnUi(async () =>
    {
        using TempDirectory profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1 }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await session.StartAsync();
        using TaggingPage page = new(session);
        Window window = Show(page, 1920);
        ToolbarLayoutSet originalLayouts = ToolbarCustomization.Current;
        try
        {
            await page.ActivateAsync();
            Layout(window);
            Button groupOpener = page.GroupManageButton;
            Assert.True(groupOpener.IsEffectivelyVisible);
            VerifyPopup(window, groupOpener, () => groupOpener.ContextMenu?.IsOpen == true, logRoute: output.WriteLine);

            ToolbarCustomization.Load(originalLayouts.With("TaggingActions", ToolbarLayout.Default with
            {
                Items = [new("tagging.toolbar.groups", ToolbarPlacement.Menu, false)]
            }).Format());
            Layout(window);
            Button more = page.SelectionMoreButton;
            Assert.False(groupOpener.IsEffectivelyVisible);
            Assert.True(page.IsQueueOverflowed(groupOpener));
            VerifyPopup(window, more, () => page.OpenSelectionMenu?.IsOpen == true, logRoute: output.WriteLine, focusable: true);
            Click(window, more);
            ContextMenu overflow = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
            MenuItem cascade = Assert.Single(overflow.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tagging.toolbar.groups"));
            Assert.True(cascade.Focus());
            PressAtFocus(window, Key.Right);
            Layout(window);
            Assert.True(cascade.IsSubMenuOpen);
            Assert.Contains(cascade.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tagging.group.new"));
            overflow.Close();
            Layout(window);

            ComboBox groups = Find<ComboBox>(window, "tagging.group");
            Assert.True(groups.Focus());
            PressCommand(window, "menu.context-open");
            ContextMenu menu = Assert.Single(window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>());
            MenuItem create = Find<MenuItem>(menu, "tagging.group.new");
            Assert.True(create.Focus());
            PressCommand(window, "menu.context-open");
            Assert.False(menu.IsOpen);

            ComboBox filter = page.FilterBox;
            Assert.True(filter.Focus());
            filter.IsDropDownOpen = true;
            Layout(window);
            PressCommand(window, TaggingPage.StampCommandId);
            Assert.True(filter.IsDropDownOpen);
            Assert.False(page.StampOpen);
            filter.IsDropDownOpen = false;
            Layout(window);

            foreach (ComboBox combo in new[] { filter, groups })
            {
                Assert.True(combo.Focus());
                using (ShortcutService.BeginCapture())
                    PressCommand(window, TaggingPage.StampCommandId);
                Assert.False(page.StampOpen);
                PressCommand(window, TaggingPage.StampCommandId);
                Assert.True(page.StampOpen);
                Assert.True(page.StampInput.IsFocused);
                PressAtFocus(window, Key.Escape);
                Assert.False(page.StampOpen);
            }

            foreach (string id in new[] { "tagging.stamp", "TaggingEmptyHow", "TaggingHelp" })
            {
                Button opener = Find<Button>(window, id);
                VerifyPopup(window, opener, () => opener.Flyout is { IsOpen: true } flyout && ReferenceEquals(flyout.Target, opener));
            }
        }
        finally
        {
            window.Close();
            ToolbarCustomization.Load(originalLayouts.Format());
        }
    });

    [Theory]
    [InlineData(1280)]
    [InlineData(760)]
    public void GalleryLayoutAndMoreReturnToThePictureAndAcceptKeyboardInput(int width) => OnUi(async () =>
    {
        ShortcutBindingsSection before = ShortcutService.CurrentSection;
        ShortcutService.Publish(before.Set(GalleryLayoutMenu.OpenCommandId, [ShortcutGesture.Parse("Primary+Shift+J")]));
        await using GalleryViewer viewer = new();
        viewer.ApplyWorkView(WorkView.Advanced);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        using TempDirectory temp = new();
        GalleryEntry entry = ImageEntry(temp.Path);
        Window window = Show(viewer, width);
        try
        {
            await viewer.ShowAsync(entry, [entry], 1, CancellationToken.None);
            Layout(window);
            Assert.Contains(viewer.GetVisualDescendants().OfType<Image>(), image => image.IsEffectivelyVisible
                && image.Source is Bitmap picture && picture.PixelSize == new PixelSize(17, 11));
            Button layout = Find<Button>(window, "GalleryLayoutButton");
            Button more = Find<Button>(window, "GalleryMore");
            bool layoutOnBar = width == 1280;
            Assert.Equal(layoutOnBar, layout.IsEffectivelyVisible);
            Assert.True(layout.Focusable);
            if (layoutOnBar)
            {
                VerifyPopup(window, layout, () => viewer.IsLayoutMenuOpen, returnFocus: layout, focusable: true,
                    alternateReturnFocus: viewer);
            }
            VerifyPopup(window, more, () => viewer.IsOverflowOpen, returnFocus: viewer, focusable: true);

            Button layoutOpener = layoutOnBar ? layout : more;
            PressCommand(window, GalleryLayoutMenu.OpenCommandId);
            Assert.True(viewer.IsLayoutMenuOpen);
            Assert.False(viewer.IsOverflowOpen);
            Assert.Same(layoutOpener, viewer.LayoutFlyout.Target);
            Assert.Equal(Texts.T("shortcuts.group.expanded"), AutomationProperties.GetItemStatus(layoutOpener));
            PressCommand(window, GalleryLayoutMenu.OpenCommandId);
            Assert.False(viewer.IsLayoutMenuOpen);
            Assert.False(viewer.IsOverflowOpen);
            Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(layoutOpener));
            Assert.Same(layoutOpener, window.FocusManager?.GetFocusedElement());

            Assert.True(viewer.Focus(NavigationMethod.Tab));
            PressAtFocus(window, Key.F10, RawInputModifiers.Shift);
            ContextMenu media = Assert.IsType<ContextMenu>(viewer.MediaMenu);
            PopupContentAssertions.Rendered(media, "Gallery media context menu");
            Assert.True(media.IsOpen);
            MenuItem openMore = Find<MenuItem>(media, "gallery.overflow.label");
            Assert.Equal(Texts.T("gallery.overflow.label"), AutomationProperties.GetName(openMore));
            for (int step = 0; !openMore.IsFocused && step < media.ItemCount; step++)
                PressAtFocus(window, Key.Down);
            Assert.True(openMore.IsFocused);
            PressAtFocus(window, Key.Enter);
            Assert.False(media.IsOpen);
            Assert.True(viewer.IsOverflowOpen);
            ToggleButton fit = Find<ToggleButton>(viewer.OverflowMenuContent, "gallery.fit");
            Assert.True(fit.IsEffectivelyEnabled);
            Assert.Same(fit, window.FocusManager?.GetFocusedElement());
            Assert.True(viewer.OverflowMenuContent.IsKeyboardFocusWithin);

            ToggleButton widthFit = Find<ToggleButton>(viewer.OverflowMenuContent, "gallery.fit-width");
            PressAtFocus(window, Key.Down);
            Assert.Same(widthFit, window.FocusManager?.GetFocusedElement());
            PressAtFocus(window, Key.Enter);
            Assert.True(viewer.IsOverflowOpen);
            Assert.True(widthFit.IsChecked);
            Assert.False(fit.IsChecked);

            PressAtFocus(window, Key.Down);
            Assert.Same(Find<ToggleButton>(viewer.OverflowMenuContent, "gallery.fit-height"), window.FocusManager?.GetFocusedElement());
            PressAtFocus(window, Key.Down);
            var fill = Find<ToggleButton>(viewer.OverflowMenuContent, "gallery.fit-fill");
            Assert.Same(fill, window.FocusManager?.GetFocusedElement());
            PressAtFocus(window, Key.Enter);
            Assert.True(viewer.IsOverflowOpen);
            Assert.True(fill.IsChecked);
            Assert.False(widthFit.IsChecked);

            PressAtFocus(window, Key.Down);
            Button zoom = Find<Button>(viewer.OverflowMenuContent, "gallery.zoom-in");
            Assert.True(zoom.IsEffectivelyEnabled);
            Assert.Same(zoom, window.FocusManager?.GetFocusedElement());
            PressAtFocus(window, Key.Escape);
            Assert.False(viewer.IsOverflowOpen);
            Assert.Same(viewer, window.FocusManager?.GetFocusedElement());
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(before);
        }
    });

    [Fact]
    public void GalleryThreadTagSectionClosesEvenAfterFocusLeavesItsField() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        GalleryEntry entry = ImageEntry(temp.Path);
        await using GalleryViewer viewer = new();
        Window window = Show(viewer, 1280);
        try
        {
            await viewer.ShowAsync(entry, [entry], 1, CancellationToken.None);
            viewer.ShowTagPanel(new UnavailableGalleryTags(entry));
            Layout(window);
            Button opener = Find<Button>(window, "GalleryThreadTagsToggle");
            Assert.True(opener.Focusable && opener.IsTabStop);
            Click(window, opener);
            Assert.StartsWith(Texts.T("tags.quick.dock.expanded") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            Click(window, opener);
            Assert.StartsWith(Texts.T("tags.quick.dock.collapsed") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            PressCommand(window, "tags.quick.thread-section");
            Assert.StartsWith(Texts.T("tags.quick.dock.expanded") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            viewer.TagSurface!.FocusField();
            PressCommand(window, "tags.quick.thread-section");
            Assert.StartsWith(Texts.T("tags.quick.dock.collapsed") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            Click(window, opener);
            Press(window, Key.Escape);
            Assert.StartsWith(Texts.T("tags.quick.dock.collapsed") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            Assert.True(viewer.IsTagPanelOpen);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void MoreCancelsAnInFlightTagSuggestionListAndEscapeClosesTheNextList() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        MediaLibraryEntry entry = QuickTagSurfaceTests.Entry("a", 'a');
        Assert.True(PrivateTagName.TryCreate("fixture", out PrivateTagName? name, out _));
        store.DefineAndSetMediaSubjects(name!.Display, [new MediaTagSubject.Bound(MediaLibraryFilterEngine.TagTarget(entry)!)], null, CancellationToken.None);
        using QuickTagSession session = new(QuickTagTarget.For(QuickTagSurfaceTests.Single(store, entry)));
        using QuickTagSurface surface = new(session, name: "TestQuickTag") { FocusOnAttach = false };
        Window window = Show(surface);
        try
        {
            Button more = Find<Button>(window, "TestQuickTagMore");
            IdentitySuggestionBox input = Find<IdentitySuggestionBox>(window, "TestQuickTagInput");
            Assert.True(more.IsEffectivelyVisible && !more.Focusable);
            Assert.Empty(surface.Shown);
            surface.FocusField();
            Assert.True(input.IsKeyboardFocusWithin);
            PressAtFocus(window, Key.Tab);
            Assert.False(input.IsKeyboardFocusWithin);
            TaskCompletionSource<IdentitySuggestion[]> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            input.Candidates = (_, _) => pending.Task;
            Click(window, more);
            Assert.True(input.HasSuggestionList);
            Click(window, more);
            Assert.False(input.HasSuggestionList);
            pending.SetResult([new IdentitySuggestion("fixture", null, "fixture")]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(input.IsDropDownOpen);

            input.Candidates = (_, _) => Task.FromResult<IdentitySuggestion[]>([new IdentitySuggestion("fixture", null, "fixture")]);
            Click(window, more);
            Assert.True(input.IsDropDownOpen);
            Press(window, Key.Escape);
            Assert.False(input.IsDropDownOpen);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheFirstMoreClickFromAnAssignedChipListsUnassignedTagsInTheEmptyField() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        MediaLibraryEntry entry = QuickTagSurfaceTests.Entry("a", 'a');
        MediaLibraryEntry elsewhere = QuickTagSurfaceTests.Entry("b", 'b');
        store.DefineAndSetMediaSubjects("assigned", [new MediaTagSubject.Bound(MediaLibraryFilterEngine.TagTarget(entry)!)], null, CancellationToken.None);
        store.DefineAndSetMediaSubjects("browsable", [new MediaTagSubject.Bound(MediaLibraryFilterEngine.TagTarget(elsewhere)!)], null, CancellationToken.None);
        using QuickTagSession session = new(QuickTagTarget.For(QuickTagSurfaceTests.Single(store, entry)));
        // The surface's own provider: an empty field lists tags only for an explicit request.
        using QuickTagSurface surface = new(session, name: "TestQuickTag") { FocusOnAttach = false };
        Window window = Show(surface);
        try
        {
            Button more = Find<Button>(window, "TestQuickTagMore");
            IdentitySuggestionBox input = Find<IdentitySuggestionBox>(window, "TestQuickTagInput");
            surface.FocusField();
            Layout(window);
            Assert.True(input.IsKeyboardFocusWithin && string.IsNullOrEmpty(input.Text) && !input.HasSuggestionList);
            PressAtFocus(window, Key.Up);
            Assert.True(surface.FocusZone() == QuickTagFocus.Assigned && !input.IsKeyboardFocusWithin,
                $"The assigned chip takes the focus first, the zone is {surface.FocusZone()}.");

            Click(window, more);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
            while (!input.IsDropDownOpen && !deadline.IsCancellationRequested)
            {
                await Task.Delay(10);
                Layout(window);
            }
            IdentitySuggestion[] listed = input.ItemsSource?.OfType<IdentitySuggestion>().ToArray() ?? [];
            Assert.True(input.IsDropDownOpen && input.IsKeyboardFocusWithin,
                $"The first click lists tags: open={input.IsDropDownOpen}, pending={input.HasSuggestionList}, " +
                $"field focused={input.IsKeyboardFocusWithin}, zone={surface.FocusZone()}, rows={listed.Length}.");
            Assert.Contains(listed, row => row.Value == "browsable");
            Assert.DoesNotContain(listed, row => row.Value == "assigned");

            Click(window, more);
            Assert.False(input.HasSuggestionList);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void GallerySuggestionMoreIsReachableByTabAndStillTogglesOnClick() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        store.Define("draftable");
        GalleryEntry entry = ImageEntry(temp.Path);
        await using GalleryViewer viewer = new();
        Window window = Show(viewer, 1280);
        try
        {
            await viewer.ShowAsync(entry, [entry], 1, CancellationToken.None);
            viewer.ShowTagPanel(new StoreGalleryTags(entry, store));
            Layout(window);
            QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            Button more = surface.MoreButton;
            surface.FocusField();
            Assert.True(surface.Input.IsKeyboardFocusWithin);

            for (int step = 0; step < 20 && !more.IsFocused; step++) PressAtFocus(window, Key.Tab);
            Assert.True(more.IsFocused);
            PressAtFocus(window, Key.Enter);
            await BooruTestSupport.WaitAsync(() => surface.Input.IsDropDownOpen, "the gallery More suggestions");
            Assert.True(surface.Input.IsKeyboardFocusWithin);
            Click(window, more);
            Assert.False(surface.Input.HasSuggestionList);
            Assert.True(surface.Input.IsKeyboardFocusWithin);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void EscapeAndTheSectionShortcutStayWithAComposingThreadTagField() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        store.Define("draftable");
        GalleryEntry entry = ImageEntry(temp.Path);
        await using GalleryViewer viewer = new();
        Window window = Show(viewer, 1280);
        try
        {
            await viewer.ShowAsync(entry, [entry], 1, CancellationToken.None);
            viewer.ShowTagPanel(new StoreGalleryTags(entry, store));
            Layout(window);
            Button opener = Find<Button>(window, "GalleryThreadTagsToggle");
            var disclosure = Assert.IsAssignableFrom<IExpandCollapseProvider>(ControlAutomationPeer.CreatePeerForElement(opener));
            Assert.True(opener.Focusable && opener.IsTabStop);
            Assert.Equal(ExpandCollapseState.Collapsed, disclosure.ExpandCollapseState);
            Click(window, opener);
            Assert.Equal(ExpandCollapseState.Expanded, disclosure.ExpandCollapseState);
            Assert.StartsWith(Texts.T("tags.quick.dock.expanded") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            IdentitySuggestionBox field = Assert.Single(viewer.GetVisualDescendants().OfType<IdentitySuggestionBox>(),
                box => box.Name == "GalleryTagPanelThreadInput");
            Assert.True(field.IsEffectivelyVisible && field.IsEffectivelyEnabled && field.IsKeyboardFocusWithin,
                $"The thread tag field is editable and focused: visible={field.IsEffectivelyVisible}, enabled={field.IsEffectivelyEnabled}, " +
                $"focused={field.IsKeyboardFocusWithin}.");
            TextBox editor = Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
            Assert.True(editor.Focus());
            field.Text = "draft";
            await BooruTestSupport.WaitAsync(() => field.IsDropDownOpen, "the thread tag suggestions");
            TextPresenter presenter = Assert.Single(field.GetVisualDescendants().OfType<TextPresenter>());
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");
            Assert.True(field.IsComposing);
            PressAtFocus(window, Key.Tab);
            Assert.True(field.IsKeyboardFocusWithin && field.IsDropDownOpen);
            Assert.Equal("draft", field.Text);
            PressCommand(window, "tags.quick.thread-section");
            Assert.StartsWith(Texts.T("tags.quick.dock.expanded") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            Assert.True(viewer.IsTagPanelOpen && field.IsKeyboardFocusWithin);

            bool? escapeHandledAtEditor = null;
            editor.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Escape || !field.IsComposing) return;
                escapeHandledAtEditor = e.Handled;
                presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            PressAtFocus(window, Key.Escape);
            Assert.False(escapeHandledAtEditor);
            Assert.False(field.IsComposing);
            Assert.True(field.IsDropDownOpen);
            Assert.True(viewer.IsTagPanelOpen, "Escape belongs to the composition: the tag panel stays open.");
            Assert.Equal(ExpandCollapseState.Expanded, disclosure.ExpandCollapseState);
            Assert.True(field.IsEffectivelyVisible && editor.IsFocused);
            Assert.Equal("draft", field.Text);
            Assert.Equal("draft", editor.Text);

            PressAtFocus(window, Key.Escape);
            Assert.Equal("draft", field.Text);
            Assert.False(field.HasSuggestionList);
            PressAtFocus(window, Key.Escape);
            Assert.Equal(string.Empty, field.Text);
            Assert.True(editor.IsFocused);
            Assert.Equal(ExpandCollapseState.Expanded, disclosure.ExpandCollapseState);
            QuickTagSurface surface = viewer.TagSurface!;
            surface.Input.Text = "media draft";
            surface.FocusField();
            Layout(window);
            if (surface.Input.HasSuggestionList) PressAtFocus(window, Key.Escape);
            PressAtFocus(window, Key.Escape);
            Assert.Equal(string.Empty, surface.Input.Text);
            Assert.Equal(ExpandCollapseState.Expanded, disclosure.ExpandCollapseState);
            field.Focus();
            Layout(window);
            for (int press = 0; press < 3 && disclosure.ExpandCollapseState == ExpandCollapseState.Expanded; press++)
                PressAtFocus(window, Key.Escape); // a suggestion list, if one opened, closes first
            Assert.StartsWith(Texts.T("tags.quick.dock.collapsed") + " · ", AutomationProperties.GetItemStatus(opener), StringComparison.Ordinal);
            Assert.Equal(ExpandCollapseState.Collapsed, disclosure.ExpandCollapseState);
            Assert.True(viewer.IsTagPanelOpen, "Without a composition Escape folds only the thread section.");
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ThreadSectionShortcutOpensThePanelAndExpandsTheDockWithTheTitleAsName() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        GalleryEntry entry = ImageEntry(temp.Path);
        await using GalleryViewer viewer = new();
        Window window = Show(viewer, 1280);
        try
        {
            await viewer.ShowAsync(entry, [entry], 1, CancellationToken.None);
            viewer.SetInteractionAvailable(true);
            viewer.SetMediaTags([]);
            StoreGalleryTags owner = new(entry, store);
            viewer.TagsRequested += _ => viewer.ShowTagPanel(owner);
            Layout(window);
            Assert.False(viewer.IsTagPanelOpen);
            Assert.False(viewer.ThreadDockExpanded);
            Assert.True(viewer.Focus());
            PressCommand(window, "tags.quick.thread-section");
            Layout(window);
            Assert.True(viewer.IsTagPanelOpen);
            Assert.True(viewer.ThreadDockExpanded);
            GalleryThreadDock dock = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryThreadDock>());
            Assert.True(dock.IsExpanded);
            Assert.Equal(Texts.T("gallery.thread"), AutomationProperties.GetName(dock.Header));
            GalleryThreadTagSection section = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryThreadTagSection>());
            Assert.Equal(entry.Key.Thread, section.Model?.Thread);
            Assert.True(section.Input.IsKeyboardFocusWithin);
            Assert.False(viewer.TagSurface!.Input.IsKeyboardFocusWithin);

            Click(window, dock.Header);
            viewer.CloseTagPanel();
            Layout(window);
            Assert.False(viewer.IsTagPanelOpen);
            Assert.False(viewer.ThreadDockExpanded);
            viewer.Focus();
            PressCommand(window, "media.tags.edit");
            Layout(window);
            Assert.True(viewer.IsTagPanelOpen);
            GalleryThreadDock mediaDock = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryThreadDock>());
            Assert.False(mediaDock.IsExpanded);
            Assert.Equal(entry.EntryKey, viewer.TagPanelController?.Entry.EntryKey);
            Assert.True(viewer.TagSurface!.Input.IsKeyboardFocusWithin);
            Assert.False(viewer.GetVisualDescendants().OfType<GalleryThreadTagSection>().Any(s => s.Input.IsKeyboardFocusWithin));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void MovingFromTheTagFieldToAMediumThatCannotBeTaggedKeepsTheKeysInTheGallery() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        GalleryEntry entry = ImageEntry(temp.Path);
        GalleryEntry untaggable = entry with { Key = entry.Key with { AssetId = "second" } };
        await using GalleryViewer viewer = new();
        Window window = Show(viewer, 1280);
        try
        {
            await viewer.ShowAsync(entry, [entry, untaggable], 1, CancellationToken.None);
            viewer.ShowTagPanel(new StoreGalleryTags(entry, store, untaggable));
            Layout(window);
            viewer.TagSurface!.FocusField();
            Assert.True(viewer.TagSurface.Input.IsKeyboardFocusWithin);

            viewer.RetargetTagPanel(untaggable);
            Layout(window);
            Assert.False(viewer.TagSurface.Input.IsEffectivelyEnabled);
            Assert.Same(viewer, window.FocusManager?.GetFocusedElement());
        }
        finally { window.Close(); }
    });

    [Fact]
    public void GalleryThreadDockKeepsDraftWithinThreadAndDropsPendingCommitOnThreadChange() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        TagId existing = store.Define("existing").Tag;
        store.Define("draftable");
        GalleryEntry entry = ImageEntry(temp.Path);
        store.SetThread(existing, entry.Key.Thread, true);
        GalleryEntry sameThread = entry with { Key = entry.Key with { AssetId = "second" } };
        GalleryEntry otherThread = entry with { Key = entry.Key with { Thread = entry.Key.Thread with { Thread = "43" } } };
        await using GalleryViewer viewer = new();
        Window window = Show(viewer, 1280);
        try
        {
            await viewer.ShowAsync(entry, [entry, sameThread, otherThread], 1, CancellationToken.None);
            viewer.ShowTagPanel(new StoreGalleryTags(entry, store));
            Layout(window);
            Click(window, Find<Button>(window, "GalleryThreadTagsToggle"));
            GalleryThreadTagSection section = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryThreadTagSection>());
            GalleryThreadTagModel original = Assert.IsType<GalleryThreadTagModel>(section.Model);
            IdentitySuggestionBox field = section.Input;
            TextBox editor = Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
            Assert.True(editor.Focus());
            field.Text = "draft";

            viewer.RetargetTagPanel(sameThread);
            Assert.Same(original, section.Model);
            Assert.Equal("draft", field.Text);
            await BooruTestSupport.WaitAsync(() => field.HighlightedCandidate?.Value == "draftable", "the highlighted thread tag");
            editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = editor });
            Assert.Equal("draftable", field.AcceptedCandidate?.Value);

            viewer.RetargetTagPanel(otherThread);
            GalleryThreadTagModel rebound = Assert.IsType<GalleryThreadTagModel>(section.Model);
            Assert.Equal(otherThread.Key.Thread, rebound.Thread);
            Assert.Equal(string.Empty, field.Text);
            Assert.Null(field.AcceptedCandidate);
            Layout(window); // Drains the accepted suggestion's queued commit.
            await original.AddAsync("stale-draft");
            await original.RemoveAsync(existing);
            viewer.CloseTagPanel();
            await rebound.AddAsync("closed-draft");

            PrivateTagStoreSnapshot after = store.ReadSnapshot();
            Assert.Equal(existing, Assert.Single(after.TagsOf(entry.Key.Thread)).Id);
            Assert.Empty(after.TagsOf(otherThread.Key.Thread));
            Assert.DoesNotContain(after.Tags, tag => tag.Name.Display is "stale-draft" or "closed-draft");
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PluginDetailActionsAndTheSourceChooserCloseOnTheSecondPointerClick() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        PluginManagementServices services = await TwoSourcePluginAsync(Path.Combine(temp.Path, "plugin-fixture"));
        SourcesPage sources = new();
        PluginsPage plugins = sources.PluginManagement;
        plugins.Attach(services);
        plugins.ApplyWorkView(WorkView.Advanced, true);
        Window window = Show(sources, 1280);
        try
        {
            await sources.ActivateAsync();
            sources.SelectSource(TwoSourcePluginSource + "-a");
            Layout(window);
            bool MenuOpen() => plugins.PluginActionMenu is { IsOpen: true };
            string State() => $"menu open={MenuOpen()}, selected={plugins.Selected?.Key ?? "<none>"}, filter={plugins.Filter}, " +
                $"anchor={(plugins.PluginActionMenu?.PlacementTarget as Control)?.Name ?? "<none>"}";

            // Sources overview: "Actions" of the selected source's plugin.
            Button sourceMore = Find<Button>(window, "SourcePluginMore");
            Assert.True(sourceMore.IsEffectivelyVisible && sourceMore.IsEffectivelyEnabled, "SourcePluginMore is offered: " + State());
            VerifyThreeClicks(sourceMore);
            PressAtFocus(window, Key.Escape);
            Assert.False(MenuOpen(), State());
            Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(sourceMore));

            // Plugin detail: "Actions" beside the detail buttons.
            plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            plugins.Select(TwoSourcePluginKey);
            Layout(window);
            Button more = Find<Button>(window, "PluginMoreActions");
            Assert.True(more.IsEffectivelyVisible && more.IsEffectivelyEnabled, "PluginMoreActions is offered: " + State());
            VerifyThreeClicks(more);
            PressAtFocus(window, Key.Escape);
            Assert.False(MenuOpen(), State());
            Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(more));

            // "Show in Plugins" of a plugin with two sources opens the source chooser.
            Button watches = Find<Button>(window, "PluginWatches");
            Assert.True(watches.IsEffectivelyVisible && watches.IsEffectivelyEnabled, "PluginWatches is offered: " + State());
            VerifyThreeClicks(watches, () => Assert.Equal(2, plugins.PluginActionMenu!.Items.OfType<MenuItem>().Count()));

            PressCommand(window, "plugins.watches");
            Assert.False(MenuOpen(), State());
            Click(window, watches);
            Assert.True(MenuOpen(), State());

            ContextMenu chooser = plugins.PluginActionMenu!;
            Point actions = more.TranslatePoint(new Rect(more.Bounds.Size).Center, window)!.Value;
            window.MouseMove(actions);
            window.MouseDown(actions, MouseButton.Left);
            Layout(window);
            Assert.False(chooser.IsOpen, State());
            Assert.Same(more, window.FocusManager?.GetFocusedElement());
            Assert.True(more.IsPressed, "Actions must keep the dismissing press until release. " + State());
            window.MouseUp(actions, MouseButton.Left);
            Layout(window);
            Assert.True(MenuOpen() && ReferenceEquals(plugins.PluginActionMenu!.PlacementTarget, more), State());
            PressAtFocus(window, Key.Escape);
            Assert.False(MenuOpen(), State());
            Assert.True(more.IsFocused, State());
            PressAtFocus(window, Key.Tab, RawInputModifiers.Shift);
            Assert.True(watches.IsFocused);
            PressAtFocus(window, Key.Enter);
            Assert.Same(watches, plugins.PluginActionMenu!.PlacementTarget);
            PressAtFocus(window, Key.Escape);
            Assert.False(MenuOpen(), State());
            Assert.True(watches.IsFocused, State());

            void VerifyThreeClicks(Button opener, Action? verifyMenu = null, bool focusable = true)
            {
                Assert.Equal(focusable, opener.Focusable);
                Assert.False(MenuOpen());
                SourcesPluginsFilter filter = plugins.Filter;
                Rect Bounds() => new(opener.TranslatePoint(default, window)!.Value, opener.Bounds.Size);
                Rect original = Bounds();
                Point point = original.Center;
                int clicks = 0;
                void CountClick(object? sender, RoutedEventArgs e) => clicks++;
                opener.AddHandler(Button.ClickEvent, CountClick, handledEventsToo: true);
                try
                {
                    window.MouseMove(point);
                    for (int click = 1; click <= 3; click++)
                    {
                        window.MouseDown(point, MouseButton.Left);
                        Layout(window);
                        Assert.Equal(original, Bounds());
                        window.MouseUp(point, MouseButton.Left);
                        Layout(window);
                        Assert.Equal(click, clicks);
                        Assert.True(opener.IsEffectivelyVisible, State());
                        Assert.Equal(original, Bounds());
                        Assert.Equal(filter, plugins.Filter);
                        Assert.Equal(TwoSourcePluginKey, plugins.Selected?.Key);
                        bool open = click != 2;
                        Assert.Equal(open, MenuOpen());
                        Assert.Equal(Texts.T(open ? "shortcuts.group.expanded" : "shortcuts.group.collapsed"),
                            AutomationProperties.GetItemStatus(opener));
                        if (open)
                        {
                            Assert.Same(opener, plugins.PluginActionMenu!.PlacementTarget);
                            verifyMenu?.Invoke();
                        }
                    }
                }
                finally { opener.RemoveHandler(Button.ClickEvent, CountClick); }
            }
        }
        finally
        {
            window.Close();
            sources.EndLifetime();
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PluginDetailMoreIsReachableByTabAndEscapeReturnsFocus(bool sourceDetails) => OnUi(async () =>
    {
        using TempDirectory temp = new();
        PluginManagementServices services = await TwoSourcePluginAsync(Path.Combine(temp.Path, "plugin-fixture"));
        SourcesPage sources = new();
        PluginsPage plugins = sources.PluginManagement;
        plugins.Attach(services);
        sources.ApplyWorkView(WorkView.Barebones, true);
        plugins.ApplyWorkView(WorkView.Barebones, true);
        Window window = Show(sources, 1280);
        try
        {
            await sources.ActivateAsync();
            if (sourceDetails)
                sources.SelectSource(TwoSourcePluginSource + "-a");
            else
            {
                plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
                plugins.Select(TwoSourcePluginKey);
            }
            Layout(window);
            Button opener = Find<Button>(window, sourceDetails ? "SourcePluginMore" : "PluginMoreActions");
            Assert.True(opener.IsEffectivelyVisible && opener.IsEffectivelyEnabled && opener.IsTabStop);
            plugins.FocusListOrFilter();
            Layout(window);
            Assert.False(opener.IsFocused);
            for (int step = 0; step < 40 && !opener.IsFocused; step++) PressAtFocus(window, Key.Tab);
            Assert.True(opener.IsFocused);

            PressAtFocus(window, Key.Enter);
            ContextMenu menu = Assert.IsType<ContextMenu>(plugins.PluginActionMenu);
            Assert.True(menu.IsOpen);
            Assert.Same(opener, menu.PlacementTarget);
            Assert.True(Assert.Single(menu.Items.OfType<MenuItem>(), item =>
                AutomationProperties.GetAutomationId(item) == "plugins.show-developer-tools").IsEnabled);
            Assert.Equal(Texts.T("shortcuts.group.expanded"), AutomationProperties.GetItemStatus(opener));

            PressAtFocus(window, Key.Escape);
            Assert.False(menu.IsOpen);
            Assert.True(opener.IsFocused);
            Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(opener));
        }
        finally
        {
            window.Close();
            sources.EndLifetime();
        }
    });

    [Fact]
    public void RetargetingTheDetailButtonDuringDismissalOpensTheNewPluginsMenu() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        PluginManagementServices services = await TwoSourcePluginAsync(temp.Path, includeOneSource: true);
        SourcesPage page = new();
        PluginsPage plugins = page.PluginManagement;
        plugins.Attach(services);
        plugins.ApplyWorkView(WorkView.Advanced, true);
        Window window = Show(page, 1280);
        try
        {
            await page.ActivateAsync();
            plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            plugins.Select(TwoSourcePluginKey);
            Layout(window);
            Button more = Find<Button>(window, "PluginMoreActions");
            Click(window, more);
            ContextMenu original = Assert.IsType<ContextMenu>(plugins.PluginActionMenu);
            Assert.True(original.IsOpen);
            Point point = more.TranslatePoint(new Rect(more.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            Layout(window);
            plugins.Select(OneSourcePluginKey);
            Layout(window);
            Assert.False(original.IsOpen);
            Assert.Equal(OneSourcePluginKey, plugins.Selected?.Key);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            ContextMenu replacement = Assert.IsType<ContextMenu>(plugins.PluginActionMenu);
            Assert.True(replacement.IsOpen);
            Assert.NotSame(original, replacement);
            Assert.Same(more, replacement.PlacementTarget);
            MenuItem entry = Assert.Single(replacement.Items.OfType<MenuItem>(),
                item => AutomationProperties.GetAutomationId(item) == "plugins.watches");
            Assert.Empty(entry.Items);
            window.MouseUp(default, MouseButton.Left);
            Layout(window);
            PressAtFocus(window, Key.Escape);
            Assert.False(replacement.IsOpen);

            Button watches = Find<Button>(window, "PluginWatches");
            Assert.True(watches.Focusable && watches.IsTabStop);
            List<string> opened = [];
            plugins.OpenSourceWatches = opened.Add;
            TextBlock heading = Assert.IsType<TextBlock>(plugins.FindControl<TextBlock>("PluginHeading"));
            heading.Focusable = true;
            Assert.True(heading.Focus());
            await plugins.ExecutePluginShortcutAsync("plugins.watches");
            Assert.Equal(TwoSourcePluginSource + "-c", Assert.Single(opened));
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void RowContextMenuForAnotherPluginWhileDetailIsOpenDoesNotReportWatchesAsTargetChanged() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        PluginManagementServices services = await TwoSourcePluginAsync(temp.Path, includeOneSource: true);
        SourcesPage page = new();
        PluginsPage plugins = page.PluginManagement;
        List<string> opened = [];
        plugins.OpenSourceWatches = opened.Add;
        plugins.Attach(services);
        plugins.ApplyWorkView(WorkView.Advanced, true);
        Window window = Show(page, 1280);
        try
        {
            await page.ActivateAsync();
            plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            plugins.Select(TwoSourcePluginKey);
            Layout(window);
            Assert.Equal(TwoSourcePluginKey, plugins.Selected?.Key);

            PluginSelectionList list = Assert.IsType<PluginSelectionList>(plugins.FindControl<PluginSelectionList>("PluginCards"));
            Assert.True(list.IsEffectivelyVisible);
            ListBoxItem rowB = Assert.IsType<ListBoxItem>(list.Realized("plugin:toggle.one-source"));
            Point point = rowB.TranslatePoint(new Rect(rowB.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Layout(window);

            ContextMenu menu = Assert.IsType<ContextMenu>(plugins.PluginActionMenu);
            Assert.True(menu.IsOpen);
            Assert.Same(rowB, menu.PlacementTarget);
            Assert.Equal(TwoSourcePluginKey, plugins.Selected?.Key);
            MenuItem watches = Assert.Single(menu.Items.OfType<MenuItem>(),
                item => AutomationProperties.GetAutomationId(item) == "plugins.watches");
            Assert.True(watches.IsEnabled);

            string targetChanged = Texts.T("plugins.reason.targetChanged");
            Assert.DoesNotContain(targetChanged, AutomationProperties.GetHelpText(menu) ?? string.Empty, StringComparison.Ordinal);
            foreach (MenuItem item in menu.Items.OfType<MenuItem>())
            {
                Assert.DoesNotContain(targetChanged, item.Header?.ToString() ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(targetChanged, AutomationProperties.GetName(item) ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(targetChanged, AutomationProperties.GetHelpText(item) ?? string.Empty, StringComparison.Ordinal);
            }

            Assert.NotNull(watches.Command);
            watches.Command!.Execute(watches.CommandParameter);
            Layout(window);
            Assert.Equal(TwoSourcePluginSource + "-c", Assert.Single(opened));
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Theory]
    [InlineData(850d, false, false)]
    [InlineData(900d, false, false)]
    [InlineData(901d, true, true)]
    [InlineData(1100d, true, true)]
    public void MergedPluginsBackFollowsTheVisibleListAndReturnsToTheOwningSource(
        double width, bool sourceListVisible, bool pluginListVisible) => OnUi(async () =>
    {
        using TempDirectory temp = new();
        SourcesPage sources = new();
        PluginsPage plugins = sources.PluginManagement;
        plugins.Attach(await TwoSourcePluginAsync(temp.Path, includeOneSource: true));
        Window window = Show(sources, width);
        try
        {
            string sourceA = TwoSourcePluginSource + "-a", sourceC = TwoSourcePluginSource + "-c";
            var sourceCards = sources.FindControl<PluginSelectionList>("SourceCards")!;
            var pluginCards = plugins.FindControl<PluginSelectionList>("PluginCards")!;
            var sourceBack = sources.FindControl<Button>("SourceBackButton")!;
            var pluginBack = plugins.FindControl<Button>("PluginBack")!;
            var sourceHeading = sources.FindControl<TextBlock>("SourceHeading")!;
            var pluginHeading = plugins.FindControl<TextBlock>("PluginHeading")!;
            await sources.ActivateAsync();
            sources.SelectSource(sourceA);
            Layout(window);
            Assert.Equal(sourceListVisible, sourceCards.IsEffectivelyVisible);
            Assert.Equal(sourceListVisible, plugins.FindControl<Grid>("PluginListTools")!.IsEffectivelyVisible);
            Assert.Equal(!sourceListVisible, sourceBack.IsEffectivelyVisible);
            Assert.True(sourceHeading.Focus());
            PressAtFocus(window, Key.Escape);
            Assert.Equal(sourceListVisible, sourceHeading.IsEffectivelyVisible);
            Assert.Equal(sourceA, sourceCards.Current?.Id);
            Assert.True(sourceListVisible ? sourceHeading.IsFocused : sourceCards.Realized(sourceA)?.IsFocused == true);

            if (sourceListVisible)
            {
                var other = Assert.IsType<ListBoxItem>(sourceCards.Realized(sourceC));
                Assert.True(sources.OpenSourceContextMenu(other, sourceC));
                Assert.Equal(sourceA, sourceCards.Current?.Id);
                Assert.Equal("Fixture source a", sourceHeading.Text);
                ContextMenu menu = other.ContextMenu!;
                MenuItem details = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "plugins.details"));
                Assert.True(details.Command!.CanExecute(details.CommandParameter));
                details.Command!.Execute(details.CommandParameter);
                Layout(window);
                Assert.Equal(OneSourcePluginKey, plugins.Selected?.Key);
                Assert.True(pluginBack.IsEffectivelyVisible);
                Assert.True(sourceCards.IsEffectivelyVisible);
                Click(window, pluginBack);
                Layout(window);
                Assert.Equal(sourceC, sourceCards.Current?.Id);
                Assert.True(sourceCards.Realized(sourceC)?.IsFocused == true);
                Assert.Equal("Fixture source c", sourceHeading.Text);
            }

            await sources.ShowPlugin(sourceA, "toggle.two-sources");
            Layout(window);
            Assert.True(plugins.ShowingSourcePluginDetails && pluginBack.IsEffectivelyVisible && pluginHeading.IsFocused);
            Assert.Equal(Texts.T("sources.backToSource"), AutomationProperties.GetName(pluginBack));
            Assert.False(sourceHeading.IsEffectivelyVisible);
            PressAtFocus(window, Key.Escape);
            Assert.True(sourceHeading.IsEffectivelyVisible && !plugins.ShowingSourcePluginDetails);
            Assert.Equal(sourceA, sourceCards.Current?.Id);
            Assert.True(sourceListVisible ? sourceCards.Realized(sourceA)?.IsFocused == true : sourceHeading.IsFocused);

            plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            plugins.Select(TwoSourcePluginKey);
            Layout(window);
            string? pluginRowId = pluginCards.Current?.Id;
            Assert.NotNull(pluginRowId);
            Assert.Equal(pluginListVisible, pluginCards.IsEffectivelyVisible);
            Assert.Equal(!pluginListVisible, pluginBack.IsEffectivelyVisible);
            pluginHeading.Focusable = true;
            Assert.True(pluginHeading.Focus());
            PressAtFocus(window, Key.Escape);
            Assert.Equal(pluginListVisible, pluginHeading.IsEffectivelyVisible);
            Assert.Equal(TwoSourcePluginKey, plugins.Selected?.Key);
            Assert.Equal(pluginRowId, pluginCards.Current?.Id);
            Assert.True(pluginListVisible ? pluginHeading.IsFocused : pluginCards.Realized(pluginRowId)?.IsFocused == true);
        }
        finally
        {
            window.Close();
            sources.EndLifetime();
        }
    });

    [Fact]
    public void SourcesPageOverviewKeepsEveryIssueReachableAcrossFiltersAndLayouts() => OnUi(async () =>
    {
        using TempDirectory temp = new();
        SourcesPage sources = new();
        PluginsPage plugins = sources.PluginManagement;
        Window window = Show(sources, width: 1414);
        try
        {
            var panel = sources.FindControl<Border>("SourceOverviewPanel")!;
            var attention = sources.FindControl<TextBlock>("SourceOverviewAttention")!;
            var status = sources.FindControl<TextBlock>("SourceOverviewStatus")!;
            var activeActions = sources.FindControl<StackPanel>("SourceOverviewActions")!;
            var inactiveActions = sources.FindControl<StackPanel>("SourceOverviewInactiveActions")!;
            var inactive = sources.FindControl<Expander>("SourceOverviewInactive")!;
            var disclosure = sources.FindControl<ToggleButton>("SourceOverviewDisclosure")!;
            var heading = sources.FindControl<TextBlock>("SourceHeading")!;
            var list = sources.FindControl<PluginSelectionList>("SourceCards")!;
            var search = plugins.FindControl<TextBox>("PluginListSearch")!;
            const string firstId = TwoSourcePluginSource + "-a", healthyId = "healthy-fixture";
            var session = new DesktopSessionView([], [], [], DesktopSessionState.Ready, null);

            sources.Refresh([], session, true);
            Layout(window);
            Assert.False(panel.IsEffectivelyVisible);
            Assert.True(sources.FindControl<Button>("SourcesEmptyAdd")!.IsEffectivelyVisible);

            ProviderDescriptor healthy = new(healthyId, "Healthy fixture source", new Uri("https://healthy.example.test/"),
                ProviderCapabilities.ThreadWatch, ["healthy.example.test"], null, true);
            sources.Refresh([healthy], session, true);
            Layout(window);
            Assert.Equal(Texts.T("sources.overview.allGood", 1, 1), attention.Text);
            Assert.Empty(activeActions.Children);

            // Both plugins have a collision on source A. Only the plugin with B, D, E and F is switched on.
            var services = await TwoSourcePluginAsync(temp.Path, includeOneSource: true, ambiguousSource: true, addActiveIssues: true);
            plugins.Attach(services);
            await sources.ActivateAsync();
            Layout(window);
            Assert.True(panel.IsEffectivelyVisible && list.IsEffectivelyVisible);
            Assert.False(heading.IsEffectivelyVisible);
            Assert.InRange(list.Bounds.Width, 359, 360);
            // f83a77f0e removed the 820 dip cap so the overview/detail pane uses the remaining window width.
            Assert.True(panel.Bounds.Width > 820, $"Expected overview pane to use window width (> 820 dip), got {panel.Bounds.Width}.");
            string[] activeIds = SourceIds("b", "d", "e", "f"), inactiveIds = SourceIds("a", "c");
            string[] issueIds = activeIds.Concat(inactiveIds).Order(StringComparer.Ordinal).ToArray();
            var problemRows = list.Matches.Where(row => row.Warning).ToArray();
            Assert.Equal(issueIds, problemRows.Select(row => row.Id).Order(StringComparer.Ordinal));
            Assert.All(problemRows, row => Assert.Equal(activeIds.Contains(row.Id), row.Enabled ?? row.Active));
            Assert.Contains(Texts.Count("sources.overview.attentionActive", 4), status.Text);
            Assert.EndsWith(" · 0 with a failed last fetch", attention.Text);
            AssertIssueRows(activeActions, activeIds);
            AssertIssueRows(inactiveActions, inactiveIds);
            Assert.False(inactive.IsExpanded);

            var profile = await services.ProfileStore.ReadAsync();
            string enabledId = Assert.Single(profile.Plugins, plugin => plugin.Enabled).PluginId;
            await services.ProfileStore.SetEnabledAsync(enabledId, false, profile.Revision);
            await plugins.RefreshAsync();
            Layout(window);
            Assert.Equal(Texts.Count("sources.overview.attentionOff", 6), status.Text);
            Assert.EndsWith(" · 0 with a failed last fetch", attention.Text);
            Assert.Equal(attention.Text, sources.FindControl<TextBlock>("SourceOverviewSummary")!.Text);
            Assert.Empty(activeActions.Children);
            AssertIssueRows(inactiveActions, issueIds);

            var disabledProfile = await services.ProfileStore.ReadAsync();
            await services.ProfileStore.SetEnabledAsync(enabledId, true, disabledProfile.Revision);
            await plugins.RefreshAsync();
            Layout(window);
            AssertIssueRows(activeActions, activeIds);

            Assert.True(search.Focus());
            window.KeyTextInput(firstId);
            Layout(window);
            Assert.Equal(firstId, Assert.Single(list.Matches).Id);
            AssertIssueRows(activeActions, activeIds);

            var header = Assert.Single(inactive.GetVisualDescendants().OfType<ToggleButton>());
            Assert.True(header.Focus());
            PressAtFocus(window, Key.Enter);
            Assert.True(inactive.IsExpanded);
            Button action = Assert.Single(inactiveActions.GetVisualDescendants().OfType<Button>(), button => Equals(button.Tag, firstId));
            Assert.Equal(Texts.T("sources.overview.conflict"), AutomationProperties.GetHelpText(action));
            Assert.Contains(CommandCatalog.Label("plugins.details"), AutomationProperties.GetName(action));
            Assert.True(action.Focus());
            PressAtFocus(window, Key.Enter);
            Assert.Equal("Fixture source a", heading.Text);
            Assert.True(heading.IsFocused && list.IsEffectivelyVisible);
            Assert.False(panel.IsEffectivelyVisible);
            Assert.True(sources.FindControl<WorkspaceBanner>("SourceAttentionBanner")!.IsEffectivelyVisible);

            Click(window, sources.FindControl<Button>("SourceShowOverview")!);
            Assert.True(panel.IsEffectivelyVisible);
            Assert.Equal(firstId, search.Text);
            Assert.True(list.Realized(firstId)?.IsFocused == true);

            Assert.True(search.Focus());
            search.SelectAll();
            window.KeyTextInput("no-source-matches-this");
            Layout(window);
            Assert.True(panel.IsEffectivelyVisible && search.IsFocused);
            Assert.Empty(list.Matches);
            Assert.True(sources.FindControl<TextBlock>("SourcesListNoMatches")!.IsEffectivelyVisible);

            window.Width = 800;
            Layout(window);
            Assert.Equal(8, sources.FindControl<Grid>("SourcesSplit")!.RowSpacing);
            Assert.False(sources.FindControl<TextBlock>("SourceOverviewTitle")!.IsVisible);
            Assert.False(attention.IsVisible);
            Assert.True(disclosure.IsEffectivelyVisible);
            Assert.False(activeActions.IsEffectivelyVisible);
            Assert.True(disclosure.Focus());
            PressAtFocus(window, Key.Space);
            Assert.True(activeActions.IsEffectivelyVisible);
            Click(window, plugins.FindControl<Button>("PluginListReset")!);
            Assert.Equal(7, list.Matches.Count);
            Click(window, list.Realized(firstId)!);
            Assert.True(heading.IsFocused);
            Assert.False(list.IsEffectivelyVisible);
            PressAtFocus(window, Key.Escape);
            Assert.True(list.IsEffectivelyVisible && list.Realized(firstId)?.IsFocused == true);
            Assert.True(disclosure.IsEffectivelyVisible);
            Assert.False(heading.IsEffectivelyVisible);

            void AssertIssueRows(StackPanel panel, string[] ids)
            {
                Assert.Equal(ids.Length, panel.Children.Count);
                Assert.Equal(ids, panel.Children.Select(SourceIdOf).Order(StringComparer.Ordinal));

                string SourceIdOf(Control child)
                {
                    var row = Assert.IsAssignableFrom<Panel>(Assert.IsType<Border>(child).Child);
                    string? name = Assert.IsType<TextBlock>(row.Children[0]).Text;
                    string sourceId = Assert.Single(problemRows, problem => problem.Name == name).Id;
                    Assert.All(row.Children.OfType<Button>(), action => Assert.Equal(sourceId, action.Tag));
                    return sourceId;
                }
            }
        }
        finally
        {
            window.Close();
            sources.EndLifetime();
        }

        static string[] SourceIds(params string[] suffixes) => suffixes.Select(suffix => TwoSourcePluginSource + "-" + suffix).ToArray();
    });

    [Fact]
    public void PluginSelectionKeepsItsSwitchInBoundsAndUsesOneKeyboardStop() => OnUi(() =>
    {
        var list = new PluginSelectionList { Width = 360 };
        var first = new PluginListRow("first", "first", PluginListGroup.Chans, "Eine außergewöhnlich lange Quellenbezeichnung",
            "", "Экспериментальный", false, false, false, false);
        var second = first with { Id = "second", Group = PluginListGroup.Boorus, Name = "Second", Status = "", Details = "Signature needs review", Warning = true };
        var before = new Button { Content = "Before" };
        var after = new Button { Content = "After" };
        var grid = new Grid { RowDefinitions = new("Auto,*,Auto"), Children = { before, list, after } };
        Grid.SetRow(list, 1);
        Grid.SetRow(after, 2);
        Window window = Show(grid);
        try
        {
            string? toggled = null;
            list.ToggleRequested += (row, _) => toggled = row.Id;
            list.Present([first, second], searching: false);
            Layout(window);
            var row = Assert.IsType<ListBoxItem>(list.Realized(first.Id));
            var other = Assert.IsType<ListBoxItem>(list.Realized(second.Id));
            ToggleSwitch Switch(ListBoxItem item) => Assert.Single(item.GetVisualDescendants().OfType<ToggleSwitch>());
            double Right(ToggleSwitch toggle) => toggle.TranslatePoint(default, list)!.Value.X + toggle.Bounds.Width;
            Assert.InRange(Switch(row).Bounds.Width, 39, 41);
            Assert.InRange(Right(Switch(row)), 320, 359);
            Assert.Equal(Right(Switch(row)), Right(Switch(other)), 1);
            Assert.Contains(second.Details, AutomationProperties.GetName(other), StringComparison.Ordinal);
            Assert.Equal(second.Details, ToolTip.GetTip(Assert.Single(other.GetVisualDescendants().OfType<Panel>(),
                panel => panel.MaxWidth == 150)));

            Assert.True(before.Focus());
            PressAtFocus(window, Key.Tab);
            Assert.True(list.IsKeyboardFocusWithin);
            PressAtFocus(window, Key.Home);
            Assert.True(list.Current?.IsGroup);
            PressAtFocus(window, Key.Left);
            Assert.Null(list.Realized(first.Id));
            PressAtFocus(window, Key.Right);
            PressAtFocus(window, Key.Down);
            Assert.True(list.Realized(first.Id)?.IsFocused == true);
            Assert.Equal(first.Id, list.Current?.Id);
            PressAtFocus(window, Key.Space);
            Assert.Equal(first.Id, toggled);
            PressAtFocus(window, Key.Tab);
            Assert.True(after.IsFocused);
            return Task.CompletedTask;
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Meta)]
    [InlineData(ShortcutPlatform.Windows, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Control)]
    public void ShowPluginSourcesHasAPlatformShortcut(ShortcutPlatform platform, KeyModifiers modifiers)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: platform);
        using var context = EffectiveShortcutBindings.EnterKeyContext("plugins");
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.J, KeyModifiers = modifiers }, "plugins.watches"));
    }

    [Theory]
    [InlineData("input.focus-diagnostics-search", "Primary+F")]
    [InlineData("sections.open-navigation", "Primary+Alt+J")]
    [InlineData("gallery.layout-menu", "Primary+Alt+J")]
    [InlineData("tags.quick.thread-section", "Primary+T")]
    [InlineData("plugins.actions", "Primary+Alt+J")]
    public void ToggleGesturesResolveToCommandOnMac(string command, string binding)
    {
        ShortcutGesture gesture = ShortcutGesture.Parse(binding);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(
            new ShortcutBindingsSection().Set(command, [gesture]), ShortcutPlatform.MacOS);
        ShortcutGesture effective = Assert.Single(bindings.For(command));
        Assert.True(effective.Resolve(bindings.Platform).KeyModifiers.HasFlag(KeyModifiers.Meta));
        Assert.False(effective.Resolve(bindings.Platform).KeyModifiers.HasFlag(KeyModifiers.Control));
    }

    private static GalleryEntry ImageEntry(string directory)
    {
        const string file = "picture.png";
        string path = Path.Combine(directory, file);
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
        File.WriteAllBytes(path, png);
        MediaAssetReference asset = new("picture", "picture", "original", file, path, png.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)), "", file, true);
        MediaAssetSnapshot manifest = new(directory, MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("fixture", "g", "42"), directory, asset.AssetId), manifest, asset, null, null, false, false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PluginDetailMoreIsFullyClickableAtMinimumWindowSizeInGerman(bool dark) => OnUi(async () =>
    {
        Texts.SetLanguage("de");
        using TempDirectory temp = new();
        PluginManagementServices services = await TwoSourcePluginAsync(Path.Combine(temp.Path, "plugin-fixture"));
        SourcesPage sources = new();
        PluginsPage plugins = sources.PluginManagement;
        plugins.Attach(services);
        plugins.ApplyWorkView(WorkView.Barebones, true);
        Window window = new()
        {
            Width = 640,
            Height = 480,
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
            Content = new Border { Padding = new Thickness(0, 48, 0, 78), Child = sources },
            Classes = { MotionPolicy.OffClass }
        };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await sources.ActivateAsync();
            sources.SelectSource(TwoSourcePluginSource + "-a");
            plugins.SelectSourcePlugin(TwoSourcePluginKey, details: true);
            Layout(window);
            Assert.True(plugins.ShowingSourcePluginDetails);
            Button opener = Find<Button>(window, "PluginMoreActions");
            Assert.True(opener.IsEffectivelyEnabled);
            Assert.True(opener.Focusable);

            var scroll = Find<ScrollViewer>(window, "PluginDetailsPane");
            // No draft: the footer stays out of the card (it used to show two disabled buttons and "No changed draft").
            Assert.False(Find<Border>(window, "PluginDraftFooter").IsEffectivelyVisible);
            try
            {
                await BooruTestSupport.WaitAsync(() =>
                {
                    opener.BringIntoView();
                    window.UpdateLayout();
                    return opener.IsEffectivelyVisible && opener.Bounds.Height > 0
                        && FullyInside(window, window.ClientSize)
                        && opener.GetVisualAncestors().OfType<ScrollViewer>().All(ancestor => FullyInside(ancestor, ancestor.Viewport));
                }, "the full plugin More actions button inside the detail viewport");
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException($"{error.Message}. Button={opener.Bounds.Size} at {opener.TranslatePoint(default, scroll)}, "
                    + $"viewport={scroll.Viewport}, offset={scroll.Offset}.", error);
            }

            opener.BringIntoView();
            Layout(window);
            Click(window, opener);
            ContextMenu menu = Assert.IsType<ContextMenu>(plugins.PluginActionMenu);
            Assert.True(menu.IsOpen);
            Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == "plugins.watches");

            bool FullyInside(Visual surface, Size size) => opener.TranslatePoint(default, surface) is { } point
                && point.X >= -1 && point.Y >= -1 && point.X + opener.Bounds.Width <= size.Width + 1
                && point.Y + opener.Bounds.Height <= size.Height + 1;
        }
        finally { window.Close(); }
    });

    private const string TwoSourcePluginKey = "toggle-two-sources";
    private const string OneSourcePluginKey = "toggle-one-source";
    private const string TwoSourcePluginSource = "toggle-source";

    // Passive catalog data over the real profile store: nothing is compiled, described or started.
    private static async Task<PluginManagementServices> TwoSourcePluginAsync(string root, bool includeOneSource = false,
        bool ambiguousSource = false, bool addActiveIssues = false)
    {
        Directory.CreateDirectory(root);
        SettingsSchema empty = new("1", Array.Empty<SettingDefinition>());
        SourceDescription Source(string suffix)
        {
            string id = TwoSourcePluginSource + "-" + suffix, host = id + ".example.test";
            return new(id, "Fixture source " + suffix, new Uri("https://" + host + "/"),
                SourceCapabilities.ThreadRead | SourceCapabilities.OriginalMedia,
                new[] { new UrlRoute(SourceResourceKind.Thread, host, "/{board}/thread/{thread}", IsCanonical: true) },
                new[] { new HttpHostDeclaration(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia) }, empty);
        }
        PluginDescription description = new("toggle.two-sources", "Two fixture sources", "1.0.0", SdkContract.Version,
            "Reads two fixture sites.", new[] { Source("a"), Source("b") }, Array.Empty<FilterDescription>(), empty,
            Array.Empty<InformationEntry>());
        PluginProfileStore store = new(root, pluginId => !addActiveIssues || pluginId == description.PluginId);
        List<PluginCandidateObservation> observations = [];
        List<PluginInstallationCandidate> installations = [];
        Add(TwoSourcePluginKey, addActiveIssues
            ? description with { Sources = [.. description.Sources, Source("d"), Source("e"), Source("f")] }
            : description, 'a');
        if (includeOneSource)
            Add(OneSourcePluginKey, description with {
                PluginId = "toggle.one-source", Name = "One fixture source", Sources = ambiguousSource ? [Source("a"), Source("c")] : [Source("c")]
            }, 'b');
        await store.ApplyStartupAsync(observations, 0);
        return new(store, new UnusedCompiler(), new FixedInventory(installations.ToArray()),
            root, (_, _) => throw new InvalidOperationException("The menu test described a worker."),
            (_, _, _) => throw new InvalidOperationException("The menu test started a worker."),
            (_, _, _, _, _) => throw new InvalidOperationException("The menu test probed a site."));

        void Add(string key, PluginDescription plugin, char digit)
        {
            string hash = new(digit, 64), path = Path.Combine(root, key + ".cs");
            PluginArtifact artifact = new(hash, hash, Path.Combine(root, hash + ".dll"), hash, hash, hash, Array.Empty<PluginArtifactResource>());
            observations.Add(new(key, plugin.PluginId, artifact, plugin, CandidatePath: path));
            installations.Add(new(key, path, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>()));
        }
    }

    private sealed class FixedInventory(params PluginInstallationCandidate[] candidates) : IPluginInstallationInventory
    {
        public Task<PluginInventory> ScanAsync(string directory, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PluginInventory(candidates, false, Array.Empty<PluginBuildDiagnostic>()));
    }

    private sealed class UnusedCompiler : IPluginCompilationService
    {
        private static InvalidOperationException Fail() => new("The menu test invoked compilation or cache maintenance.");
        public Task<PluginBuildResult> BuildAsync(string sourcePath, IReadOnlyList<PluginResourceInput>? resources = null,
            CancellationToken cancellationToken = default) => throw Fail();
        public Task<PluginArtifact?> FindArtifactAsync(string executionRevision, CancellationToken cancellationToken = default) => throw Fail();
        public Task<PluginCacheCleanupResult> CleanupAsync(IReadOnlySet<string> retainedExecutionRevisions,
            IReadOnlySet<string> retainedCompilationFingerprints, TimeSpan minimumAge,
            CancellationToken cancellationToken = default) => throw Fail();
    }

    // Tags of the medium and of its thread over a real store, so the thread tag field is editable.
    private sealed class StoreGalleryTags(GalleryEntry entry, PrivateTagStore store, GalleryEntry? untaggable = null) : IGalleryTagPanelOwner
    {
        private readonly MediaTagSubject _subject = new MediaTagSubject.Bound(MediaLibraryFilterEngine.TagTarget(QuickTagSurfaceTests.Entry("a", 'a'))!);
        public IReadOnlyList<GalleryEntry> Entries { get; } = [entry];
        public GalleryTagPanelPosition? Position => null;
        public TagRecentList Recent { get; } = new();
        public QuickTagOptions Options => QuickTagOptions.Default;
        public TagContextOptions ContextOptions => TagContextOptions.Default;
        public MediaTagSubject? SubjectOf(GalleryEntry selected, out string? unavailableReason)
        {
            unavailableReason = null;
            return _subject;
        }
        public IQuickTagTarget? OpenTarget(GalleryEntry selected, out string? unavailableReason)
        {
            if (selected.EntryKey == untaggable?.EntryKey)
            {
                unavailableReason = "Cannot be tagged";
                return null;
            }
            unavailableReason = null;
            return QuickTagTarget.For(QuickTagSurfaceTests.Single(store, QuickTagSurfaceTests.Entry("a", 'a')));
        }
        public IQuickTagTarget? OpenSelectionTarget(IReadOnlyList<MediaTagSubject> subjects, out string? unavailableReason,
            Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite = null) =>
            OpenTarget(Entries[0], out unavailableReason);
        public BooruCatalogSnapshot? ReadSourceTags() => null;
        public GalleryThreadTagModel OpenThreadTags(ResourceId thread, Func<bool> allowsWrite, CancellationToken writeToken) => new(thread,
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
            (name, token) =>
            {
                PrivateTagCommit tag = store.Define(name, token: token);
                return Task.FromResult(store.SetThread(tag.Tag, thread, true, token: token));
            },
            (tag, token) => Task.FromResult(store.SetThread(tag, thread, false, token: token)), writeToken);
        public void OpenAdvanced(GalleryEntry selected) => throw new NotSupportedException();
    }

    private sealed class UnavailableGalleryTags(GalleryEntry entry) : IGalleryTagPanelOwner
    {
        public IReadOnlyList<GalleryEntry> Entries { get; } = [entry];
        public GalleryTagPanelPosition? Position => null;
        public TagRecentList Recent { get; } = new();
        public QuickTagOptions Options => QuickTagOptions.Default;
        public TagContextOptions ContextOptions => TagContextOptions.Default;
        public MediaTagSubject? SubjectOf(GalleryEntry selected, out string? unavailableReason)
        {
            unavailableReason = "No tag store";
            return null;
        }
        public IQuickTagTarget? OpenTarget(GalleryEntry selected, out string? unavailableReason)
        {
            unavailableReason = "No tag store";
            return null;
        }
        public IQuickTagTarget? OpenSelectionTarget(IReadOnlyList<MediaTagSubject> subjects, out string? unavailableReason,
            Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite = null) =>
            OpenTarget(Entries[0], out unavailableReason);
        public BooruCatalogSnapshot? ReadSourceTags() => null;
        public GalleryThreadTagModel OpenThreadTags(ResourceId thread, Func<bool> allowsWrite, CancellationToken writeToken) => new(thread,
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Unavailable, null, "No tag store"),
            (_, _) => throw new NotSupportedException(), (_, _) => throw new NotSupportedException(), writeToken);
        public void OpenAdvanced(GalleryEntry selected) => throw new NotSupportedException();
    }

    private static void OnUi(Func<Task> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        WorkspaceFocusInput.Install();
        BooruComponentDispatcher.Wait(test());
    });

    private static Window Show(Control page, double width = 1100)
    {
        Window window = new() { Width = width, Height = 850, Content = page, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        Layout(window);
        return window;
    }

    private static void VerifyPopup(Window window, Button opener, Func<bool> isOpen,
        Action<string>? logRoute = null, Action? reopenParent = null, Control? returnFocus = null, bool focusable = false,
        Control? alternateReturnFocus = null)
    {
        Assert.Equal(focusable, opener.Focusable);
        Assert.False(isOpen());
        Click(TopLevel.GetTopLevel(opener) ?? window, opener);
        Assert.True(isOpen());
        PopupContentAssertions.Opened<Control>(window, opener);
        Assert.Equal(Texts.T("shortcuts.group.expanded"), AutomationProperties.GetItemStatus(opener));
        string route = TracePopupClick(window, opener);
        logRoute?.Invoke(route);
        Assert.False(isOpen(), route);
        AssertReturnFocus();
        if (!opener.IsAttachedToVisualTree()) reopenParent?.Invoke();
        Click(TopLevel.GetTopLevel(opener) ?? window, opener);
        Assert.True(isOpen());
        PressAtFocus(window, Key.Escape);
        Assert.False(isOpen());
        Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(opener));
        AssertReturnFocus();

        void AssertReturnFocus()
        {
            IInputElement? focused = window.FocusManager?.GetFocusedElement();
            if (returnFocus != null && (alternateReturnFocus == null || !ReferenceEquals(alternateReturnFocus, focused)))
                Assert.Same(returnFocus, focused);
        }
    }

    private static string TracePopupClick(Window window, Button opener)
    {
        Popup? before = AnchoredPopup(window.OpenedPopups);
        List<string> route = [PopupState("Before", before)];
        int clicks = 0, opened = 0, closed = 0;
        window.AddHandler(InputElement.PointerPressedEvent, LogPointer,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, LogPointer,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        opener.AddHandler(Button.ClickEvent, LogClick, handledEventsToo: true);
        if (before != null)
        {
            before.Opened += OnOpened;
            before.Closed += OnClosed;
        }
        try
        {
            Click(TopLevel.GetTopLevel(opener) ?? window, opener);
            Popup? after = AnchoredPopup(window.OpenedPopups);
            if (after != null && !ReferenceEquals(after, before)) opened++;
            route.Add(PopupState("After", after));
            route.Add($"Click={clicks}, Opened={opened}, Closed={closed}");
        }
        finally
        {
            window.RemoveHandler(InputElement.PointerPressedEvent, LogPointer);
            window.RemoveHandler(InputElement.PointerReleasedEvent, LogPointer);
            opener.RemoveHandler(Button.ClickEvent, LogClick);
            if (before != null)
            {
                before.Opened -= OnOpened;
                before.Closed -= OnClosed;
            }
        }
        return string.Join(Environment.NewLine, route);

        void LogPointer(object? sender, PointerEventArgs e) => LogEvent(e);

        void LogClick(object? sender, RoutedEventArgs e)
        {
            clicks++;
            LogEvent(e);
        }

        void LogEvent(RoutedEventArgs e) =>
            route.Add($"{e.RoutedEvent?.Name} {e.Route}: Source={e.Source?.GetType().Name ?? "<none>"}, Handled={e.Handled}");

        void OnOpened(object? sender, EventArgs e) => opened++;
        void OnClosed(object? sender, EventArgs e) => closed++;

        Popup? AnchoredPopup(IEnumerable<Popup> popups)
        {
            foreach (Popup popup in popups)
            {
                if (popup.Child is ToolTip) continue;
                if (ReferenceEquals(popup.PlacementTarget, opener)) return popup;
                if (AnchoredPopup(popup.OpenedPopups) is { } nested) return nested;
            }
            return null;
        }

        string PopupState(string phase, Popup? popup) =>
            $"{phase}: OpenedPopups.Count={window.OpenedPopups.Count}, OverlayPopupHost={popup?.IsUsingOverlayLayer}, " +
            $"popup.Child={popup?.Child?.GetType().Name ?? "<none>"}, opener.Attached={opener.IsAttachedToVisualTree()}, " +
            $"opener.Bounds={BoundsInWindow(opener)}, menu.Bounds={BoundsInWindow(popup?.Child)}";

        string BoundsInWindow(Visual? visual)
        {
            if (visual == null) return "<none>";
            if (!visual.IsAttachedToVisualTree() || visual.TranslatePoint(default, window) is not { } topLeft ||
                visual.TranslatePoint(new Point(visual.Bounds.Width, visual.Bounds.Height), window) is not { } bottomRight)
                return "<nicht eingehängt>";
            return new Rect(topLeft, bottomRight).ToString();
        }
    }

    private static ContextMenu? MenuFor(Window window, Button opener) => window.OpenedPopups
        .Where(popup => ReferenceEquals(popup.PlacementTarget, opener))
        .Select(popup => popup.Child).OfType<ContextMenu>().SingleOrDefault();

    private static T Find<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(),
            control => AutomationProperties.GetAutomationId(control) == id);

    private static void Click(TopLevel root, Control control, double? y = null)
    {
        Assert.True(control.IsEffectivelyVisible);
        Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, y ?? control.Bounds.Height / 2), root)!.Value;
        root.MouseMove(point);
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        Layout(root);
    }

    private static void PressAtFocus(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        TopLevel root = window.FocusManager?.GetFocusedElement() is Visual focused
            ? TopLevel.GetTopLevel(focused) ?? window : window;
        Press(root, key, modifiers, window);
        Layout(window);
    }

    internal static void PressCommand(Window window, string commandId)
    {
        KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(commandId));
        PressAtFocus(window, gesture.Key, (RawInputModifiers)gesture.KeyModifiers);
    }

    private static void Press(TopLevel root, Key key, RawInputModifiers modifiers = RawInputModifiers.None, Window? fallback = null)
    {
        root.KeyPress(key, modifiers, PhysicalKey.None, null);
        TopLevel receiver = root.PlatformImpl != null ? root : Assert.IsType<Window>(fallback);
        receiver.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Layout(receiver);
    }

    private static void Layout(TopLevel root)
    {
        Dispatcher.UIThread.RunJobs();
        root.UpdateLayout();
    }
}
