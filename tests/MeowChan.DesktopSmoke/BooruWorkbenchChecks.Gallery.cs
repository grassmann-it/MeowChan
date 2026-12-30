using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.PluginSdk;
using MeowChan.Testing;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

// Dialog gallery scene "booru-workbench": the Danbooru page hosted in the shell window (it is a page of the main window, not a tool
// window any more), opened through its real app-menu command over the fake ports of the booru-workbench smoke (no provider, queue,
// scheduler or network). Captures the idle page and one result page, then ends the page's lifetime through the service boundary.
internal static partial class BooruWorkbenchChecks
{
    private static async Task CheckAttributionAfterFilterAndRuleChangesAsync(Window owner, string shots)
    {
        const string firstId = "701", secondId = "702";
        const string firstLink = "https://example.com/art/701", secondLink = "https://example.com/art/702";
        BooruUiHarness fixture = new();
        FakeBooruSearchPort search = new() { ProviderId = DerpibooruRules.SourceId, ProviderName = "Derpibooru" };
        search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, Post(firstId, "pony", firstLink), Post(secondId, "wings", secondLink))));
        fixture.Queue.States[firstId] = BooruLocalState.Loaded;
        fixture.Queue.States[secondId] = BooruLocalState.Queued;
        SourceDescription source = new(DerpibooruRules.SourceId, "Derpibooru", new(DerpibooruRules.Origin),
            SourceCapabilities.PostSearch | SourceCapabilities.Previews | SourceCapabilities.OriginalMedia, [],
            [new(DerpibooruRules.Host, HttpHostPurpose.Metadata),
             new(DerpibooruRules.MediaHost, HttpHostPurpose.PreviewMedia | HttpHostPurpose.OriginalMedia)], new("1", []));
        BooruWorkspaceContent content = new(Rules(1, ""));
        BooruWorkbenchServices services = new(search, fixture.Queue, fixture.Watchers, fixture.Previews, fixture.Clock, fixture.Links.Actions)
        { Source = source, Content = content, SupportsWatchers = false };
        using BooruWorkbenchModel model = new(services);
        await using BooruWorkbenchView view = new(model, ownsModel: false);
        // booru-design-final 3.3: the inline gallery's credit is a fact of the Details panel beside the stage.
        view.RestoreMediaSidebar(open: true);
        Window window = new() { Content = view, Width = 1120, Height = 792, ShowInTaskbar = false };
        BooruResultViewerWindow? popout = null;
        try
        {
            window.Show(owner);
            await view.ActivateAsync();
            view.ShowQuery("pony");
            await model.Search.SubmitAsync();
            await Program.WaitUntilAsync(() => model.Search.View.Rows.Count(row => row.Preview == BooruPreviewState.Ready) == 2);
            Require(view.OpenGallery(firstId), "The first Derpibooru hit did not open in the inline gallery.");
            model.Search.SetLoadFilter(BooruLoadFilter.Saved);
            await Program.WaitUntilAsync(() => model.Search.View.VisibleRows.Length == 1 && view.Gallery.CurrentPostId == firstId);
            using (MediaNativeInput inlineInput = new(window))
            {
                var sidebar = view.MediaSidebarForTests;
                await Program.WaitUntilAsync(() => sidebar.Info.IsEffectivelyVisible && sidebar.Info.IsEffectivelyEnabled);
                if (sidebar.Info.IsChecked != true) await inlineInput.ClickAsync(sidebar.Info);
                await OpenSourceAsync(sidebar, inlineInput, firstLink, 1);
            }
            Capture(window, shots, "derpibooru-attribution-inline-saved");

            Require(view.OpenResultViewer(firstId), "The saved Derpibooru hit did not open in the popout.");
            popout = window.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
            using (MediaNativeInput popupInput = new(popout))
            {
                fixture.Queue.States[secondId] = BooruLocalState.Loaded;
                fixture.Queue.RaiseLocalStatesChanged();
                Button next = Find<Button>(popout, "BooruViewerNext");
                await Program.WaitUntilAsync(() => next.IsEffectivelyEnabled);
                await popupInput.ClickAsync(next);
                await Program.WaitUntilAsync(() => popout.CurrentPostId == secondId);
                await OpenSourceAsync(popout, popupInput, secondLink, 2);
                Capture(popout, shots, "derpibooru-attribution-popup-after-queue");
                await popupInput.ClickAsync(Find<Button>(popout, "BooruViewerPrevious"));
                await Program.WaitUntilAsync(() => popout.CurrentPostId == firstId);
            }

            content.Publish(Rules(2, "pony"));
            await Program.WaitUntilAsync(() => !popout.IsVisible && view.Gallery.CurrentPostId == secondId);
            await popout.Cleanup;
            Require(!view.OpenResultViewer(firstId), "The blocked Derpibooru hit could still open in the popout.");
            // Closing the focused popout on Xvfb does not guarantee focus returns to its owner.
            using (MediaNativeInput inlineInput = new(window))
                await OpenSourceAsync(view.MediaSidebarForTests, inlineInput, secondLink, 3);
            Capture(window, shots, "derpibooru-attribution-inline-after-blacklist");
            Require(fixture.Links.Opened.SequenceEqual(new[] { firstLink, secondLink, secondLink })
                && search.Requests == 1 && fixture.Queue.Loads.Count == 0,
                "Derpibooru attribution opened a stale or unrelated URL, or triggered another provider or queue request.");
            Console.WriteLine("SMOKE BOORU DERPIBOORU ATTRIBUTION PASS: native inline and popup clicks after Saved, queue and blacklist changes.");
        }
        finally
        {
            popout?.Close();
            if (popout is not null) await popout.Cleanup;
            window.Content = null;
            window.Close();
        }

        async Task OpenSourceAsync(Control root, MediaNativeInput input, string url, int count)
        {
            Button? button = null;
            await Program.WaitUntilAsync(() => (button = root.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(candidate => candidate.Name == "BooruAttributionSource")) is { IsEffectivelyVisible: true }
                && AutomationProperties.GetHelpText(button) == url);
            button!.BringIntoView();
            await SettleAsync(TopLevel.GetTopLevel(root) as Window);
            await Program.WaitUntilAsync(input.OwnerHasInputFocus, () => "The attribution window does not have input focus for " + url);
            await input.ClickAsync(button);
            await Program.WaitUntilAsync(() => fixture.Links.Opened.Count == count, () => "The attribution click did not open " + url);
        }

        static BooruContentProfileSnapshot Rules(long revision, string blacklist)
        {
            BooruContentSettings settings = new(BooruPostClaimRating.General, blacklist, []);
            return new(BooruContentProfileState.Ready, settings, new BooruContentFilter(revision, settings));
        }

        static BooruPostView Post(string id, string tag, string sourceLink) => BooruPostView.From(new BooruPost(
            new(DerpibooruRules.SourceId, id), BooruFieldPresence.Rating | BooruFieldPresence.Tags | BooruFieldPresence.Media
                | BooruFieldPresence.SourceClaim, new(DerpibooruRules.Origin + "images/" + id),
            Rating: BooruRating.General, RawRating: "safe",
            Tags: [new("safe", BooruTagCategory.Unknown), new(tag, BooruTagCategory.General), new("artist:fixture_artist", BooruTagCategory.Artist)],
            Media: [new(BooruMediaRole.Preview, new("https://derpicdn.net/img/2024/1/2/" + id + "/thumb.png"), ".png"),
                new(BooruMediaRole.Original, new("https://derpicdn.net/img/view/2024/1/2/" + id + ".png"), ".png", 128,
                    ExpectedMd5: "ASNFZ4mrze8BI0VniavN7w==")], SourceClaim: sourceLink));
    }

    private static async Task CheckPopoutBoundsAfterShutdownAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("booru-viewer-placement-");
        string media = Path.Combine(profile, "media");
        new Config
        {
            DownloadPath = media, AutomaticUpdateChecks = false, SaveUrlsOnExit = false, FirstRunSetupVersion = 1,
            MinimumFreeSpaceGiB = 0, CloseToTray = false, MinimizeToTray = false, WorkspaceMode = "Advanced", ShowBooruTools = true
        }.SaveConfig(profile);
        Directory.CreateDirectory(media);

        var saved = await WithPopoutAsync(async (shell, popout) =>
        {
            var initial = popout.NormalBounds;
            popout.Width = Math.Max(popout.MinWidth, popout.Width - 40);
            popout.Height = Math.Max(popout.MinHeight, popout.Height - 32);
            popout.Position += new PixelPoint(24, 20);
            await SettleAsync(popout);
            var current = popout.NormalBounds;
            Require(current is not null && current.Value.Position != initial?.Position,
                $"The test did not move the open popout. Initial {initial}, current {current}.");
            Require(shell.SessionHost.Config.ReadBooruViewerBounds() is null, "The fixture already had saved popout placement.");
            return current;
        });
        Require(Config.LoadConfig(profile).ReadBooruViewerBounds() == saved, "Shutdown lost the open popout's last normal bounds on disk.");
        var restored = await WithPopoutAsync((_, popout) => Task.FromResult(popout.NormalBounds));
        Require(restored == saved, $"A fresh profile host reopened at {restored}, expected {saved}.");
        Console.WriteLine("SMOKE booru popout: quitting with the popout open saved its normal bounds for the next profile host.");

        async Task<(Size Size, PixelPoint Position)?> WithPopoutAsync(
            Func<MainWindow, BooruResultViewerWindow, Task<(Size Size, PixelPoint Position)?>> check)
        {
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await using MainWindow shell = new(host);
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 1);
            host.BooruServices = harness.Services;
            try
            {
                shell.Show(owner);
                await host.StartAsync();
                await Program.WaitUntilAsync(() => host.State == DesktopSessionState.Ready
                    && shell.FindControl<Button>("AddUrlButton")!.IsEnabled,
                    () => $"The popout profile shell did not finish startup: {host.State}.");
                Reconcile.Invoke(shell, null);
                BooruPage page = await OpenPageAsync(shell, shell.FindControl<MenuItem>("WorkspaceMenuItem")!);
                await page.ActivateAsync();
                page.View.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                Require(page.View.OpenResultViewer("101"), "The profile's popout did not open.");
                BooruResultViewerWindow popout = shell.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
                await SettleAsync(popout);
                return await check(shell, popout);
            }
            finally
            {
                TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                shell.Closed += (_, _) => closed.TrySetResult();
                SmokeActionClick.Execute(shell.FindControl<MenuItem>("ExitMenuItem")!);
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
        }
    }

    private static async Task CheckGalleryToolbarAsync(MainWindow owner, BooruPage page, string shots)
    {
        Click(Find<Button>(page, "BooruView:101"));
        BooruGalleryPanel gallery = page.View.Gallery;
        Control band = FindById<Control>(page, BooruWorkbenchView.NoticeBandName);
        TextBox number = FindById<TextBox>(page, "BooruPageNumber");
        ItemStepper items = FindById<ItemStepper>(page, "BooruItemStepper");
        Button previous = items.Previous;
        Button next = items.Next;
        Button more = FindById<Button>(page, "BooruGalleryActions");
        string result = BooruText.SearchStatus(page.Model.Search.View, false);
        Require(!band.IsVisible && number.IsEffectivelyVisible
            && AutomationProperties.GetLiveSetting(number) == AutomationLiveSetting.Off
            && AutomationProperties.GetHelpText(number)?.Contains(result) == true,
            "The page number must keep the result status as accessible help without a second announcement.");
        TextBlock counter = FindById<TextBlock>(page, "BooruItemStepperValue");
        bool At(int index) => counter.Text == $"{index}/3";
        Require(At(1) && !previous.IsEnabled, "The gallery must start at the first result.");
        gallery.Stage.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        await SettleAsync(owner);
        Require(At(2) && gallery.CurrentPostId == "102", "Right on the stage did not advance the gallery.");

        // booru-design-final 3.4: with the Details panel closed, the download and the post menu sit at the top right of the stage.
        if (page.View.MediaSidebarForTests.IsVisible) Click(FindById<ToggleButton>(page, "BooruMediaToggle"));
        await SettleAsync(owner);
        Rect left = SearchLayoutBounds(previous, owner), count = SearchLayoutBounds(counter, owner);
        Rect right = SearchLayoutBounds(next, owner);
        Rect download = SearchLayoutBounds(gallery.DownloadButton, owner), split = SearchLayoutBounds(more, owner);
        Rect stage = SearchLayoutBounds(gallery.Stage, owner);
        Require(left.Width >= left.Height && right.Size == left.Size && split.Size == new Size(32, 32) && download.Size == split.Size
            && Math.Abs(split.Left - download.Right - 4) <= 1 && Math.Abs(download.Center.Y - split.Center.Y) <= 1
            && left.Right < count.Left && count.Right <= right.Left
            && stage.Contains(download) && stage.Contains(split) && stage.Right - split.Right <= 16 && download.Top - stage.Top <= 16,
            $"Gallery toolbar and stage actions are misaligned: previous={left}, count={count}, next={right}, download={download}, split={split}, stage={stage}");
        Require(gallery.DownloadButton.Classes.Contains("primary") && more.IsEffectivelyEnabled,
            "The original lacks a primary action and a usable menu.");
        Capture(owner, shots, "gallery-toolbar-light");
        WindowState before = owner.WindowState;
        ShellPresentationChecks.RequireFooter(owner, visible: true);
        Click(more);
        ContextMenu actions = more.ContextMenu ?? throw new InvalidOperationException("The post menu did not open.");
        MenuItem openPost = PostAction("BooruGalleryOpenPost");
        MenuItem openWindow = PostAction("BooruGalleryOpenWindow");
        Require(Equals(openWindow.Header, Texts.T("booru.gallery.openWindow"))
            && (ToolTip.GetTip(openPost) as string)?.Contains("/posts/102", StringComparison.Ordinal) == true,
            "The gallery menu lost its current post or popout action.");
        PostAction("window.fullscreen").Command!.Execute(null);
        actions.Close();

        MenuItem PostAction(string id) => actions.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == id);

        await Program.WaitUntilAsync(() => owner.WindowState == WindowState.FullScreen);
        ShellPresentationChecks.RequireFooter(owner, visible: false);
        gallery.Stage.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => owner.WindowState == before);
        ShellPresentationChecks.RequireFooter(owner, visible: true);
        Require(page.View.ResultView == BooruResultView.Gallery && gallery.CurrentPostId == "102",
            "Leaving fullscreen changed the Booru gallery or its current result.");
        page.View.SetResultView(BooruResultView.List, save: false);
    }

    private static async Task CheckLiveGalleryAsync(MainWindow owner, string shots)
    {
        BooruUiHarness h = new();
        h.Serve(pages: 3, perPage: 4);
        using BooruPage page = new(h.Services);
        Window window = new() { Width = 1120, Height = 792, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show(owner);
            await SettleAsync(window);
            using MediaNativeInput native = new(window);
            TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
            TabControl tabs = Find<TabControl>(page, BooruWorkbenchView.TabsName);
            Button add = Find<Button>(page, BooruWorkbenchView.NewSearchTabName);
            BooruGalleryPanel gallery = page.View.Gallery;
            var toggle = page.View.ViewToggle;
            input.Text = "cat rating:general";
            await Program.WaitUntilAsync(() => Find<Button>(page, BooruWorkbenchView.SubmitName).IsEnabled);
            Button help = Find<Button>(page, BooruWorkbenchView.SearchHelpName);
            await native.ClickAsync(help);
            await Program.WaitUntilAsync(() => help.Flyout?.IsOpen == true);
            Require(AutomationProperties.GetHelpText(help)?.Contains("Draft: cat rating:general") == true,
                "The compact help does not include the unsent draft.");
            await native.KeyAsync(MediaNativeInput.Escape);
            await Program.WaitUntilAsync(() => help.Flyout?.IsOpen == false);
            await native.ClickAsync(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 4);
            TabItem original = (TabItem)tabs.SelectedItem!;
            await CaptureNavigationMatrixAsync(window, page, shots);

            IInputElement? FocusedControl() => window.FocusManager?.GetFocusedElement();
            string[] expectedHits = ["BooruResult:101", "BooruResult:102", "BooruResult:103", "BooruResult:104"];
            Task Picture(string id, bool focused = true) => Program.WaitUntilAsync(
                () => page.View.ResultView == BooruResultView.Gallery && gallery.CurrentPostId == id && (!focused || gallery.Stage.IsFocused),
                () => $"Expected gallery post {id}, view={page.View.ResultView}, got {gallery.CurrentPostId}. Focus: {Describe(FocusedControl())}.");
            Task GridVisible() => Program.WaitUntilAsync(
                () => page.View.ResultView == BooruResultView.Grid
                    && toggle.Second.IsChecked == true
                    && page.View.TilePanel is { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 } tiles
                    && tiles.Children.Count == expectedHits.Length
                    && tiles.Children.Select(child => child.Name).SequenceEqual(expectedHits)
                    && tiles.Children.All(child => child.IsEffectivelyVisible && child.Bounds.Width > 0 && child.Bounds.Height > 0),
                () => $"Expected visible grid with 4 hits, view={page.View.ResultView}, checked={toggle.Second.IsChecked}, "
                    + $"tilePanel={(page.View.TilePanel is { } panel ? $"{panel.IsEffectivelyVisible}/{panel.Bounds}/{panel.Children.Count}" : "null")}, "
                    + $"cards=[{string.Join(", ", Cards(page, "BooruResult:").Select(card => $"{card.Name}:{card.IsEffectivelyVisible}:{card.Bounds.Width:0}x{card.Bounds.Height:0}"))}].");
            Task ListVisible() => Program.WaitUntilAsync(
                () => page.View.ResultView == BooruResultView.List
                    && toggle.First.IsChecked == true
                    && page.View.TilePanel is null
                    && Cards(page, "BooruResult:") is { Count: 4 } listCards
                    && listCards.Select(card => card.Name).SequenceEqual(expectedHits)
                    && listCards.All(card => card.IsEffectivelyVisible && card.Bounds.Width > 0 && card.Bounds.Height > 0),
                () => $"Expected visible list with 4 hits, view={page.View.ResultView}, checked={toggle.First.IsChecked}, "
                    + $"tilePanel={page.View.TilePanel is not null}, "
                    + $"cards=[{string.Join(", ", Cards(page, "BooruResult:").Select(card => $"{card.Name}:{card.IsEffectivelyVisible}:{card.Bounds.Width:0}x{card.Bounds.Height:0}"))}].");
            Task GridFocus(string id) => Program.WaitUntilAsync(
                () => page.View.ResultView == BooruResultView.Grid
                    && toggle.Second.IsChecked == true
                    && page.View.TilePanel is { IsEffectivelyVisible: true } tiles
                    && FocusedControl() is Border card && card.Name == "BooruResult:" + id
                    && ReferenceEquals(card.Parent, tiles),
                () => $"Expected grid focus on {id}, view={page.View.ResultView}, checked={toggle.Second.IsChecked}, "
                    + $"tilePanel={page.View.TilePanel is not null}. Focus: {Describe(FocusedControl())}.");
            Task ListFocus(string id) => Program.WaitUntilAsync(
                () => page.View.ResultView == BooruResultView.List
                    && toggle.First.IsChecked == true
                    && page.View.TilePanel is null
                    && FocusedControl() is Border card && card.Name == "BooruResult:" + id
                    && card.Parent is not BooruTilePanel,
                () => $"Expected list focus on {id}, view={page.View.ResultView}, checked={toggle.First.IsChecked}, "
                    + $"tilePanel={page.View.TilePanel is not null}. Focus: {Describe(FocusedControl())}.");

            await ListVisible();
            await ClickViewSegmentAsync(window, native, toggle.Second, "grid");
            await GridVisible();
            await ClickViewSegmentAsync(window, native, toggle.Third, "gallery-from-grid");
            await Picture("101");
            await native.KeyAsync(MediaNativeInput.Right);
            await Picture("102");
            await native.ClickAsync(FindById<Button>(page, "BooruNextItem"));
            await Picture("103");
            await native.KeyAsync(MediaNativeInput.Right);
            await Picture("104");
            await native.KeyAsync(MediaNativeInput.Escape);
            await GridFocus("104");

            await native.KeyAsync(MediaNativeInput.Home);
            await GridFocus("101");
            await native.KeyAsync(MediaNativeInput.Enter);
            await Picture("101");
            for (int i = 0; i < 3; i++) await native.KeyAsync(MediaNativeInput.Right);
            await Picture("104");
            await native.KeyAsync(MediaNativeInput.Escape);
            await GridFocus("104");

            // Counter-probe: entering the gallery from List returns to List with the moved hit focused.
            await ClickViewSegmentAsync(window, native, toggle.First, "list");
            await ListVisible();
            await ClickViewSegmentAsync(window, native, toggle.Third, "gallery-from-list");
            await Picture("104");
            await native.KeyAsync(MediaNativeInput.Left);
            await Picture("103");
            await native.KeyAsync(MediaNativeInput.Escape);
            await ListFocus("103");
            await native.KeyAsync(MediaNativeInput.Down);
            await ListFocus("104");
            await native.KeyAsync(MediaNativeInput.Enter);
            await Picture("104");

            Button nextPage = FindById<Button>(page, BooruWorkbenchView.NextName);
            Task NextPageAsync() => native.ClickAsync(nextPage);
            var serve = h.Search.OnSearch!;
            TaskCompletionSource pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Search.OnSearch = async (query, number, cancellationToken) =>
            {
                if (number is 2 or 3) await pageReady.Task.WaitAsync(cancellationToken);
                return await serve(query, number, cancellationToken);
            };
            nextPage.BringIntoView();
            await NextPageAsync();
            await Program.WaitUntilAsync(() => page.Model.Search.View.IsBusy);
            pageReady.SetResult();
            await Picture("201");
            await native.KeyAsync(MediaNativeInput.Right);
            await Picture("202");
            await native.KeyAsync(MediaNativeInput.Space);
            Require(gallery.SelectBox.IsChecked == true, "Space did not mark page 2's second hit.");
            await native.ClickAsync(add);
            await Program.WaitUntilAsync(() => input.IsFocused && gallery.CurrentPostId is null);
            TabItem empty = (TabItem)tabs.SelectedItem!;
            await native.ClickAsync(original);
            await Picture("202", focused: false);
            Require(gallery.SelectBox.IsChecked == true, "A visit to an empty tab lost the original mark.");
            await native.ClickAsync(Find<Button>(empty, BooruWorkbenchView.CloseSearchTabName));
            await Program.WaitUntilAsync(() => !tabs.Items.Contains(empty) && original.IsSelected);

            await native.RightClickAsync((Control)original.Header!);
            await Program.WaitUntilAsync(() => original.ContextMenu?.IsOpen == true);
            MenuItem duplicate = original.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "booru.tabs.duplicate"));
            await native.ClickAsync(duplicate);
            await Picture("202", focused: false);
            TabItem copy = (TabItem)tabs.SelectedItem!;
            Require(tabs.Items.IndexOf(copy) == tabs.Items.IndexOf(original) + 1,
                "The duplicate must be the next tab for the loaded-tab arrow-key check.");
            Require(gallery.SelectBox.IsChecked == false && page.Model.Search.View.Page == 2, "The duplicate did not take the page and cursor with an independent selection.");
            Button nextPost = FindById<Button>(page, "BooruNextItem");
            nextPost.Focus(NavigationMethod.Tab);
            await native.KeyAsync(MediaNativeInput.Space);
            await Picture("203", focused: false);
            Require(nextPost.IsFocused, "Keyboard activation of the gallery toolbar took focus from the button.");
            await native.ClickAsync(original);
            await Picture("202", focused: false);
            Require(gallery.SelectBox.IsChecked == true, "Moving in the duplicate changed the original tab.");

            pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            nextPage.BringIntoView();
            await NextPageAsync();
            await Program.WaitUntilAsync(() => page.Model.Search.View.IsBusy);
            Require(help.Focus(NavigationMethod.Tab), "Could not move focus to the search help while paging.");
            pageReady.SetResult();
            await Picture("301", focused: false);
            await SettleAsync(window);
            Require(help.IsFocused, $"The page response stole focus from the search help: {Describe(FocusedControl())}.");

            await CheckLoadedSearchTabsAsync(window, page, native, h, original, copy);
            await Picture("301", focused: false);

            window.Width = 760;
            await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - 760) <= 1);
            await SettleAsync(window);
            Rect mode = SearchLayoutBounds(toggle, window);
            Rect stage = SearchLayoutBounds(gallery.Stage, window);
            ScrollViewer results = Find<ScrollViewer>(page, "BooruResultScroll");
            Require(stage.Height > gallery.Stage.MinHeight && Math.Abs(results.Extent.Height - results.Viewport.Height) <= 1,
                $"At 760 × 792 DIP the stage and pager did not fill the available viewport: stage={stage}, viewport={results.Viewport}, extent={results.Extent}.");
            Console.WriteLine($"SMOKE booru gallery stage at 760 × 792 DIP: {stage.Height:F0} DIP.");
            window.Height = 520;
            await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Height - 520) <= 1);
            await SettleAsync(window);
            Vector offsetBeforePager = results.Offset;
            nextPage.BringIntoView();
            await SettleAsync(window);
            Rect shortMode = SearchLayoutBounds(toggle, window);
            Rect pager = SearchLayoutBounds(FindById<PageStepper>(page, "BooruPageStepper"), window);
            Rect viewport = SearchLayoutBounds(results, window);
            Require(results.Offset == offsetBeforePager && mode == shortMode && Math.Abs(shortMode.Center.Y - pager.Center.Y) <= 1
                && pager.Top >= 0 && pager.Bottom <= viewport.Top + 1,
                $"Bringing the pager into view at {window.ClientSize} changed the layout or scroll position. "
                + $"Mode before and after resize: {mode}, {shortMode}. Viewport={viewport}, pager={pager}, "
                + $"result offset before and after the pager request: {offsetBeforePager}, {results.Offset}.");

            while (page.View.SearchTabs.CanAdd)
            {
                await native.ClickAsync(add);
                await Program.WaitUntilAsync(() => input.IsFocused && string.IsNullOrEmpty(input.Text));
                await SettleAsync(window);
            }
            TabItem active = (TabItem)tabs.SelectedItem!;
            Button close = active.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("booru-tab-close"));
            ScrollViewer strip = Find<ScrollViewer>(page, "BooruTabStrip");
            double overflow = strip.Extent.Width - strip.Viewport.Width;
            Require(overflow > 0, "The filled tab strip must overflow at 760 DIP.");
            window.Width = 1920;
            await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - 1920) <= 1);
            await SettleAsync(window);
            Require(strip.Viewport.Width > 200 && SearchLayoutBounds(add, window).Right < window.ClientSize.Width,
                "The wider tab strip displaced the trailing add button.");
            window.Width = 760;
            await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - 760) <= 1);
            await SettleAsync(window);
            double stripLeft = SearchLayoutBounds(strip, window).Left;
            Rect closeBounds = SearchLayoutBounds(close, window);
            Require(strip.Offset.X > 0 && closeBounds.Left >= stripLeft
                && closeBounds.Right <= stripLeft + strip.Viewport.Width + 1
                && SearchLayoutBounds(add, window).Right <= window.ClientSize.Width,
                "The active tab's close button or the add button was clipped at 760 DIP.");
            await native.ClickAsync(close);
            await Program.WaitUntilAsync(() => !ReferenceEquals(tabs.SelectedItem, active));
            Require(h.Search.Searches.Select(search => search.Page).SequenceEqual(new[] { 1, 2, 3, 3 }) && h.Queue.Loads.Count == 0,
                "Gallery navigation or tab actions started unexpected provider work.");
            Console.WriteLine("SMOKE booru live gallery: native focus, return, paging, tab position and marks, and chrome at 760 DIP.");
        }
        finally { window.Close(); }
    }

    private static async Task CaptureNavigationMatrixAsync(Window window, BooruPage page, string shots)
    {
        string language = Texts.Language;
        double width = window.Width;
        double height = window.ClientSize.Height > 0 ? window.ClientSize.Height : window.Height;
        string? cursor = page.View.CursorPostId;
        string firstPost = Cards(page, "BooruResult:")[0].Name!["BooruResult:".Length..];
        try
        {
            foreach (string code in new[] { "en", "ru" })
            {
                Texts.SetLanguage(code);
                foreach (int size in new[] { 1280, 1920 })
                {
                    window.Width = size;
                    await WaitForWindowGeometryAsync(window, size, height);
                    page.View.RestoreMediaSidebar(open: true);
                    foreach (BooruResultView view in new[] { BooruResultView.Grid, BooruResultView.Gallery, BooruResultView.List })
                    {
                        page.View.SetResultView(view, save: false);
                        page.View.SetCursor("102");
                        if (view == BooruResultView.Gallery) page.View.OpenGallery("102");
                        await SettleAsync(window);
                        Capture(window, shots, $"navigation-{size}-{code}-{view.ToString().ToLowerInvariant()}-details");
                        if (view == BooruResultView.Gallery)
                        {
                            page.View.RestoreMediaSidebar(open: false);
                            await SettleAsync(window);
                            Capture(window, shots, $"navigation-{size}-{code}-gallery");
                            page.View.RestoreMediaSidebar(open: true);
                        }
                    }
                }
            }
        }
        finally
        {
            Texts.SetLanguage(language);
            page.View.RestoreMediaSidebar(open: false);
            page.View.OpenGallery(cursor ?? firstPost);
            page.View.SetResultView(BooruResultView.List, save: false);
            page.View.SetCursor(cursor);
            window.Width = width;
            if (window.IsVisible) await WaitForWindowGeometryAsync(window, width, height);
            else await SettleAsync(window);
        }
    }

    private static async Task WaitForWindowGeometryAsync(Window window, double width, double height)
    {
        bool Matches() => window.WindowState == WindowState.Normal
            && Math.Abs(window.ClientSize.Width - width) <= 1
            && Math.Abs(window.ClientSize.Height - height) <= 1
            && Math.Abs(window.Bounds.Width - window.ClientSize.Width) <= 1
            && Math.Abs(window.Bounds.Height - window.ClientSize.Height) <= 1;

        await SettleAsync(window);
        await Program.WaitUntilAsync(Matches,
            () => $"Window geometry did not settle to {width}x{height}: state={window.WindowState}, client={window.ClientSize}, bounds={window.Bounds}, pos={window.Position}.");
        await SettleAsync(window);
        await Program.WaitUntilAsync(Matches,
            () => $"Window geometry drifted after settling to {width}x{height}: state={window.WindowState}, client={window.ClientSize}, bounds={window.Bounds}, pos={window.Position}.");
    }

    private static async Task ClickViewSegmentAsync(Window window, MediaNativeInput native, ToggleButton segment, string label)
    {
        bool HitReady(out Rect segmentBounds, out PixelPoint segmentPixel, out string hitDescription)
        {
            segmentBounds = default;
            segmentPixel = default;
            hitDescription = "none";
            if (!window.IsVisible || !segment.IsAttachedToVisualTree() || !segment.IsArrangeValid
                || !segment.IsEffectivelyVisible || !segment.IsEffectivelyEnabled
                || segment.Bounds.Width <= 0 || segment.Bounds.Height <= 0)
                return false;
            Point localCenter = new(segment.Bounds.Width / 2, segment.Bounds.Height / 2);
            Point? windowCenter = segment.TranslatePoint(localCenter, window);
            if (windowCenter is not { } center) return false;
            segmentBounds = SearchLayoutBounds(segment, window);
            if (!new Rect(window.ClientSize).Contains(center)) return false;
            segmentPixel = segment.PointToScreen(localCenter);
            PixelPoint rootPixel = window.PointToScreen(center);
            Visual? hitVisual = window.InputHitTest(center) as Visual;
            hitDescription = Describe(hitVisual);
            return Math.Abs(segmentPixel.X - rootPixel.X) <= 1 && Math.Abs(segmentPixel.Y - rootPixel.Y) <= 1
                && hitVisual is not null && hitVisual.GetSelfAndVisualAncestors().Contains(segment);
        }

        Rect targetBounds = default;
        PixelPoint targetPixel = default;
        string targetRootHit = "none";
        PixelPoint? stablePixel = null;
        await Program.WaitUntilAsync(() =>
            {
                if (!HitReady(out Rect bounds, out PixelPoint pixel, out string hit))
                {
                    stablePixel = null;
                    return false;
                }
                bool stable = stablePixel == pixel;
                stablePixel = pixel;
                targetBounds = bounds;
                targetPixel = pixel;
                targetRootHit = hit;
                return stable;
            },
            () =>
            {
                HitReady(out Rect bounds, out PixelPoint pixel, out string hit);
                return $"Booru view segment '{label}' did not reach a stable native target at window state={window.WindowState}, "
                    + $"client={window.ClientSize}, bounds={window.Bounds}, pos={window.Position}, scale={window.RenderScaling}; "
                    + $"segmentBounds={bounds}, screen={pixel}, rootHit={hit}, visible={segment.IsEffectivelyVisible}, enabled={segment.IsEffectivelyEnabled}.";
            });

        int pressCount = 0, releaseCount = 0, clicks = 0;
        bool pressWithin = false, releaseWithin = false;
        string pressSource = "none", releaseSource = "none";
        PixelPoint? pressPixel = null, releasePixel = null;

        EventHandler<PointerPressedEventArgs> onPressed = (_, args) =>
        {
            pressCount++;
            pressSource = Describe(args.Source);
            pressPixel = window.PointToScreen(args.GetPosition(window));
            if (args.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(segment)) pressWithin = true;
        };
        EventHandler<PointerReleasedEventArgs> onReleased = (_, args) =>
        {
            releaseCount++;
            releaseSource = Describe(args.Source);
            releasePixel = window.PointToScreen(args.GetPosition(window));
            if (args.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(segment)) releaseWithin = true;
        };
        EventHandler<RoutedEventArgs> onClicked = (_, args) =>
        {
            if (ReferenceEquals(args.Source, segment)) clicks++;
        };

        window.AddHandler(InputElement.PointerPressedEvent, onPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, onReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        segment.AddHandler(Button.ClickEvent, onClicked, RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            await native.ClickAsync(segment);
            await Program.WaitUntilAsync(() => pressCount > 0 && releaseCount > 0,
                () => $"Native pointer press/release did not reach window for Booru view segment '{label}': "
                    + $"press={pressCount}, release={releaseCount}, clicks={clicks}.");
            if (pressWithin && releaseWithin)
                await Program.WaitUntilAsync(() => clicks > 0,
                    () => $"Native pointer hit Booru view segment '{label}' without raising Click: "
                        + $"press=({pressCount}, src={pressSource}, pixel={pressPixel}), "
                        + $"release=({releaseCount}, src={releaseSource}, pixel={releasePixel}).");
        }
        finally
        {
            window.RemoveHandler(InputElement.PointerPressedEvent, onPressed);
            window.RemoveHandler(InputElement.PointerReleasedEvent, onReleased);
            segment.RemoveHandler(Button.ClickEvent, onClicked);
            Console.WriteLine($"SMOKE booru view-segment '{label}': window=({window.WindowState}, client={window.ClientSize}, bounds={window.Bounds}, pos={window.Position}, scale={window.RenderScaling}), "
                + $"switch=({targetBounds}, screen={targetPixel}, rootHit={targetRootHit}), "
                + $"native=(press={pressCount}/within={pressWithin}/{pressSource}@{pressPixel}, release={releaseCount}/within={releaseWithin}/{releaseSource}@{releasePixel}, clicks={clicks}).");
        }
        Require(pressWithin && releaseWithin && clicks == 1,
            $"Native click on Booru view segment '{label}' missed its target: "
            + $"press=(within={pressWithin}, src={pressSource}, pixel={pressPixel}), "
            + $"release=(within={releaseWithin}, src={releaseSource}, pixel={releasePixel}), clicks={clicks}, "
            + $"switch=({targetBounds} @ {targetPixel}), window=(client={window.ClientSize}, bounds={window.Bounds}, pos={window.Position}).");
    }

    private static async Task CheckLoadedSearchTabsAsync(Window window, BooruPage page, MediaNativeInput native,
        BooruUiHarness harness, TabItem original, TabItem copy)
    {
        await native.ClickAsync(page.View.ViewToggle.Second);
        await Program.WaitUntilAsync(() => page.View.ResultView == BooruResultView.Grid && HasCards(3));
        Control search = page.View.SearchContent;
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Control scroll = Find<ScrollViewer>(page, "BooruResultScroll");
        int attaches = 0, detaches = 0;
        void Attached(object? sender, VisualTreeAttachmentEventArgs e) => attaches++;
        void Detached(object? sender, VisualTreeAttachmentEventArgs e) => detaches++;
        search.AttachedToVisualTree += Attached;
        search.DetachedFromVisualTree += Detached;
        try
        {
            int requests = harness.Search.Requests;
            Require(original.Focus(NavigationMethod.Tab), "Could not focus the original tab header.");
            for (int i = 0; i < 2; i++)
            {
                await native.KeyAsync(MediaNativeInput.Right);
                await Switched(copy, 2);
                await native.KeyAsync(MediaNativeInput.Left);
                await Switched(original, 3);
            }
            Require(harness.Search.Requests == requests, "Switching loaded tabs sent a new search.");
            Console.WriteLine($"SMOKE booru loaded tabs: 4 switches, search host attached {attaches} times, detached {detaches} times.");
            Require(attaches == 0 && detaches == 0 && ReferenceEquals(scroll, Find<ScrollViewer>(page, "BooruResultScroll")),
                "Switching two loaded tabs disconnected the shared search surface.");

            await native.ClickAsync(Find<Button>(page, BooruWorkbenchView.OpenWatchersName));
            await Program.WaitUntilAsync(() => page.View.Tabs.SelectedItem is TabItem selected
                && selected.Name == BooruWorkbenchView.WatchersTabName);
            TabItem watchers = (TabItem)page.View.Tabs.SelectedItem!;
            Control watcherList = Find<Control>(page, BooruWorkbenchView.WatchersName);
            await Program.WaitUntilAsync(WatchersSelected);
            Require(page.View.SearchTabs.ActiveId == (int)original.Tag! && Marker(watchers) && !Marker(original),
                "Opening the watcher pane changed the active search or left the search tab marked.");
            await native.KeyAsync(MediaNativeInput.Left);
            await Switched(copy, 2);
            Require(!watcherList.IsEffectivelyVisible, "The watcher pane stayed visible after returning to search.");
            await native.KeyAsync(MediaNativeInput.Right);
            await Program.WaitUntilAsync(WatchersSelected);
            await native.ClickAsync(Find<Button>(page, BooruWorkbenchView.CloseWatchersName));
            await Program.WaitUntilAsync(() => input.IsFocused && copy.IsSelected && HasCards(2));

            var serve = harness.Search.OnSearch!;
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Search.OnSearch = async (query, number, _) =>
            {
                await release.Task;
                return await serve(query, number, CancellationToken.None);
            };
            Task pending = page.Model.Search.GoToPageAsync(3);
            try
            {
                await Program.WaitUntilAsync(() => page.Model.Search.View.IsBusy);
                await native.ClickAsync(original);
                await Program.WaitUntilAsync(() => original.IsSelected && HasCards(3));
                await native.ClickAsync(input);
                var revision = page.Model.Search.View.ResultRevision;
                release.SetResult();
                await pending;
                await SettleAsync(window);
                Require(input.IsFocused && original.IsSelected && HasCards(3) && page.Model.Search.View.ResultRevision == revision,
                    "The inactive tab's late reply changed the active tab's results or focus.");
            }
            finally
            {
                release.TrySetResult();
                harness.Search.OnSearch = serve;
            }

            bool WatchersSelected() => watchers.IsSelected && watchers.IsFocused
                && watcherList.IsEffectivelyVisible && !input.IsEffectivelyVisible;
        }
        finally
        {
            search.AttachedToVisualTree -= Attached;
            search.DetachedFromVisualTree -= Detached;
        }
        await native.ClickAsync(page.View.ViewToggle.Third);

        bool HasCards(int pageNumber) => Cards(page, "BooruResult:").Select(card => card.Name)
            .SequenceEqual(Enumerable.Range(pageNumber * 100 + 1, 4).Select(id => "BooruResult:" + id));

        Task Switched(TabItem item, int pageNumber) => Program.WaitUntilAsync(
            () => item.IsSelected && item.IsFocused && page.View.SearchTabs.ActiveId == (int)item.Tag! && HasCards(pageNumber)
                && Marker(item) && !Marker(ReferenceEquals(item, original) ? copy : original),
            () => $"Expected tab {item.Tag}, page {pageNumber}. Selected={item.IsSelected}, focused={item.IsFocused}, "
                + $"active tab={page.View.SearchTabs.ActiveId}, page={page.Model.Search.View.Page}, "
                + $"cards=[{string.Join(", ", Cards(page, "BooruResult:").Select(card => card.Name))}], "
                + $"markers (original, copy)=({Marker(original)}, {Marker(copy)}), bars=({Bar(original)}; {Bar(copy)}).");

        static string Bar(TabItem item) => string.Join("|", item.GetVisualDescendants().OfType<Border>()
            .Where(border => border.Name == "PART_RootBorder").Select(border => border.BorderThickness + " " + border.BorderBrush));

        static bool Marker(TabItem item) => item.GetVisualDescendants().OfType<Border>()
            .Any(border => border.Name == "PART_RootBorder" && border.IsEffectivelyVisible
                && HasSelectionBar(border) && border.BorderBrush is ISolidColorBrush brush && brush.Color.A == 255);
    }

    // The selected tab carries the theme's selection bar, whatever width the theme gives it.
    private static bool HasSelectionBar(Border border) => border.TryFindResource("Workspace.Accent.SelectionBar.BottomThickness",
        border.ActualThemeVariant, out object? value) && value is Thickness bar && bar.Bottom > 0 && border.BorderThickness == bar;

    internal static async Task CaptureForDialogGalleryAsync(MainWindow owner)
    {
        BooruWorkbenchServices? overrideBefore = (BooruWorkbenchServices?)ServicesOverride.GetValue(owner.SessionHost);
        string modeBefore = owner.SessionHost.Config.WorkspaceMode;
        bool showBefore = owner.SessionHost.Config.ShowBooruTools;
        BooruPage? page = null;
        try
        {
            MenuItem menu = owner.FindControl<MenuItem>("WorkspaceMenuItem")!;
            BooruUiHarness h = new();
            h.Serve(pages: 3, perPage: 3);
            h.Watchers.Seed(
                BooruUiFixtures.Watcher("w-active", "cat blue_eyes", clock: h.Clock, hits: 6, localLinks: 5) with { LatestPostId = "9001" },
                BooruUiFixtures.Watcher("w-paused", "landscape", BooruWatcherStatus.Paused, h.Clock, hits: 2, localLinks: 2),
                BooruUiFixtures.Watcher("w-error", "ruins", BooruWatcherStatus.Error, h.Clock, errorCode: "http-network"));
            owner.SessionHost.BooruServices = h.Services;
            // As the booru-workbench smoke: the configured Advanced view shows the complete page; no visibility gate is overridden.
            await owner.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.WorkspaceMode = "Advanced";
                config.ShowBooruTools = true;
            });
            Reconcile.Invoke(owner, null);
            page = await OpenPageAsync(owner, menu);
            var stored = new BooruSearchTabTarget(h.Search.ProviderId, null, null, "cat blue_eyes");
            page.View.SearchTabs.RestoreTargets(new BooruSearchTabState(0, [stored]));
            await SettleAsync(owner);
            WorkspaceEmptyState restored = Find<WorkspaceEmptyState>(page, BooruWorkbenchView.RestoredStateName);
            Button search = Find<Button>(page, BooruWorkbenchView.RetryName);
            Require(page.Model.Search.View.NeedsLoad && restored.IsEffectivelyVisible
                && search.IsEffectivelyVisible && Equals(search.Content, Texts.T("booru.ui.search")),
                "The restored tab without cached results must show its themed empty state and offer Search.");
            DialogGallery.Record(owner, "booru-workbench-idle", "main window", "Restored Danbooru search without cached results");
            Click(search);
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 3 && Previews(page) == 3,
                () => "cards=" + Cards(page, "BooruResult:").Count + " previews=" + Previews(page));
            await SettleAsync(owner);
            Button[] downloads = page.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible
                && button.Name?.StartsWith(BooruWorkbenchView.LoadPrefix, StringComparison.Ordinal) == true).ToArray();
            Require(downloads.Length == 3 && downloads.All(button => Equals(button.Content, Texts.T("booru.ui.load"))
                && !button.Classes.Contains("primary")), "Booru list downloads must share the original download label and be secondary.");
            DialogGallery.Record(owner, "booru-workbench-results", "main window", "fake provider page, three result cards");

            // C12: the dialog gallery also needs the hosted page's provider-error state, not only
            // the idle/results surfaces. This is distinct from the shell toast/overlay scenes.
            h.Search.OnSearch = (_, _, _) => Task.FromResult(
                BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Offline, "gallery-offline"));
            Find<TextBox>(page, BooruWorkbenchView.InputName).Text = "gallery offline";
            Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => page.Model.Search.View.Status == BooruSearchStatus.Offline
                && Text(page).Contains(BooruText.SearchStatus(page.Model.Search.View, false)),
                () => "Booru offline state was not shown: " + BooruText.SearchStatus(page.Model.Search.View, false));
            await SettleAsync(owner);
            Require(Find<IconGlyph>(page, BooruWorkbenchView.StatusIconName).IsEffectivelyVisible,
                "The Booru error card must show its status symbol.");
            DialogGallery.Record(owner, "booru-workbench-error", "main window", "hosted Danbooru provider error state");
        }
        finally
        {
            // Navigation alone retains a page: the shell disposes it when the services return to the composed ones.
            try { Click(owner.FindControl<Button>("DownloadsNavigationButton")!); }
            finally
            {
                owner.SessionHost.BooruServices = overrideBefore;
                Reconcile.Invoke(owner, null);
                await owner.SessionHost.SaveViewPreferencesAsync(config =>
                {
                    config.WorkspaceMode = modeBefore;
                    config.ShowBooruTools = showBefore;
                });
                Reconcile.Invoke(owner, null);
                await SettleAsync(owner);
            }
        }
    }
}
