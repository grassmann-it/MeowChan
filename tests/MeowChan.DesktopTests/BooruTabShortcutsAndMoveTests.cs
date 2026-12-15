using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruTabShortcutsAndMoveTests
{
    [Theory]
    [InlineData(ShortcutPlatform.Windows, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Meta)]
    public void BooruTabShortcutsHaveConflictFreeDefaultsAcrossPlatforms(ShortcutPlatform platform, KeyModifiers primary)
    {
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(null, platform);
        Assert.Empty(defaults.Issues);
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 38);

        foreach (string id in new[]
        {
            BooruWorkbenchView.NewSearchTabCommand,
            BooruWorkbenchView.CloseSearchTabCommand,
            BooruWorkbenchView.PreviousSearchTabCommand,
            BooruWorkbenchView.NextSearchTabCommand
        })
        {
            Assert.Equal("booru", Assert.Single(EffectiveShortcutBindings.ExecutionContexts(id)));
            Assert.Contains(id, EffectiveShortcutBindings.YieldingDefaultCommandIds);
            Assert.Equal(Texts.T("command.navigation.booru"), CommandCatalog.ScopeHint(id));
        }

        // Primary+T opens a new Booru search tab without conflicting with thread.tags (archive/reader).
        KeyEventArgs newTab = new() { Key = Key.T, KeyModifiers = primary };
        Assert.True(defaults.Matches(newTab, BooruWorkbenchView.NewSearchTabCommand, "booru"));
        Assert.True(defaults.Matches(newTab, "thread.tags", "archive"));
        Assert.DoesNotContain("booru", EffectiveShortcutBindings.ExecutionContexts("thread.tags"));

        // Primary+W closes a Booru tab on Windows/Linux; on macOS ⌘W stays on window.close without conflict.
        KeyEventArgs closeTab = new() { Key = Key.W, KeyModifiers = primary };
        if (platform == ShortcutPlatform.MacOS)
        {
            Assert.Empty(defaults.For(BooruWorkbenchView.CloseSearchTabCommand));
            Assert.True(defaults.Matches(closeTab, "window.close"));
            // Users can still bind booru.tabs.close explicitly on macOS.
            ShortcutBindingsSection custom = new ShortcutBindingsSection()
                .Set(BooruWorkbenchView.CloseSearchTabCommand, [ShortcutGesture.Parse("Primary+Shift+W")]);
            EffectiveShortcutBindings rebound = EffectiveShortcutBindings.Build(custom, ShortcutPlatform.MacOS);
            Assert.DoesNotContain(rebound.Issues, issue => issue.BlocksSave);
            Assert.True(rebound.Matches(new KeyEventArgs { Key = Key.W, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift },
                BooruWorkbenchView.CloseSearchTabCommand, "booru"));
        }
        else
        {
            Assert.True(defaults.Matches(closeTab, BooruWorkbenchView.CloseSearchTabCommand, "booru"));
        }

        // Tab switching: Primary+PageUp/PageDown everywhere, plus ⇧⌘[ / ⇧⌘] first on macOS.
        Assert.True(defaults.Matches(new KeyEventArgs { Key = Key.PageUp, KeyModifiers = primary },
            BooruWorkbenchView.PreviousSearchTabCommand, "booru"));
        Assert.True(defaults.Matches(new KeyEventArgs { Key = Key.PageDown, KeyModifiers = primary },
            BooruWorkbenchView.NextSearchTabCommand, "booru"));
        if (platform == ShortcutPlatform.MacOS)
        {
            Assert.True(defaults.Matches(new KeyEventArgs { Key = Key.OemOpenBrackets, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift },
                BooruWorkbenchView.PreviousSearchTabCommand, "booru"));
            Assert.True(defaults.Matches(new KeyEventArgs { Key = Key.OemCloseBrackets, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift },
                BooruWorkbenchView.NextSearchTabCommand, "booru"));
        }

        // Bare single letters are rejected in Booru search input commands.
        foreach (string id in new[]
        {
            BooruWorkbenchView.NewSearchTabCommand,
            BooruWorkbenchView.CloseSearchTabCommand,
            BooruWorkbenchView.PreviousSearchTabCommand,
            BooruWorkbenchView.NextSearchTabCommand
        })
        {
            EffectiveShortcutBindings invalid = EffectiveShortcutBindings.Build(
                new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("A")]), platform);
            Assert.Contains(invalid.Issues, issue => issue.CommandId == id && issue.Reason?.Code == "booruTextInput");
        }
    }

    [Fact]
    public void TabShortcutsOpenSwitchCloseAndReopenTabs() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve();
        using BooruPage page = new(harness.Services);
        BooruWorkbenchView view = page.View;
        Window window = new() { Content = page, Width = 1000, Height = 650 };
        try
        {
            window.Show();
            Settle();
            KeyModifiers primary = ShortcutService.Current.Platform == ShortcutPlatform.MacOS
                ? KeyModifiers.Meta : KeyModifiers.Control;

            Assert.True(view.TryHandleTabShortcut(new KeyEventArgs { Key = Key.T, KeyModifiers = primary }));
            Settle();
            int first = Assert.Single(view.SearchTabs.Ids);
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));

            Assert.True(view.TryHandleTabShortcut(new KeyEventArgs { Key = Key.T, KeyModifiers = primary }));
            Settle();
            int second = Assert.IsType<int>(view.SearchTabs.ActiveId);
            Assert.NotEqual(first, second);
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "dog"));
            Settle();

            Assert.True(view.CanSwitchSearchTab);
            Assert.True(view.TryHandleTabShortcut(new KeyEventArgs { Key = Key.PageUp, KeyModifiers = primary }));
            Settle();
            Assert.Equal(first, view.SearchTabs.ActiveId);

            Assert.True(view.TryHandleTabShortcut(new KeyEventArgs { Key = Key.PageDown, KeyModifiers = primary }));
            Settle();
            Assert.Equal(second, view.SearchTabs.ActiveId);

            if (ShortcutService.Current.Platform == ShortcutPlatform.MacOS)
                Assert.True(view.CloseActiveTab());
            else
                Assert.True(view.TryHandleTabShortcut(new KeyEventArgs { Key = Key.W, KeyModifiers = primary }));
            Settle();
            Assert.Equal([first], view.SearchTabs.Ids);
            Assert.True(view.CanReopenSearchTab);

            Assert.True(view.TryHandleTabShortcut(new KeyEventArgs { Key = Key.T, KeyModifiers = primary | KeyModifiers.Shift }));
            Settle();
            Assert.Equal(2, view.SearchTabs.Ids.Count);
            Assert.Equal("dog", page.Model.Search.View.ExecutedQuery);
        }
        finally { window.Close(); }

        void Settle()
        {
            for (int pass = 0; pass < 3; pass++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
    });

    [Fact]
    public void TabContextMenuReopensClosedTabsAndMovesTabsInModelAndVisualStrip() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve();
        using BooruPage page = new(harness.Services);
        BooruWorkbenchView view = page.View;
        Window window = new() { Content = page, Width = 1000, Height = 650 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            int cat = Assert.Single(view.SearchTabs.Ids);
            Assert.True(view.TryShowQueryInNewTab("dog"));
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            int dog = Assert.IsType<int>(view.SearchTabs.ActiveId);
            Assert.True(view.TryShowQueryInNewTab("bird"));
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            int bird = Assert.IsType<int>(view.SearchTabs.ActiveId);
            Settle();

            Assert.Equal([cat, dog, bird], view.SearchTabs.Ids);
            Assert.Equal([cat, dog, bird], VisualSearchTabIds());

            // Leftmost tab: moveLeft disabled, moveRight enabled, reopen disabled when nothing was closed yet.
            TabItem catTab = Tab(cat);
            OpenMenu(catTab);
            Assert.False(MenuEntry(catTab, "booru.tabs.moveLeft").IsEnabled);
            Assert.True(MenuEntry(catTab, "booru.tabs.moveRight").IsEnabled);
            Assert.False(MenuEntry(catTab, BooruWorkbenchView.ReopenSearchTabCommand).IsEnabled);
            catTab.ContextMenu?.Close();

            // Rightmost tab: moveRight disabled, moveLeft enabled; moving left reorders model and TabControl.Items.
            TabItem birdTab = Tab(bird);
            OpenMenu(birdTab);
            Assert.False(MenuEntry(birdTab, "booru.tabs.moveRight").IsEnabled);
            MenuItem moveLeft = MenuEntry(birdTab, "booru.tabs.moveLeft");
            Assert.True(moveLeft.IsEnabled);
            moveLeft.Command!.Execute(moveLeft.CommandParameter);
            Settle();

            Assert.Equal([cat, bird, dog], view.SearchTabs.Ids);
            Assert.Equal([cat, bird, dog], VisualSearchTabIds());

            // Focused tab header: Shift+Left moves bird to the start, Shift+Right moves it back.
            birdTab = Tab(bird);
            KeyEventArgs shiftLeft = new()
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Source = birdTab,
                Key = Key.Left,
                KeyModifiers = KeyModifiers.Shift
            };
            birdTab.RaiseEvent(shiftLeft);
            Settle();
            Assert.True(shiftLeft.Handled);
            Assert.Equal([bird, cat, dog], view.SearchTabs.Ids);
            Assert.Equal([bird, cat, dog], VisualSearchTabIds());

            KeyEventArgs shiftRight = new()
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Source = birdTab,
                Key = Key.Right,
                KeyModifiers = KeyModifiers.Shift
            };
            birdTab.RaiseEvent(shiftRight);
            Settle();
            Assert.True(shiftRight.Handled);
            Assert.Equal([cat, bird, dog], view.SearchTabs.Ids);
            Assert.Equal([cat, bird, dog], VisualSearchTabIds());
            Assert.Equal(["cat", "bird", "dog"], view.SearchTabs.CaptureTargets().Tabs.Select(tab => tab!.Query));

            // Close dog via menu, then reopen from cat's context menu.
            TabItem dogTab = Tab(dog);
            OpenMenu(dogTab);
            // Check menu sections stay within MaxEntriesPerSection (and <= 5 entries per section).
            int sectionCount = 0;
            foreach (object? entry in dogTab.ContextMenu!.Items)
            {
                if (entry is Separator)
                {
                    Assert.InRange(sectionCount, 1, 5);
                    sectionCount = 0;
                }
                else if (entry is MenuItem)
                {
                    sectionCount++;
                }
            }
            Assert.InRange(sectionCount, 1, 5);
            MenuItem closeItem = MenuEntry(dogTab, BooruWorkbenchView.CloseSearchTabCommand);
            Assert.True(closeItem.IsEnabled);
            closeItem.Command!.Execute(closeItem.CommandParameter);
            Settle();
            Assert.Equal([cat, bird], view.SearchTabs.Ids);

            OpenMenu(Tab(cat));
            MenuItem reopenItem = MenuEntry(Tab(cat), BooruWorkbenchView.ReopenSearchTabCommand);
            Assert.True(reopenItem.IsEnabled);
            reopenItem.Command!.Execute(reopenItem.CommandParameter);
            Settle();
            Assert.Equal(3, view.SearchTabs.Ids.Count);
            Assert.Equal("dog", page.Model.Search.View.ExecutedQuery);
        }
        finally { window.Close(); }

        int[] VisualSearchTabIds() => view.Tabs.Items.OfType<TabItem>()
            .Where(item => item.Tag is int).Select(item => (int)item.Tag!).ToArray();

        TabItem Tab(int id) => Assert.Single(view.Tabs.Items.OfType<TabItem>(), item => item.Tag is int tag && tag == id);

        void OpenMenu(TabItem tab)
        {
            tab.ContextMenu?.Close();
            tab.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps });
        }

        MenuItem MenuEntry(TabItem tab, string id) =>
            Assert.Single(tab.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));

        void Settle()
        {
            for (int pass = 0; pass < 3; pass++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
    });

    [Fact]
    public void DragMovesTheTabAndSwitchingStillRestoresItsSourceModeAndInput() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        FakeBooruSearchPort other = new() { ProviderId = "konachan", ProviderName = "Konachan" };
        BooruWorkbenchServices alternate = new(other, harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        using BooruPage page = new(harness.Services, [harness.Services, alternate]);
        BooruWorkbenchView view = page.View;
        Window window = new() { Content = page, Width = 1280, Height = 620 };
        try
        {
            window.Show();
            window.Activate();
            Assert.True(view.TryShowQueryInNewTab("cat"));
            int first = Assert.IsType<int>(view.SearchTabs.ActiveId);
            Assert.True(view.TryShowQueryInNewTab("dog"));
            int second = Assert.IsType<int>(view.SearchTabs.ActiveId);
            Assert.True(view.TryShowQueryInNewTab("101", other));
            int third = Assert.IsType<int>(view.SearchTabs.ActiveId);
            page.Model.Search.SetMode(BooruInputMode.Post);
            ContextGestures.Settle(window);

            TabItem Tab(int id) => Assert.Single(view.Tabs.Items.OfType<TabItem>(), tab => Equals(tab.Tag, id));
            Point TitlePoint(TabItem tab, double inset) => tab.TranslatePoint(new Point(inset, tab.Bounds.Height / 2), window)!.Value;
            Point start = TitlePoint(Tab(first), 18);
            Point end = TitlePoint(Tab(third), Tab(third).Bounds.Width / 2 + 5);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            ContextGestures.Settle(window);

            Assert.Equal([second, third, first], view.SearchTabs.Ids);
            Assert.Equal([second, third, first], view.Tabs.Items.OfType<TabItem>()
                .Where(tab => tab.Tag is int).Select(tab => (int)tab.Tag!));
            view.Tabs.SelectedItem = Tab(third);
            ContextGestures.Settle(window);
            Assert.Equal(other.ProviderId, page.Model.Search.View.ProviderId);
            Assert.Equal(BooruInputMode.Post, page.Model.Search.View.Mode);
            TextBox input = Assert.Single(page.GetVisualDescendants().OfType<TextBox>(), control => control.Name == BooruWorkbenchView.InputName);
            Assert.Equal("101", input.Text);
            view.Tabs.SelectedItem = Tab(first);
            ContextGestures.Settle(window);
            Assert.Equal(harness.Search.ProviderId, page.Model.Search.View.ProviderId);
            Assert.Equal(BooruInputMode.Tags, page.Model.Search.View.Mode);
            Assert.Equal("cat", input.Text);
            Assert.Equal(0, harness.ProviderRequests + other.Requests);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TabWidthSettingsValidateAndSurviveConfigCopiesAndTransfer()
    {
        Config source = new() { BooruTabMinWidth = 130, BooruTabMaxWidth = 190 };
        source.Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruTabMinWidth = 220, BooruTabMaxWidth = 190 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruTabMinWidth = 20 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruTabMaxWidth = 800 }.Validate());

        Config normalized = JsonSerializer.Deserialize("""{"BooruTabMinWidth":700,"BooruTabMaxWidth":150}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal((150, 150), (normalized.BooruTabMinWidth, normalized.BooruTabMaxWidth));
        Config copied = new();
        copied.CopyFrom(source);
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(source);
        Config transferred = JsonSerializer.Deserialize(SettingsTransfer.Export(source, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;
        Assert.All(new[] { source.Clone(), copied, settingsCopy, transferred },
            config => Assert.Equal((130, 190), (config.BooruTabMinWidth, config.BooruTabMaxWidth)));
    }

    [Fact]
    public void ClosedTabsDepthConfigValidatesNormalizesClonesCopiesAndTransfers()
    {
        Config defaults = new();
        Assert.Equal(10, defaults.BooruClosedTabsDepth);
        Assert.Equal(1, Config.BooruClosedTabsDepthMinimum);
        Assert.Equal(50, Config.BooruClosedTabsDepthMaximum);
        defaults.Validate();

        new Config { BooruClosedTabsDepth = 1 }.Validate();
        new Config { BooruClosedTabsDepth = 50 }.Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruClosedTabsDepth = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruClosedTabsDepth = 51 }.Validate());

        Config clampedLow = JsonSerializer.Deserialize("""{"BooruClosedTabsDepth":0}""", ConfigJsonContext.Default.Config)!;
        Config clampedHigh = JsonSerializer.Deserialize("""{"BooruClosedTabsDepth":99}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(1, clampedLow.BooruClosedTabsDepth);
        Assert.Equal(50, clampedHigh.BooruClosedTabsDepth);

        Config source = new() { BooruClosedTabsDepth = 25 };
        Assert.Equal(25, source.Clone().BooruClosedTabsDepth);
        Config copied = new();
        copied.CopyFrom(source);
        Assert.Equal(25, copied.BooruClosedTabsDepth);
        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(source);
        Assert.Equal(25, settingsCopied.BooruClosedTabsDepth);

        Config transferred = JsonSerializer.Deserialize(
            SettingsTransfer.Export(source, "1.2.0").ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.Equal(25, transferred.BooruClosedTabsDepth);
    }

    [Fact]
    public void ClosedTabsDepthSettingShowsInEditorAndResetsToDefault() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new() { BooruClosedTabsDepth = 25 };
        using SettingsEditor editor = new(config);
        editor.IsAvailable = true;
        SettingsNumberInput input = Assert.IsType<SettingsNumberInput>(editor.FindControl<SettingsNumberInput>("BooruClosedTabsDepthInput"));
        Assert.Equal("BooruClosedTabsDepthInput", AutomationProperties.GetAutomationId(input));
        Assert.Equal((decimal)Config.BooruClosedTabsDepthMinimum, input.Minimum);
        Assert.Equal((decimal)Config.BooruClosedTabsDepthMaximum, input.Maximum);
        Assert.Equal((decimal?)25, input.Value);
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));

        ContextMenuBuilder? rowMenu = editor.ComposeRowMenu(input);
        Assert.NotNull(rowMenu);
        ContextMenuEntry reset = Assert.Single(rowMenu.ToModel().Entries, entry => entry.CommandId == SettingsRowMenu.Reset);
        Assert.True(reset.Available);
        reset.Invoke!();
        Assert.Equal((decimal?)Config.BooruClosedTabsDepthDefault, input.Value);

        editor.BooruClosedTabsDepth = 3;
        input.Value = 3;
        editor.ResetDraft(SettingsEditor.SettingsResetScope.ReadingMedia);
        Assert.Equal((decimal?)Config.BooruClosedTabsDepthDefault, input.Value);
        Assert.Equal((decimal?)Config.BooruClosedTabsDepthDefault, editor.BooruClosedTabsDepth);
    });
}
