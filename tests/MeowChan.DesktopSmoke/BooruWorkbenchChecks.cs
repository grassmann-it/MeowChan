using MeowChan.Desktop.Feedback;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

// Root scenario "booru-workbench": the hosted Danbooru page opened through its real app-menu command over
// fake ports. No provider, queue, scheduler or network exists in this run; every fake counts its calls.
internal static partial class BooruWorkbenchChecks
{
    internal static async Task CapturePrefixedTabsAsync(MainWindow owner)
    {
        BooruUiHarness fixture = new();
        fixture.Serve(pages: 1, perPage: 3);
        using BooruPage page = new(fixture.Services);
        Window window = new() { Content = page, Width = 1040, Height = 720, Title = page.View.TitleText };
        try
        {
            window.Show(owner);
            page.ApplyWorkView(WorkView.Advanced, viewChanged: true);
            Require(page.View.TryShowQueryInNewTab("landscape", fixture.Search, isSafebooru: true),
                "The fixture could not open its Safebooru search tab.");
            await page.View.SubmitSearchAsync();
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 3);
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                await Program.WaitUntilAsync(() => window.ActualThemeVariant == theme);
                window.UpdateLayout();
                Require(page.GetVisualDescendants().OfType<TabItem>().Any(tab => tab.IsEffectivelyVisible
                    && AutomationProperties.GetName(tab) == "Safe: landscape"), "The prefixed tab title was not visible.");
                Program.CaptureWindow(window, $"smoke-booru-tab-prefix-{theme.ToString().ToLowerInvariant()}.png");
            }
        }
        finally { window.Close(); }
    }

    internal static async Task RunAsync(MainWindow owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_DOGFOOD_SHOTS") is { Length: > 0 } dogfoodShots)
        {
            await CaptureDogfoodDetailsAsync(owner, dogfoodShots);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_SIDEBAR_SHOTS") is { Length: > 0 } sidebarShots)
        {
            await CaptureMediaSidebarAsync(owner, sidebarShots);
            return;
        }
        string originalLanguage = Texts.Language;
        ThemeVariant? originalTheme = Application.Current!.RequestedThemeVariant;
        string shots = Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_SHOTS") ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(shots);
        BooruPage? page = null;
        // A null override must keep following the production composition after this fixture ends.
        BooruWorkbenchServices? overrideBefore = (BooruWorkbenchServices?)ServicesOverride.GetValue(owner.SessionHost);
        string modeBefore = owner.SessionHost.Config.WorkspaceMode;
        bool showBefore = owner.SessionHost.Config.ShowBooruTools;
        Exception? primaryFailure = null;
        try
        {
            Texts.SetLanguage("en");
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            // Focused fixture scene: MEOWCHAN_BOORU_WORKBENCH_ONLY=1 plus
            // MEOWCHAN_BOORU_VIEWER_CHECKS=only. "skip" replays the older workbench checks
            // without the viewer fixture, so unrelated native-repair failures can be compared.
            string? viewerChecks = Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_VIEWER_CHECKS");
            if (viewerChecks == "video")
            {
                await BooruResultViewerChecks.RunVideoAsync(owner);
                return;
            }
            if (viewerChecks != "skip") await BooruResultViewerChecks.RunAsync(owner);
            if (viewerChecks == "only") return;
            await CheckLocalLoadFilterAndFollowTagAsync(owner, shots);
            await CheckAttributionAfterFilterAndRuleChangesAsync(owner, shots);
            MenuItem menu = owner.FindControl<MenuItem>("WorkspaceMenuItem")!;
            await CheckMenuHiddenWithoutPortsAsync(owner, menu);

            BooruUiHarness h = new();
            h.Serve(pages: 3, perPage: 3);
            h.Watchers.Seed(
                BooruUiFixtures.Watcher("w-active", "cat blue_eyes", clock: h.Clock, hits: 6, localLinks: 5) with { LatestPostId = "9001" },
                BooruUiFixtures.Watcher("w-paused", "landscape", BooruWatcherStatus.Paused, h.Clock, hits: 2, localLinks: 2),
                BooruUiFixtures.Watcher("w-cooling", "scenery sky", BooruWatcherStatus.Cooldown, h.Clock,
                    cooldownUntil: h.Clock.GetUtcNow() + TimeSpan.FromMinutes(7), hits: 1, localLinks: 1),
                BooruUiFixtures.Watcher("w-error", "ruins", BooruWatcherStatus.Error, h.Clock, errorCode: "http-network"));
            owner.SessionHost.BooruServices = h.Services;
            // The old standalone tool exposed all actions. Exercise that same complete surface on
            // the page through its configured Advanced view, never by overriding a visibility gate.
            await owner.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.WorkspaceMode = "Advanced";
                config.ShowBooruTools = true;
            });
            Reconcile.Invoke(owner, null);

            page = await OpenPageAsync(owner, menu);
            Require(h.Search.Requests == 0 && h.Queue.Loads.Count == 0 && h.Watchers.Checks == 0,
                "Opening the page made a provider, queue or check request.");
            Require(h.Watchers.Calls.All(call => call == "list"), "Opening the page did more than read the watcher list.");
            WorkspaceEmptyState idle = Find<WorkspaceEmptyState>(page, "BooruNewTabState");
            Require(idle.IsEffectivelyVisible && idle.Title == Texts.T("booru.empty.newTab.title", page.Model.Search.View.ProviderName)
                && idle.Sentence?.Text == Texts.T("booru.empty.newTab.example", "cat blue_eyes"),
                "A fresh tab must show its source and an example before the first search.");
            TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
            string searchNote = Texts.T("booru.ui.noFilterNote");
            Require(!Text(page).Contains(searchNote)
                && AutomationProperties.GetHelpText(input)?.Contains(searchNote, StringComparison.Ordinal) == true,
                "The no-rating-filter note belongs to the search field's help.");
            Require(ToolTip.GetTip(input) is null, "The idle search field has a tooltip.");
            Require(!Text(page).Contains("18+"), "An 18+ notice appeared.");
            TextBlock heading = page.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => AutomationProperties.GetHeadingLevel(block) == 1);
            Require(heading.IsEffectivelyVisible && heading.Bounds.Height == 0 && heading.Opacity == 0
                && heading.Text == Texts.T("nav.booru") && AutomationProperties.GetName(page.View) == heading.Text
                && owner.Title == heading.Text + " – MeowChan"
                && page.View.Header.IsVisualAncestorOf(page.View.Tabs),
                "Booru lost its accessible page name or the tabs moved out of the action row.");
            ContentControl pageHost = owner.FindControl<ContentControl>("BooruPageHost")!;
            Require(page.Bounds.Width > 0 && page.Bounds.Height > 0
                && page.Bounds.Width <= pageHost.Bounds.Width + 1 && page.Bounds.Height <= pageHost.Bounds.Height + 1,
                "The Danbooru page does not fit its shell viewport: " + page.Bounds + " in " + pageHost.Bounds);
            if (owner.Screens.ScreenFromWindow(owner) is { } screen)
                Require(owner.Bounds.Height * owner.RenderScaling <= screen.WorkingArea.Height + 1
                    && owner.Bounds.Width * owner.RenderScaling <= screen.WorkingArea.Width + 1,
                    "The Danbooru shell is larger than the working area: " + owner.Bounds + " on " + screen.WorkingArea);

            // ---- search: the query is visible exactly as sent -------------------------------------------------------
            // This state walkthrough deliberately reuses a single search tab.
            await CheckSearchRowResizeAsync(owner, shots);
            await CheckLiveGalleryAsync(owner, shots);
            await CheckPopoutBoundsAfterShutdownAsync(owner);
            await CheckTabStripAsync(owner, page, shots);
            await CheckInvalidInputAsync(page, input);
            input.Text = "cat blue_eyes";
            await Program.WaitUntilAsync(() => AutomationProperties.GetHelpText(input)!.Contains("Draft: cat blue_eyes"),
                () => "the unsent query was not shown as a draft");
            Require(!AutomationProperties.GetHelpText(input)!.Contains(Texts.T("booru.ui.query.sent", string.Empty)), "The draft was shown as a submitted query.");
            Require(h.Search.Requests == 0, "Typing into the field sent a request.");
            Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 3 && Previews(page) == 3,
                () => "cards=" + Cards(page, "BooruResult:").Count + " previews=" + Previews(page));
            Require(h.Search.Searches.Single() == ("cat blue_eyes", 1), "The search did not send the exact query.");
            BooruSearchView searchView = page.Model.Search.View;
            int sourceLimit = BooruSourceTagSearch.MaximumTagsFor(searchView.ProviderId, page.Model.Search.ProfileFor(searchView));
            Require(!AutomationProperties.GetHelpText(input)!.Contains("Draft:")
                && AutomationProperties.GetHelpText(input)!.Contains(Texts.T("booru.ui.query.sent", "cat blue_eyes"))
                && AutomationProperties.GetHelpText(input)!.Contains(Texts.T("booru.ui.query.hint.tagLimit", sourceLimit)),
                "The submitted query and syntax guidance must remain in the search field's accessible help.");
            Require(!h.Search.Searches[0].Query.Contains("rating"), "A rating term was added to the query.");
            string text = Text(page);
            await SettleAsync(owner);
            Require(text.Contains("Post #101", StringComparison.Ordinal), "Result card lacks the post number.");
            Require(AutomationProperties.GetName(FindById<Button>(page, BooruWorkbenchView.NextName)) == CommandCatalog.Label("pagination.next")
                    && FindById<PageStepper>(page, "BooruPageStepper").DisplayText == "1",
                "The pager did not offer to load more when the last page was unknown.");
            Require(FindById<TextBox>(page, "BooruPageNumber").IsEffectivelyVisible && searchView.PagerLimits.PostsPerPage == 20,
                "The unfiltered first page should use the default page size and show the page number inline.");
            // Astra W112-69 B, high finding 2: compact visible facts, full accessible facts, and source provenance on the tag group.
            TextBlock details = FindById<TextBlock>(page, BooruWorkbenchView.DetailsPrefix + "101");
            string[] facts = details.Text!.Split(" · ", StringSplitOptions.None);
            string detailName = AutomationProperties.GetName(details) ?? string.Empty;
            DateTimeOffset created = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
            Require(details.IsEffectivelyVisible && facts.Contains("General (g)") && facts.Contains("1920×1080 PNG")
                && facts.Contains("1.2 MiB") && facts.Contains("Score 12") && facts.Contains("Favs 3")
                && facts.Contains(TimestampText.List(created)),
                "The visible facts are missing or incomplete: " + details.Text);
            Require(detailName.Contains("Source rating: General (g)", StringComparison.Ordinal)
                && detailName.Contains("Source score: 12", StringComparison.Ordinal)
                && detailName.Contains("1920×1080 PNG 1.2 MiB", StringComparison.Ordinal)
                && detailName.Contains(Texts.T("booru.ui.post.field.favorites") + ": 3", StringComparison.Ordinal)
                && detailName.Contains(Texts.T("booru.ui.post.field.created") + ": " + TimestampText.Detail(created), StringComparison.Ordinal)
                && Equals(detailName, ToolTip.GetTip(details)),
                "The full post facts are missing from the accessible name or tooltip: " + detailName);
            Require(!text.Contains("https://danbooru.donmai.us/posts/101", StringComparison.Ordinal), "The post address is still shown as a text line.");
            Control tags = FindById<Control>(page, "BooruListTags:101");
            string source = Texts.T("booru.ui.tags.label");
            Require(tags.IsEffectivelyVisible && AutomationProperties.GetName(tags) == source
                && tags.GetVisualDescendants().OfType<TextBlock>().Any(mark => mark.IsEffectivelyVisible && Equals(source, ToolTip.GetTip(mark))),
                "The tag group or its tooltip lost the Danbooru provenance.");
            Button[] chips101 = new[] { "sky", "cat", "blue_eyes" }
                .Select(tag => FindById<Button>(tags, BooruWorkbenchView.ResultTagPrefix + "101:" + tag)).ToArray();
            owner.UpdateLayout();
            Rect[] chipBounds = chips101.Select(chip => SearchLayoutBounds(chip, owner)).ToArray();
            Require(chipBounds.Zip(chipBounds.Skip(1)).All(pair => pair.First.Top < pair.Second.Top - 1
                    || (Math.Abs(pair.First.Top - pair.Second.Top) <= 1 && pair.First.Left < pair.Second.Left))
                && chips101.All(button => button.IsEffectivelyVisible && button.Focusable && button.IsTabStop && button.Classes.Contains("chip-source-button"))
                && chips101[0].Content is ChipOutline { IsDashed: true }
                && chips101.Skip(1).All(button => button.Content is ChipOutline { IsDashed: false }
                    && AutomationProperties.GetName(button)?.EndsWith("is already in the search.", StringComparison.Ordinal) == true)
                && AutomationProperties.GetName(chips101[0]) == "Add source tag sky (Artist) to the search",
                "The source tag chips have the wrong order, draft state, or accessible name.");

            // Fable design §2: "Bottom == Bildunterkante".
            Control actionRow = FindById<Control>(page, "BooruResultActions:101");
            Rect previewBounds = SearchLayoutBounds(FindById<Border>(page, "BooruPreviewFrame:101"), owner);
            Rect actionBounds = SearchLayoutBounds(actionRow, owner);
            Require(Math.Abs(actionBounds.Bottom - previewBounds.Bottom) <= 1 && Math.Abs(actionBounds.Height - 24) <= 1,
                $"The action row does not meet the bottom of the preview: row={actionBounds}, preview={previewBounds}.");
            double priorRight = actionBounds.Left;
            foreach ((string prefix, string label) in new[] { (BooruWorkbenchView.LoadPrefix, Texts.T("booru.ui.load")),
                ("BooruView:", CommandCatalog.Label("gallery.open")) })
            {
                Button button = FindById<Button>(page, prefix + "101");
                Require(!button.Classes.Contains("primary"), $"The list action {label} is primary.");
                Rect bounds = SearchLayoutBounds(button, owner);
                Require(button.IsEffectivelyVisible && button.Opacity > 0 && button.IsHitTestVisible
                    && bounds.Left >= priorRight - 1 && Math.Abs(bounds.Top - actionBounds.Top) <= 1
                    && Math.Abs(bounds.Bottom - actionBounds.Bottom) <= 1 && bounds.Right <= actionBounds.Right + 1
                    && button.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible
                        && block.Text == label && bounds.Contains(SearchLayoutBounds(block, owner))),
                    $"The {label} button lacks a visible label or is outside the action row: {bounds} in {actionBounds}.");
                priorRight = bounds.Right;
            }
            Require(Find<Button>(page, BooruWorkbenchView.PreviousName).IsVisible == false
                || !Find<Button>(page, BooruWorkbenchView.PreviousName).IsEnabled, "Previous page enabled on page 1.");
            await CheckResultsLayoutAsync(owner, page);
            Capture(owner, shots, "search-light");

            // ---- post link actions: canonical page only, explicit clicks, keyboard reachable --------------------------------
            Require(h.Links.Opened.Count == 0 && h.Links.Copied.Count == 0, "Showing results opened or copied a link.");
            Require(!Text(page).Contains("Original available"), "The original status line is shown although the original is available.");
            Border hit = FindById<Border>(page, "BooruResult:101");
            await ClickLinkFromCardMenuAsync(BooruWorkbenchView.MenuOpenPost);
            await Program.WaitUntilAsync(() => h.Links.Opened.Count == 1, () => "open not requested");
            Require(h.Links.Opened[0] == "https://danbooru.donmai.us/posts/101", "The browser got another URL: " + h.Links.Opened[0]);
            await ClickLinkFromCardMenuAsync(BooruWorkbenchView.MenuCopyLink);
            await Program.WaitUntilAsync(() => h.Links.Copied.Count == 1 && Text(page).Contains("Link copied: https://danbooru.donmai.us/posts/101"),
                () => "copy note missing");
            Require(h.Links.Copied[0] == "https://danbooru.donmai.us/posts/101", "The clipboard got another text: " + h.Links.Copied[0]);
            await InvokeResultMenuAsync(hit, BooruWorkbenchView.MenuOpenPost, Key.F10, KeyModifiers.Shift);
            await Program.WaitUntilAsync(() => h.Links.Opened.Count == 2, () => "The keyboard menu did not open the post exactly once.");
            await InvokeResultMenuAsync(hit, BooruWorkbenchView.MenuCopyLink, Key.Apps, KeyModifiers.None);
            await Program.WaitUntilAsync(() => h.Links.Copied.Count == 2, () => "The keyboard menu did not copy the post link exactly once.");
            const string postUrl = "https://danbooru.donmai.us/posts/101";
            Require(h.Links.Opened.SequenceEqual(new[] { postUrl, postUrl }) && h.Links.Copied.SequenceEqual(new[] { postUrl, postUrl }),
                "A keyboard menu action reached a different post or ran more than once.");
            Require(h.Search.Requests == 1 && h.Queue.Loads.Count == 0, "A link action caused a provider or queue request.");
            Capture(owner, shots, "search-links-light");

            async Task ClickLinkFromCardMenuAsync(string actionId)
            {
                using MediaNativeInput native = new(owner);
                await native.RightClickAsync(hit, new Point(4, hit.Bounds.Height / 2));
                await Program.WaitUntilAsync(() => hit.ContextMenu is { IsOpen: true });
                MenuItem action = hit.ContextMenu!.Items.OfType<MenuItem>()
                    .Single(item => AutomationProperties.GetAutomationId(item) == actionId);
                // The result card opens the shared media menu, whose open entry carries the catalog command's label.
                string label = actionId == BooruWorkbenchView.MenuOpenPost ? CommandCatalog.Label("post.open-source") : Texts.T("booru.media.copyPost");
                Require(action.IsEffectivelyEnabled && Equals(action.Header, label), "The card menu link action is unavailable: " + label);
                action.BringIntoView();
                await SettleAsync(owner);
                await native.ClickAsync(action);
            }

            // ---- I8: a source tag chip adds its tag to the search field, never a request -------------------------------
            Click(chips101[0]); // the field already holds two tags: refused and said, the field is unchanged
            await Program.WaitUntilAsync(() => Text(page).Contains("A search takes at most 2 tags"), () => "full search note missing");
            Require(input.Text == "cat blue_eyes", "A refused chip changed the field: " + input.Text);
            input.Text = string.Empty;
            await Program.WaitUntilAsync(() => page.Model.Search.View.Input == string.Empty, () => "field not cleared");
            Click(chips101[0]);
            Click(Find<Button>(page, BooruWorkbenchView.ResultTagPrefix + "101:cat"));
            await Program.WaitUntilAsync(() => input.Text == "sky cat" && page.Model.Search.View.Input == "sky cat", () => "chips did not fill the field: " + input.Text);
            string submitted = Texts.T("booru.ui.query.sent", "cat blue_eyes");
            string draft = Texts.T("booru.ui.query.draft", "sky cat");
            await Program.WaitUntilAsync(() => AutomationProperties.GetHelpText(input) is { } help
                && help.Contains(draft, StringComparison.Ordinal) && help.Contains(submitted, StringComparison.Ordinal),
                () => "the draft replaced the executed query in search help");
            Require(Equals(ToolTip.GetTip(input), submitted + Environment.NewLine + draft),
                "The changed query tooltip must show both the submitted query and the draft.");
            Click(Find<Button>(page, BooruWorkbenchView.ResultTagPrefix + "101:cat"));
            await Program.WaitUntilAsync(() => Text(page).Contains("cat is already in the search."), () => "duplicate note missing");
            Require(h.Search.Requests == 1, "A tag chip sent a request.");
            Capture(owner, shots, "search-tag-chips-light");
            input.Text = "cat blue_eyes";
            await Program.WaitUntilAsync(() => page.Model.Search.View.Input == "cat blue_eyes", () => "field not restored");
            Border otherResult = FindById<Border>(page, "BooruResult:102");
            otherResult.BringIntoView();
            await SettleAsync(owner);
            h.Links.OnOpen = _ => throw new InvalidOperationException("no browser");
            await InvokeResultMenuAsync(otherResult, BooruWorkbenchView.MenuOpenPost, Key.Apps, KeyModifiers.None);
            await Program.WaitUntilAsync(() => Text(page).Contains("could not be opened in your browser"), () => "open failure not shown");
            h.Links.OnOpen = null;
            await InvokeResultMenuAsync(otherResult, BooruWorkbenchView.MenuOpenPost, Key.Apps, KeyModifiers.None);
            await Program.WaitUntilAsync(() => !Text(page).Contains("could not be opened in your browser") && h.Links.Opened.Count == 4,
                () => "open failure note not cleared");
            // The real clipboard path (no injected copier): the shell's own top-level clipboard receives exactly the canonical link.
            BooruWorkbenchServices plain = new(h.Search, h.Queue, h.Watchers, h.Previews, h.Clock);
            Require(plain.Links.Copy is null && ReferenceEquals(plain.Links, BooruLinkActions.System), "The default link actions are not the app launcher and the shell clipboard.");

            // ---- paging is bounded -----------------------------------------------------------------------------------
            Click(Find<Button>(page, BooruWorkbenchView.NextName));
            await Program.WaitUntilAsync(() => Text(page).Contains("Post #201"), () => "page 2 not shown");
            Require(h.Search.Searches[1] == ("cat blue_eyes", 2), "Next page asked for another query/page.");
            Click(Find<Button>(page, BooruWorkbenchView.PreviousName));
            await Program.WaitUntilAsync(() => Text(page).Contains("Post #101"), () => "page 1 not shown again");
            await CheckGalleryToolbarAsync(owner, page, shots);

            // ---- load original: one explicit handover ----------------------------------------------------------------
            Button load101 = Find<Button>(page, BooruWorkbenchView.LoadPrefix + "101");
            List<string> pageToasts = CaptureToasts(page);
            load101.BringIntoView();
            await SettleAsync(owner);
            using (MediaNativeInput native = new(owner)) await native.ClickButtonAsync(load101);
            await Program.WaitUntilAsync(() => Text(page).Contains("Added to the download queue."), () => "queued state not shown");
            Require(h.Queue.Loads.Count == 1 && h.Queue.Loads[0] == ("101", BooruLoadOrigin.Search), "Load original did not hand over exactly once.");
            Button queuedAction = ResultAction(page, "101");
            Require(queuedAction.Name == BooruWorkbenchView.CancelLoadPrefix + "101" || !queuedAction.IsEnabled,
                "The result action did not enter its queued/cancelled state after loading.");
            await CapturePaletteStateAsync(page, shots, "queued", "Added to the download queue.");
            await CheckResultAnnouncementsAsync(page, pageToasts);

            // ---- a non-loadable original is explained and disabled ----------------------------------------------------
            h.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, true,
                BooruUiFixtures.Post("301", BooruOriginalAccess.NotOffered), BooruUiFixtures.Post("302", BooruOriginalAccess.Restricted),
                BooruUiFixtures.Post("303", rating: BooruRating.Explicit, rawRating: "e"))));
            input.Text = "scenery";
            Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 3 && Text(page).Contains("Post #303"), () => "restricted page not shown");
            Require(!Find<Button>(page, BooruWorkbenchView.LoadPrefix + "301").IsEnabled
                && !Find<Button>(page, BooruWorkbenchView.LoadPrefix + "302").IsEnabled, "A post without an original has an enabled load button.");
            Require(Text(page).Contains("Danbooru offers no original for this post") && Text(page).Contains("Original restricted by Danbooru"),
                "Original availability is not explained.");
            TextBlock restrictedFacts = FindById<TextBlock>(page, BooruWorkbenchView.DetailsPrefix + "303");
            Require(restrictedFacts.IsEffectivelyVisible && restrictedFacts.Text?.StartsWith("Explicit (e)", StringComparison.Ordinal) == true
                && AutomationProperties.GetName(restrictedFacts)?.StartsWith("Source rating: Explicit (e)", StringComparison.Ordinal) == true,
                "The provider rating is missing from the visible facts or accessible metadata.");
            Require(h.Queue.Loads.Count == 1, "A search or a disabled button queued something.");

            // ---- states ----------------------------------------------------------------------------------------------------
            await CheckStateAsync(page, h, BooruCallStatus.Offline, "The source could not be reached", null, shots, "state-offline-light");
            DateTimeOffset retry = h.Clock.GetUtcNow() + TimeSpan.FromMinutes(5);
            await CheckStateAsync(page, h, BooruCallStatus.RateLimited, "asked for a pause", retry, shots, "state-429-light");
            int requests = h.Search.Requests;
            Require(!Find<Button>(page, BooruWorkbenchView.SubmitName).IsEnabled, "Search stayed enabled during the 429 pause.");
            Require(h.Search.Requests == requests, "A request was made during the pause.");
            h.Clock.Advance(TimeSpan.FromMinutes(6));
            await Program.WaitUntilAsync(() => Find<Button>(page, BooruWorkbenchView.SubmitName).IsEnabled, () => "Search not re-enabled after the pause");
            Require(h.Search.Requests == requests, "The end of the pause started a request by itself.");
            await CheckStateAsync(page, h, BooruCallStatus.Denied, "denied access", null, shots, "state-restricted-light");
            await CheckStateAsync(page, h, BooruCallStatus.Failed, "The request failed", null, shots, "state-error-light");
            h.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, true)));
            input.Text = "nothing_here";
            Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => Text(page).Contains(Texts.T("booru.ui.status.empty", "nothing_here", 1), StringComparison.Ordinal),
                () => "empty state not shown: " + BooruText.SearchStatus(page.Model.Search.View, false));

            // ---- one-shot by post link --------------------------------------------------------------------------------------
            h.Search.OnPost = null;
            input.Text = "https://danbooru.donmai.us/posts/4242";
            await Program.WaitUntilAsync(() => AutomationProperties.GetHelpText(input)!.Contains("Draft: #4242"),
                () => "the unsent post ID was not shown as a draft");
            Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 1 && Text(page).Contains("Post #4242"), () => "one-shot card missing");
            Require(h.Search.PostReads.Single() == "4242", "The post link was not read as a single post.");
            Require(AutomationProperties.GetHelpText(input)!.Contains(Texts.T("booru.ui.post.sent", "4242")),
                "The looked-up post was not shown as requested.");
            RequireWatcherBlock(page, "booru.ui.watcher.createNeedsTags");
            Click(Find<Button>(page, BooruWorkbenchView.LoadPrefix + "4242"));
            await Program.WaitUntilAsync(() => h.Queue.Loads.Count == 2, () => "one-shot load missing");
            Require(h.Queue.Loads[1] == ("4242", BooruLoadOrigin.OneShot), "One-shot load has the wrong origin.");

            // ---- query -> watcher -> watcher list -------------------------------------------------------------------------------
            h.Serve(pages: 2, perPage: 2);
            h.Search.Searches.Clear();
            ComboBox modeBox = Find<ComboBox>(page, BooruWorkbenchView.ModeName);
            string before = "combo=" + modeBox.SelectedIndex + " model=" + page.Model.Search.View.Mode;
            modeBox.SelectedIndex = 0;
            await Program.WaitUntilAsync(() => page.Model.Search.View.Mode == BooruInputMode.Tags,
                () => "mode switch failed; before: " + before + "; after combo=" + modeBox.SelectedIndex + " model=" + page.Model.Search.View.Mode);
            input.Text = "solo moon";
            await Program.WaitUntilAsync(() => AutomationProperties.GetHelpText(input)!.Contains("Draft: solo moon"),
                () => "the unsent tag query was not shown after the mode switch");
            Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 2, () => "second search not shown: cards=" + Cards(page, "BooruResult:").Count + " status=" + BooruText.SearchStatus(page.Model.Search.View, false) + " model=" + page.Model.Search.View.Status + "/" + page.Model.Search.View.Mode + "/" + page.Model.Search.View.Input);
            TaskCompletionSource createGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Watchers.CreateGate = createGate.Task;
            try
            {
                InvokeFilterCommand(page, "booru.search.watch");
                await Program.WaitUntilAsync(() => page.Model.Watchers.View.Creating);
                RequireWatcherBlock(page, "booru.ui.watcher.creating");
            }
            finally
            {
                createGate.SetResult();
                h.Watchers.CreateGate = null;
            }
            string createdNotice = Texts.T("booru.ui.watcher.created", "solo moon");
            await Program.WaitUntilAsync(() => pageToasts.Contains(createdNotice), () => "watcher creation toast missing");
            foreach (NotificationCard card in owner.GetVisualDescendants().OfType<NotificationCard>().ToArray())
                if (card.Content is FeedbackToastContent creationToast && creationToast.Message == createdNotice) card.Close();
            Require(h.Watchers.Calls.Contains("create:solo moon"), "The watcher was not created for the exact query.");
            Require(h.Watchers.Checks == 0, "Creating a watcher ran a check.");
            Require(h.Queue.Loads.Count == 2, "Creating a watcher downloaded existing posts.");

            TabControl tabs = Find<TabControl>(page, BooruWorkbenchView.TabsName);
            object? searchTab = tabs.SelectedItem;
            Click(Find<Button>(page, BooruWorkbenchView.OpenWatchersName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruWatcher:").Count == 5, () => "watcher cards=" + Cards(page, "BooruWatcher:").Count);
            string watcherText = Text(page);
            foreach (string expected in new[] { "cat blue_eyes", "landscape", "scenery sky", "ruins", "Active", "Paused", "Cooling down", "Error",
                "Last check:", "Next check:", "Hits: 6 · linked locally: 5", "The provider paused requests until",
                // The app points the code seam at the booru message catalog, so the code reads as a sentence.
                Texts.T("booru.ui.watcher.error", BooruText.CodeText("http-network")), "none while paused" })
                Require(watcherText.Contains(expected), "Watcher list lacks '" + expected + "'.");
            // The note about what removal keeps belongs to the removal question, not to the list.
            Require(!watcherText.Contains("Removing a watcher only stops watching"), "The watcher list repeats the removal note.");
            Require(Find<Button>(page, BooruWorkbenchView.CheckPrefix + "w-paused").IsEnabled, "Check now is not available for a paused watcher.");
            Require(!Find<Button>(page, BooruWorkbenchView.CheckPrefix + "w-cooling").IsEnabled, "Check now is enabled during a cooldown.");
            Require(Find<Button>(page, BooruWorkbenchView.ResumePrefix + "w-paused").IsEnabled, "Resume is not offered for a paused watcher.");
            Capture(owner, shots, "watchers-light");

            // ---- watcher card: newest seen post link, only where the watcher knows one --------------------------------------
            Require(Exists(page, BooruWorkbenchView.WatcherOpenPrefix + "w-active") && Exists(page, BooruWorkbenchView.WatcherCopyPrefix + "w-active"),
                "The watcher with a newest post lacks the link buttons.");
            Require(!Exists(page, BooruWorkbenchView.WatcherOpenPrefix + "w-paused"), "A watcher without a newest post offers a link.");
            Require(watcherText.Contains("Newest post seen: #9001"), "The newest post is not named.");
            // A work view can keep the card buttons off the card; the card menu then carries the same two actions.
            await PressWatcherAsync(page, "w-active", BooruWorkbenchView.WatcherOpenPrefix, BooruWorkbenchView.MenuOpenPost, "booru.media.openPost");
            await Program.WaitUntilAsync(() => h.Links.Opened.Last() == "https://danbooru.donmai.us/posts/9001", () => "watcher open missing");
            await PressWatcherAsync(page, "w-active", BooruWorkbenchView.WatcherCopyPrefix, BooruWorkbenchView.MenuCopyLink, "booru.media.copyPost");
            await Program.WaitUntilAsync(() => h.Links.Copied.Last() == "https://danbooru.donmai.us/posts/9001", () => "watcher copy missing");
            Capture(owner, shots, "watchers-links-light");

            // ---- notification after an automatic check that queued originals ----------------------------------------------------
            Require(Toasts(owner).Count == 0, "A notification was visible before any check.");
            Config toastConfig = owner.SessionHost.Config;
            ToastLevel previousToastLevel = toastConfig.SourceToastLevel;
            try
            {
                toastConfig.SourceToastLevel = ToastLevel.Important;
                h.Watchers.RaiseCheckQueued(new BooruWatcherCheckNotice("w-active", "cat blue_eyes", 3));
                await DialogFrameChecks.Settle();
                Require(Toasts(owner).Count == 0, "A routine watcher result interrupted Important only mode.");
                toastConfig.SourceToastLevel = ToastLevel.IncludeSuccesses;
                h.Watchers.RaiseCheckQueued(new BooruWatcherCheckNotice("w-active", "cat blue_eyes", 3));
                await Program.WaitUntilAsync(() => Toasts(owner).Count == 1, () => "no notification for the queued originals");
                FeedbackToastContent toast = Toasts(owner)[0];
                Require(toast.Title == "Booru watcher" && toast.Message == "Watcher “cat blue_eyes” found new posts. Originals added to the download queue: 3.",
                    "Unexpected notification text: " + toast.Title + " / " + toast.Message);
                Capture(owner, shots, "watcher-notification-light");
                foreach (NotificationCard card in owner.GetVisualDescendants().OfType<NotificationCard>().ToArray()) card.Close();
                await Program.WaitUntilAsync(() => Toasts(owner).Count == 0, () => "notification not closed");
                h.Watchers.RaiseCheckQueued(new BooruWatcherCheckNotice("w-active", "cat blue_eyes", 0));
                await Task.Delay(200);
                Require(Toasts(owner).Count == 0, "A check that queued nothing was announced.");
            }
            finally { toastConfig.SourceToastLevel = previousToastLevel; }

            // a paused watcher: one explicit check, it stays paused
            int pausedChecks = h.Watchers.Checks;
            await PressWatcherAsync(page, "w-paused", BooruWorkbenchView.CheckPrefix, BooruWorkbenchView.MenuCheck);
            string expectedPausedCheck = Texts.T("booru.ui.watcher.msg.checkedPaused", 2, 2);
            await Program.WaitUntilAsync(() => h.Watchers.Checks == pausedChecks + 1 && Text(page).Contains(expectedPausedCheck),
                () => "one-time check result missing: " + Text(page));
            Require(Exists(page, BooruWorkbenchView.ResumePrefix + "w-paused") && !Exists(page, BooruWorkbenchView.PausePrefix + "w-paused"),
                "The paused watcher did not stay paused after the one-time check.");
            Require(h.Watchers.Calls.Count(call => call == "check:w-paused") == 1 && !h.Watchers.Calls.Contains("resume:w-paused"),
                "The one-time check was not exactly one request without a resume.");

            // check now / pause / resume
            int checks = h.Watchers.Checks;
            await PressWatcherAsync(page, "w-active", BooruWorkbenchView.CheckPrefix, BooruWorkbenchView.MenuCheck);
            string expectedCheck = Texts.T("booru.ui.watcher.msg.checked", 2, 2);
            await Program.WaitUntilAsync(() => h.Watchers.Checks == checks + 1 && Text(page).Contains(expectedCheck),
                () => "check result missing: " + Text(page));
            await Program.WaitUntilAsync(() => Text(page).Contains("Hits: 8 · linked locally: 5"),
                () => "Queued originals changed the local link count: " + Text(page));
            await Program.WaitUntilAsync(() => Find<TextBlock>(page, BooruWorkbenchView.WatcherNoticeName).Text?.StartsWith("cat blue_eyes: " + expectedCheck, StringComparison.Ordinal) == true
                    && Find<TextBlock>(page, BooruWorkbenchView.WatcherNoticeName).IsEffectivelyVisible,
                () => "watcher notice line does not repeat the check result: " + Find<TextBlock>(page, BooruWorkbenchView.WatcherNoticeName).Text);
            Require(AutomationProperties.GetLiveSetting(Find<TextBlock>(page, BooruWorkbenchView.WatcherNoticeName)) == AutomationLiveSetting.Polite,
                "The watcher notice line is not a polite live region.");
            RequireSilentCards(page, "BooruWatcher:");
            await PressWatcherAsync(page, "w-active", BooruWorkbenchView.PausePrefix, BooruWorkbenchView.MenuPause);
            await Program.WaitUntilAsync(() => Exists(page, BooruWorkbenchView.ResumePrefix + "w-active")
                && !Exists(page, BooruWorkbenchView.PausePrefix + "w-active"), () => "pause not reflected");
            Require(h.Watchers.Checks == checks + 1, "Pausing ran a check.");
            await PressWatcherAsync(page, "w-active", BooruWorkbenchView.ResumePrefix, BooruWorkbenchView.MenuResume);
            await Program.WaitUntilAsync(() => Exists(page, BooruWorkbenchView.PausePrefix + "w-active")
                && Find<Button>(page, BooruWorkbenchView.CheckPrefix + "w-active").IsEnabled, () => "resume not reflected");
            Require(h.Watchers.Checks == checks + 1, "Resuming ran a check.");

            // removal: keyboard focus on the safe answer, Escape answers the question, focus kept after removal
            await CheckRemovalKeyboardAsync(page, h);

            // removal: inline confirmation, notice about local media, nothing deleted
            await PressWatcherAsync(page, "w-error", BooruWorkbenchView.RemovePrefix, BooruWorkbenchView.MenuRemove);
            await Program.WaitUntilAsync(() => Text(page).Contains(Texts.T("booru.ui.watchers.removeNote")),
                () => "removal confirmation missing");
            Require(!h.Watchers.Calls.Contains("remove:w-error"), "Opening the confirmation removed the watcher.");
            Click(Find<Button>(page, BooruWorkbenchView.RemoveCancelPrefix + "w-error"));
            await Program.WaitUntilAsync(() => !Text(page).Contains("Remove the watcher for"), () => "confirmation not closed");
            Require(!h.Watchers.Calls.Contains("remove:w-error"), "Cancelling removed the watcher.");
            await PressWatcherAsync(page, "w-error", BooruWorkbenchView.RemovePrefix, BooruWorkbenchView.MenuRemove);
            await Program.WaitUntilAsync(() => Exists(page, BooruWorkbenchView.RemoveConfirmPrefix + "w-error"), () => "confirm button missing");
            Click(Find<Button>(page, BooruWorkbenchView.RemoveConfirmPrefix + "w-error"));
            await Program.WaitUntilAsync(() => Cards(page, "BooruWatcher:").Count == 4 && Text(page).Contains("Watcher removed. Downloaded files and tags were kept."),
                () => "removal result missing");
            await Program.WaitUntilAsync(() => Focused(page) is Button focusedAfter && Cards(page, "BooruWatcher:").Any(card => card.IsVisualAncestorOf(focusedAfter)),
                () => "focus after removal: " + Describe(Focused(page)));
            Require(h.Queue.Loads.Count == 2, "Removing a watcher touched the download side.");
            int callsAfter = h.Watchers.Calls.Count;
            await Task.Delay(300);
            Require(h.Watchers.Calls.Count == callsAfter, "The watcher port received a hidden call after the commands.");

            // ---- language and theme --------------------------------------------------------------------------------------------
            tabs.SelectedItem = searchTab;
            foreach (string language in new[] { "de", "es", "fr", "ru", "en" })
            {
                Texts.SetLanguage(language);
                await SettleAsync(owner);
                MenuFlyout filter = OpenFilter(page);
                Require((FilterEntry(filter, "booru.search.watch").Header as string)?.StartsWith(Texts.T("booru.toolbar.watchSearch"),
                    StringComparison.Ordinal) == true, "Watch label not localized to " + language);
                filter.Hide();
                Require(!Text(page).Contains("booru.ui."), "A raw key is visible in " + language + ".");
            }
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            await Program.WaitUntilAsync(() => page.ActualThemeVariant == ThemeVariant.Dark, () => "dark theme not applied");
            h.Serve(pages: 3, perPage: 3);
            input.Text = "cat blue_eyes";
            Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 3 && Previews(page) == 3, () => "dark search not shown");
            Capture(owner, shots, "search-dark");
            Click(Find<Button>(page, BooruWorkbenchView.OpenWatchersName));
            await Program.WaitUntilAsync(() => Cards(page, "BooruWatcher:").Count == 4, () => "dark watchers not shown");
            Capture(owner, shots, "watchers-dark");

            // ---- sdk-mismatch repair route: mismatch → review → confirm → restart notice (BooruWorkbenchChecks.Repair) ---------
            tabs.SelectedItem = searchTab;
            await CheckRepairRouteAsync(owner, page, h, shots);

            // ---- the service-composition boundary ends the page lifetime (navigation does not) ------------------------------
            Click(owner.FindControl<Button>("DownloadsNavigationButton")!);
            await Program.WaitUntilAsync(() => owner.SelectedPage == MainWindow.WorkspacePage.Downloads,
                () => "Downloads navigation was refused");
            Require(ReferenceEquals(owner.BooruPageForTests, page), "Navigation disposed the same-service page.");
            owner.SessionHost.BooruServices = overrideBefore;
            Reconcile.Invoke(owner, null);
            await Program.WaitUntilAsync(() => !ReferenceEquals(owner.BooruPageForTests, page)
                && !ReferenceEquals(pageHost.Content, page), () => "the retired page is still hosted");
            Require(!page.TryClearQuery() && !page.Model.Search.CanSubmit,
                "The retired page still accepts changes after shell disposal.");
            page = null;
            await Task.Delay(100);
            int total = h.ProviderRequests;
            h.Clock.Advance(TimeSpan.FromHours(3));
            await Task.Delay(300);
            Require(h.ProviderRequests == total, "A request happened after the page lifetime ended.");
            await SourceOnboardingSmokeChecks.RunBooruInlineEnableAsync(owner);
            Console.WriteLine("SMOKE booru workbench accessibility: invalid input explained under the field and on the disabled Search; load and watcher results repeated once in the persistent polite notice lines, rebuilt cards silent and unnamed; URL line keeps its text; removal question focuses Cancel first, Escape cancels it (shell and page stay), focus returns to Remove and stays in the list after removal.");
            Console.WriteLine("SMOKE booru workbench: menu hidden without ports and shown with fakes; no request on open; exact query visible; 3 result cards with previews, provider rating and original availability; bounded paging; one explicit load; offline, 429 (disabled and not retried), restricted, error and empty states; post link one-shot; canonical post link open/copy on result and watcher cards with failure note; watcher notification for queued originals (none for zero); watcher create/check/pause/resume/remove with confirmation and local-media notice; EN/DE/ES/FR/RU live; light and dark shell screenshots in " + shots + "; navigation retains the page; service replacement disposes it without later requests.");
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            throw;
        }
        finally
        {
            await SmokeCleanup.RunAsync(primaryFailure, async () =>
            {
                try
                {
                    // Navigation alone intentionally retains a page. Reconcile the restored raw
                    // override so the shell, not the fixture, disposes the fake model/view.
                    try { Click(owner.FindControl<Button>("DownloadsNavigationButton")!); }
                    finally
                    {
                        owner.SessionHost.BooruServices = overrideBefore;
                        Reconcile.Invoke(owner, null);
                        Require(page == null || !ReferenceEquals(owner.BooruPageForTests, page),
                            "The shell retained the fixture's page during cleanup.");
                        await owner.SessionHost.SaveViewPreferencesAsync(config =>
                        {
                            config.WorkspaceMode = modeBefore;
                            config.ShowBooruTools = showBefore;
                        });
                        Reconcile.Invoke(owner, null);
                    }
                }
                finally
                {
                    Application.Current!.RequestedThemeVariant = originalTheme;
                    Texts.SetLanguage(originalLanguage);
                    await SettleAsync(owner);
                }
            }, failure => Console.Error.WriteLine("Booru workbench cleanup: " + failure));
        }
    }

    private static Button ResultAction(Control root, string postId) => root.GetVisualDescendants().OfType<Button>()
        .SingleOrDefault(button => button.Name == BooruWorkbenchView.LoadPrefix + postId
            || button.Name == BooruWorkbenchView.CancelLoadPrefix + postId
            || button.Name == BooruWorkbenchView.RetryLoadPrefix + postId)
        ?? throw new InvalidOperationException("Result action not found: " + postId);

    private static async Task CheckMenuHiddenWithoutPortsAsync(MainWindow owner, MenuItem menu)
    {
        if (owner.SessionHost.BooruComposition is not null)
        {
            // Danbooru is delivered and enabled in this app: the composed ports are real, so the entry is visible.
            // The hidden-entry case is covered by the booru-composition scenario (plugin disabled).
            Console.WriteLine("SMOKE booru workbench: Danbooru is composed in this app; hidden-entry check left to booru-composition.");
            return;
        }
        Require(owner.SessionHost.BooruServices is null, "Ports are connected in the plain app.");
        MenuItem entry = Entry(menu);
        menu.IsSubMenuOpen = true;
        await SettleAsync();
        Require(!entry.IsVisible, "The Danbooru entry is visible although no ports are connected.");
        menu.IsSubMenuOpen = false;
        await SettleAsync();
    }

    // The entry keeps the header it was created with when the language changes afterwards (observed in the dialog gallery: the
    // German cells still show the English text), so the English catalog label counts as well as the current one. The smoke itself runs in English.
    private static MenuItem Entry(MenuItem menu) => menu.Items.OfType<MenuItem>()
        .FirstOrDefault(item => item.Header as string == CommandLabel()
            || item.Header as string == MeowChan.Desktop.Commands.CommandCatalog.Get("booru.open").LabelEn)
        ?? throw new InvalidOperationException("The Danbooru menu entry does not exist.");

    private static string CommandLabel() => MeowChan.Desktop.Commands.CommandCatalog.Label("booru.open");

    // BooruServices' test override does not publish BooruChanged. Use the normal shell
    // reconciliation callback after swapping it; never mutate navigation/restore/busy guards.
    private static readonly MethodInfo Reconcile = typeof(MainWindow).GetMethod("OnBooruChanged", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("The Booru shell composition callback is missing.");
    private static readonly FieldInfo ServicesOverride = typeof(DesktopSessionHost).GetField("_booruServicesOverride", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("The Booru service override seam is missing.");

    private static async Task<BooruPage> OpenPageAsync(MainWindow owner, MenuItem menu)
    {
        var lifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime
            ?? throw new InvalidOperationException("Desktop smoke requires a classic desktop lifetime.");
        Window[] windowsBefore = lifetime.Windows.ToArray();
        MenuItem entry = Entry(menu);
        menu.IsSubMenuOpen = true;
        await SettleAsync(owner);
        Require(entry.IsVisible && entry.IsEnabled && entry.Command?.CanExecute(null) == true,
            "The Danbooru entry is not available although ports are connected.");
        menu.IsSubMenuOpen = false;
        entry.Command!.Execute(null);
        await Program.WaitUntilAsync(() => owner.SelectedPage == MainWindow.WorkspacePage.Booru
            && owner.BooruPageForTests is { IsEffectivelyVisible: true } candidate
            && ReferenceEquals(owner.FindControl<ContentControl>("BooruPageHost")!.Content, candidate),
            () => "the shell Booru page was not shown");
        BooruPage page = owner.BooruPageForTests!;
        await SettleAsync(owner);
        await Program.WaitUntilAsync(() => ReferenceEquals(TopLevel.GetTopLevel(page.View), owner)
            && page.View.GetVisualDescendants().OfType<TextBox>().Any(input => input.Name == BooruWorkbenchView.InputName
                && input.IsEffectivelyVisible), () => "the hosted Booru view/search tab did not materialize");
        Require(ReferenceEquals(page.Content, page.View) && ReferenceEquals(page.Services, owner.SessionHost.BooruServices)
            && page.View.CurrentWorkView == WorkView.Advanced, "The shell hosted another view/service bundle or work view.");
        entry.Command.Execute(null);
        await SettleAsync(owner);
        Require(ReferenceEquals(owner.BooruPageForTests, page)
            && ReferenceEquals(owner.FindControl<ContentControl>("BooruPageHost")!.Content, page),
            "Repeated navigation replaced the same-service page.");
        Require(lifetime.Windows.Count == windowsBefore.Length && windowsBefore.All(window => lifetime.Windows.Contains(window)),
            "The page command opened or closed a top-level window.");
        return page;
    }

    private static async Task CheckStateAsync(BooruPage page, BooruUiHarness h, BooruCallStatus status, string expected,
        DateTimeOffset? retryAt, string shots, string shot)
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        h.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(status, "x", retryAt, status == BooruCallStatus.RateLimited ? 429 : null));
        input.Text = "state " + shot.Length;
        Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
        await Program.WaitUntilAsync(() => Text(page).Contains(expected), () => "state '" + expected + "' not shown: " + BooruText.SearchStatus(page.Model.Search.View, false));
        Require(Cards(page, "BooruResult:").Count == 0, "Result cards stayed visible in the " + status + " state.");
        Capture(Shell(page), shots, shot);
        await CapturePaletteStateAsync(page, shots, shot.Replace("-light", "", StringComparison.Ordinal), expected);
    }

    private static async Task CapturePaletteStateAsync(BooruPage page, string shots, string state, string expected)
    {
        if (!ThemePresetChecks.ExtraEvidence) return;
        Application app = Application.Current!;
        ThemeVariant? previous = app.RequestedThemeVariant;
        try
        {
            foreach (ThemeVariant variant in ThemePresetChecks.WorkspaceVariants)
            {
                app.RequestedThemeVariant = variant;
                await Program.WaitUntilAsync(() => page.ActualThemeVariant == variant);
                Window window = Shell(page);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                TextBlock label = page.GetVisualDescendants().OfType<TextBlock>()
                    .First(text => text.IsEffectivelyVisible && text.Text?.Contains(expected, StringComparison.Ordinal) == true);
                ThemePresetChecks.Readable(label.Foreground, ThemePresetChecks.Backdrop(label), state + " " + variant);
                Capture(window, shots, state + "-" + variant.ToString().ToLowerInvariant());
            }
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }
    }

    // ---- accessibility (1.1.0 audit H1-H3, M2, M3) ---------------------------------------------------------------------------

    private static async Task CaptureMediaSidebarAsync(MainWindow owner, string shots)
    {
        Directory.CreateDirectory(shots);
        BooruPostView[] posts = [BooruUiFixtures.Post("101"), BooruUiFixtures.Post("102", sample: true, score: 0),
            BooruUiFixtures.Post("103")];
        const int sampleWidth = 192;
        const int sampleHeight = 108;
        Dictionary<Uri, byte[]> images = new()
        {
            [posts[0].PreviewUrl!] = BooruUiFixtures.Png(101),
            [posts[1].PreviewUrl!] = BooruUiFixtures.Png(102),
            [posts[2].PreviewUrl!] = BooruUiFixtures.Png(103),
            [posts[1].SampleUrl!] = DanbooruStub.Png(sampleWidth, sampleHeight, 0xFF4A90D9, 102)
        };
        SourceDescription source = new(BooruUiFixtures.Source, "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch | SourceCapabilities.Previews, [],
            [new("cdn.donmai.us", HttpHostPurpose.PreviewMedia)], new("1", []));
        using BooruSidebarMediaTransport handler = new(images);
        using HttpClient transport = new(handler, disposeHandler: false);
        using BooruPreviewHttp media = new(transport, source);
        BooruUiHarness harness = new(new BooruHostPreviewPort(media, source.SourceId));
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, posts)));
        using BooruPage page = new(harness.Services);
        Window window = new() { Width = 1280, Height = 850, Content = page, ShowInTaskbar = false };
        try
        {
            page.View.RestoreMediaSidebar(open: true);
            window.Show(owner);
            await SettleAsync(window);
            TextBox input = FindById<TextBox>(page, BooruWorkbenchView.InputName);
            Button submit = FindById<Button>(page, BooruWorkbenchView.SubmitName);
            input.Text = "cat";
            await Program.WaitUntilAsync(() => submit.IsEnabled,
                () => "the Booru sidebar fixture search was not ready");
            Click(submit);
            await Program.WaitUntilAsync(() => Previews(page) == 3, () => "the Booru sidebar fixture previews did not arrive");
            foreach (int width in new[] { 1280, 1920 })
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.Width = width;
                window.RequestedThemeVariant = theme;
                foreach (BooruResultView mode in new[] { BooruResultView.List, BooruResultView.Grid })
                {
                    page.View.SetResultView(mode, save: false);
                    page.View.RestoreMediaSidebar(open: false);
                    page.View.RestoreMediaSidebar(open: true);
                    page.View.SetCursor("102");
                    await SettleAsync(window);
                    Require(Math.Abs(window.ClientSize.Width - width) <= 1, $"The sidebar capture is not {width} DIP wide.");
                    Image image = FindById<Image>(page, "BooruMediaPreview");
                    await Program.WaitUntilAsync(() => image.Source != null, () => $"the sidebar preview for {mode} at {width} DIP");
                    IImage preview = image.Source ?? throw new InvalidOperationException("The sidebar preview did not arrive.");
                    string stem = $"booru-sidebar-{width}-{mode}-{theme}".ToLowerInvariant();
                    Capture(window, shots, stem + "-preview");
                    page.View.SetCursor("102", requestSidebarSample: true);
                    await Program.WaitUntilAsync(() => image.Source != null && !ReferenceEquals(image.Source, preview),
                        () => "the Booru sidebar sample did not arrive");
                    Require(image.Source is Bitmap sample && sample.PixelSize.Width == sampleWidth && sample.PixelSize.Height == sampleHeight,
                        "The Booru sidebar did not show the fixture sample.");
                    await SettleAsync(window);
                    Capture(window, shots, stem + "-sample");

                    BooruMediaSidebar sidebar = page.View.MediaSidebarForTests;
                    Require(sidebar.Tags.IsEffectivelyVisible && !sidebar.Facts.IsEffectivelyVisible,
                        $"{stem}: the source tags should start open and Info closed.");
                    sidebar.ToggleFacts();
                    await SettleAsync(window);
                    Require(sidebar.Facts.IsEffectivelyVisible && sidebar.Facts.Bounds.Height > 0,
                        $"{stem}: the inline facts did not open.");
                    Capture(window, shots, stem + "-info-open");
                    Rect openFrame = sidebar.PreviewFrameForTests.Bounds;
                    sidebar.ToggleFacts();
                    await SettleAsync(window);
                    Rect closedFrame = sidebar.PreviewFrameForTests.Bounds;
                    Require(!sidebar.Facts.IsEffectivelyVisible && closedFrame.Width == openFrame.Width
                        && closedFrame.Height >= openFrame.Height,
                        $"{stem}: folding the inline facts reduced the space for the preview.");
                }
            }
        }
        finally { window.Close(); }
    }

    private static async Task CheckSearchRowResizeAsync(MainWindow owner, string shots)
    {
        string language = Texts.Language;
        BooruUiHarness h = new();
        h.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post("101", tags: [], preview: false))));
        using BooruPage page = new(h.Services);
        Window window = new() { Width = 1920, Height = 850, Content = page, ShowInTaskbar = false };
        int requests = h.ProviderRequests, loads = h.Queue.Loads.Count, watcherCalls = h.Watchers.Calls.Count;
        try
        {
            window.Show(owner);
            await SettleAsync(window);
            TextBox input = FindById<TextBox>(page, BooruWorkbenchView.InputName);
            ComboBox mode = FindById<ComboBox>(page, BooruWorkbenchView.ModeName);
            Button submit = FindById<Button>(page, BooruWorkbenchView.SubmitName);
            Button overflow = FindById<Button>(page, BooruWorkbenchView.SearchOverflowName);
            Button alternate = FindById<Button>(page, BooruWorkbenchView.AlternateSubmitName);
            Control row = FindById<Control>(page, "BooruSearchToolbar");
            MenuFlyout menu = (MenuFlyout)overflow.Flyout!;
            foreach ((string nextLanguage, bool post, int narrowWidth) in new[]
            {
                ("en", false, 800), ("de", false, 800), ("ru", true, 420)
            })
            {
                Texts.SetLanguage(nextLanguage);
                mode.SelectedIndex = post ? 1 : 0;
                input.Text = post ? "https://danbooru.donmai.us/posts/4242" : "cat blue_eyes";
                string modeKey = post ? "booru.ui.mode.post" : "booru.ui.mode.tags";
                string submitKey = post ? "booru.ui.lookup" : "booru.ui.search";
                double wideWidth = 0;
                int pass = 0;
                foreach (int requestedWidth in new[] { 1920, narrowWidth, 1920 })
                {
                    await ResizeAsync(requestedWidth);
                    await Program.WaitUntilAsync(() => AutomationProperties.GetName(submit) == Texts.T(submitKey),
                        () => $"Search action after language change to {nextLanguage}: {AutomationProperties.GetName(submit)}");
                    // r30-booru-nav-unified: row 2 reserves the unified item/page navigation alongside Search;
                    // mode stays inline down to 800 DIP and moves into Filter at 420 DIP (CompactFieldMinimum = 96 at single-row 800 DIP).
                    bool showMode = requestedWidth >= 800;
                    double minInputWidth = requestedWidth >= 1920 ? 320 : requestedWidth == 800 ? 96 : 160;
                    Rect inputBounds = SearchLayoutBounds(input, window);
                    Rect submitBounds = SearchLayoutBounds(submit, window);
                    Rect filterBounds = SearchLayoutBounds(overflow, window);
                    Rect rowBounds = SearchLayoutBounds(row, window).Inflate(1);
                    string measured = $"{nextLanguage}/{requestedWidth} (pass {pass}, first wide input={wideWidth}): "
                        + $"row={rowBounds}, input={inputBounds}, search={submitBounds}, filter={filterBounds}, "
                        + $"mode shown={mode.IsEffectivelyVisible} expected={showMode}, search enabled={submit.IsEffectivelyEnabled}, alternate={alternate.IsEffectivelyVisible}";
                    Require(input.IsEffectivelyVisible && inputBounds.Width >= minInputWidth
                        && submit.IsEffectivelyEnabled && AutomationProperties.GetName(submit) == Texts.T(submitKey)
                        && mode.IsEffectivelyVisible == showMode && !alternate.IsEffectivelyVisible, measured);
                    Require(rowBounds.Contains(inputBounds) && rowBounds.Contains(submitBounds) && rowBounds.Contains(filterBounds)
                        && Math.Abs(rowBounds.Right - 1 - filterBounds.Right) <= 1
                        && Math.Abs(submitBounds.Left - inputBounds.Right - 8) <= 1
                        && Math.Abs(filterBounds.Left - submitBounds.Right - 8) <= 1
                        && Math.Abs(submitBounds.Center.Y - inputBounds.Center.Y) <= 1
                        && Math.Abs(filterBounds.Center.Y - inputBounds.Center.Y) <= 1, measured);
                    Require(overflow.Focus(NavigationMethod.Tab), "The filter cannot take focus.");
                    menu.ShowAt(overflow);
                    await Program.WaitUntilAsync(() => menu.IsOpen);
                    Require(menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, Texts.T(modeKey))) == !showMode,
                        "The mode must appear in the filter when its picker is hidden.");
                    menu.Hide();
                    if (pass == 0) wideWidth = inputBounds.Width;
                    else if (pass == 1) Require(inputBounds.Width < wideWidth, measured);
                    else Require(Math.Abs(inputBounds.Width - wideWidth) <= 1, measured);
                    Capture(window, shots, $"search-layout-{nextLanguage}-{requestedWidth}" + (pass == 2 ? "-restored" : ""));
                    pass++;
                }
            }

            Require(h.ProviderRequests == requests && h.Queue.Loads.Count == loads && h.Watchers.Calls.Count == watcherCalls,
                "Search resize/language/focus caused a provider, queue or watcher call.");

            Texts.SetLanguage("en");
            mode.SelectedIndex = 0;
            input.Text = "cat";
            await ResizeAsync(640);
            using MediaNativeInput native = new(window);
            window.Activate();
            await Program.WaitUntilAsync(native.OwnerHasInputFocus);
            await SettleAsync(window);
            await native.ClickButtonAsync(submit);
            await Program.WaitUntilAsync(() => page.Model.Search.View.ExecutedQuery == "cat");
            input.Text = "dog";
            await Program.WaitUntilAsync(() => alternate.IsEnabled);
            await native.ClickAsync(overflow);
            await Program.WaitUntilAsync(() => menu.IsOpen);
            foreach (string id in new[] { "booru.toolbar.draft", "booru.toolbar.displayed", "booru.toolbar.searchActions",
                         "booru.search.watch", "booru.search.download-all", "booru.search.download-page",
                         BooruWorkbenchView.OpenSearchName + "Overflow" })
                _ = FilterEntry(menu, id);
            MenuItem alternateEntry = FilterEntry(menu, BooruWorkbenchView.AlternateSubmitName + "Overflow");
            Require(alternateEntry.InputGesture is { Key: Key.Enter, KeyModifiers: KeyModifiers.Shift }, "The alternate-search menu gesture is missing.");
            Capture(window, shots, "search-overflow-en-640");
            await native.ClickAsync(alternateEntry);
            await Program.WaitUntilAsync(() => !menu.IsOpen && input.IsFocused && page.Model.Search.View.ExecutedQuery == "dog",
                () => "Choosing the filter action did not search in a new tab and refocus the search field.");
            Require(page.View.SearchTabs.Ids.Count == 2, "The filter action did not open a second search tab.");

            async Task ResizeAsync(int width)
            {
                window.Width = width;
                await SettleAsync(window);
                await Program.WaitUntilAsync(() => window.WindowState == WindowState.Normal
                    && Math.Abs(window.ClientSize.Width - width) <= 1
                    && Math.Abs(window.Bounds.Width - window.ClientSize.Width) <= 1,
                    () => $"Search resize {Texts.Language}/{width}: native client={window.ClientSize}, bounds={window.Bounds}");
                await SettleAsync(window);
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(language);
            await SettleAsync(owner);
        }
    }

    private static async Task CheckTabStripAsync(MainWindow owner, BooruPage page, string shots)
    {
        TabControl tabs = Find<TabControl>(page, BooruWorkbenchView.TabsName);
        Button add = Find<Button>(page, BooruWorkbenchView.NewSearchTabName);
        Require(page.View.SearchTabs.Ids.Count == 0 && Find<TextBox>(page, BooruWorkbenchView.InputName).IsEffectivelyVisible,
            "The initial search field needs to be visible on an empty tab strip.");
        Click(add);
        await SettleAsync(owner);
        TabItem first = (TabItem)tabs.SelectedItem!;
        Rect firstBounds = SearchLayoutBounds(first, owner);
        Rect addBounds = SearchLayoutBounds(add, owner);
        Require(Math.Abs(firstBounds.Center.Y - addBounds.Center.Y) <= 1
            && addBounds.Size == new Size(WorkspaceMetrics.InputHeight, WorkspaceMetrics.InputHeight) && addBounds.Left >= firstBounds.Right - 1,
            $"Add-tab button does not line up with the tabs: first={firstBounds}, add={addBounds}");
        Click(add);
        await SettleAsync(owner);
        Border Marker(TabItem item) => item.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_RootBorder");
        Require(tabs.SelectedItem is TabItem active && active != first && active.Tag is int
            && HasSelectionBar(Marker(active))
            && Marker(active).BorderBrush is ISolidColorBrush activeMark && activeMark.Color.A != 0
            && Marker(first).BorderBrush is ISolidColorBrush previousMark && previousMark.Color.A == 0,
            "The accent marker did not move to the new search tab.");
        Button close = ((TabItem)tabs.SelectedItem!).GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("booru-tab-close"));
        Require(close.Bounds.Size == new Size(28, 28) && !string.IsNullOrEmpty(AutomationProperties.GetName(close)),
            "The close button lost its compact target or accessible name.");
        Capture(owner, shots, "tabs-light");
        ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
        try
        {
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
            input.Focus(NavigationMethod.Tab);
            await SettleAsync(owner);
            TabItem selected = (TabItem)tabs.SelectedItem!;
            Border marker = Marker(selected);
            static string Rgb(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            Require(page.ActualThemeVariant == ThemeVariant.Dark && ReferenceEquals(Focused(page), input)
                && marker.IsEffectivelyVisible && HasSelectionBar(marker)
                && Marker(first).BorderBrush is ISolidColorBrush inactiveMark && inactiveMark.Color.A == 0
                && marker.BorderBrush is ISolidColorBrush mark && selected.Background is ISolidColorBrush activeFill
                && page.FindResource(page.ActualThemeVariant, "Workspace.Background") is ISolidColorBrush inactiveFill
                && ContrastRules.Contrast(Rgb(mark.Color), Rgb(activeFill.Color)) >= 3
                && ContrastRules.Contrast(Rgb(mark.Color), Rgb(inactiveFill.Color)) >= 3,
                "The selected search tab lacks its accent marker after focus moves to the search input in Dark.");
            Capture(owner, shots, "tabs-dark");
        }
        finally { Application.Current.RequestedThemeVariant = theme; }
        Click(close);
        Require(ReferenceEquals(tabs.SelectedItem, first), "Closing the second tab did not restore the first search tab.");
        Click(first.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("booru-tab-close")));
        await SettleAsync(owner);
        Require(page.View.SearchTabs.Ids.Count == 0 && Find<TextBox>(page, BooruWorkbenchView.InputName).IsEffectivelyVisible,
            "Closing the last tab did not return to the empty search field.");
    }

    private static async Task CheckResultsLayoutAsync(MainWindow owner, BooruPage page)
    {
        await SettleAsync(owner);
        string summary = BooruText.SearchStatus(page.Model.Search.View, paused: false);
        PageStepper navigation = FindById<PageStepper>(page, "BooruPageStepper");
        TextBox number = navigation.Number;
        Require(AutomationProperties.GetHelpText(number)?.Contains(summary, StringComparison.Ordinal) == true
            && !Controls(page).OfType<TextBlock>().Any(block => block.IsEffectivelyVisible && block.Text == summary),
            "The search result summary must be available from the page number without a separate visible line.");
        Rect left = SearchLayoutBounds(navigation.Previous, owner), right = SearchLayoutBounds(navigation.Next, owner);
        Rect field = SearchLayoutBounds(number, owner);
        Rect group = SearchLayoutBounds(navigation, owner);
        Rect search = SearchLayoutBounds(Find<Control>(page, "BooruSearchToolbar"), owner);
        Rect tools = SearchLayoutBounds(Find<Control>(page, "BooruResultSlots"), owner);
        Rect view = SearchLayoutBounds(Find<Control>(page, "BooruViewSlot"), owner);
        Rect viewport = SearchLayoutBounds(Find<ScrollViewer>(page, "BooruResultScroll"), owner);
        Require(left.Width >= left.Height && right.Size == left.Size && group.Height == tools.Height
            && left.Right <= field.Left && field.Right <= right.Left && group.Contains(field) && group.Right < view.Left
            && Math.Abs(tools.Center.Y - search.Center.Y) <= 1 && tools.Left >= search.Right
            && Math.Abs(viewport.Top - search.Bottom - 8) <= 2 && !FindById<Control>(page, BooruWorkbenchView.NoticeBandName).IsVisible,
            $"The pager is misaligned or a line stands under the results: previous={left}, field={field}, next={right}, search={search}, tools={tools}, viewport={viewport}");
    }

    private static Rect SearchLayoutBounds(Control control, Window owner)
    {
        Point origin = control.TranslatePoint(default, owner)
            ?? throw new InvalidOperationException("Search control is not attached to the native shell: " + control.Name);
        return new Rect(origin, control.Bounds.Size);
    }

    private static async Task CheckInvalidInputAsync(BooruPage page, TextBox input)
    {
        TextBlock issue = Find<TextBlock>(page, BooruWorkbenchView.InputIssueName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Require(!issue.IsVisible, "An input issue is visible for an empty field.");
        RequireWatcherBlock(page, "booru.ui.watcher.createInvalidTags");
        input.Text = "cat blue_eyes red_hair";
        await Program.WaitUntilAsync(() => page.Model.Search.View.Parsed.Kind == BooruInputKind.Invalid && issue.IsEffectivelyVisible,
            () => "invalid input not explained under the field: " + issue.Text);
        string expected = BooruText.Issue(page.Model.Search.View.Parsed.Issue);
        Require(issue.Text == expected && issue.Classes.Contains("workspace-error"), "The visible input issue is wrong: " + issue.Text);
        Require(AutomationProperties.GetLiveSetting(issue) == AutomationLiveSetting.Polite, "The input issue is not a polite live region.");
        Require(!submit.IsEnabled && AutomationProperties.GetHelpText(submit) == expected && ToolTip.GetTip(submit) as string == expected
            && ToolTip.GetShowOnDisabled(submit), "The disabled Search does not name its reason.");
        Require(AutomationProperties.GetHelpText(input)!.StartsWith(expected, StringComparison.Ordinal), "The field lost its issue help text.");
        RequireWatcherBlock(page, "booru.ui.watcher.createInvalidTags");
        input.Text = string.Empty;
        await Program.WaitUntilAsync(() => !issue.IsVisible && string.IsNullOrEmpty(AutomationProperties.GetHelpText(submit)),
            () => "the input issue stayed after clearing the field");
    }

    private static void RequireWatcherBlock(BooruPage page, string reasonKey)
    {
        MenuFlyout menu = OpenFilter(page);
        MenuItem create = FilterEntry(menu, "booru.search.watch");
        string reason = Texts.T(reasonKey);
        Require(!create.IsEnabled && ToolTip.GetShowOnDisabled(create)
            && (ToolTip.GetTip(create) as string)?.Contains(reason, StringComparison.Ordinal) == true
            && AutomationProperties.GetHelpText(create)?.Contains(reason, StringComparison.Ordinal) == true,
            "The disabled Watch action did not explain " + reasonKey);
        menu.Hide();
    }

    private static MenuFlyout OpenFilter(BooruPage page)
    {
        Button anchor = FindById<Button>(page, BooruWorkbenchView.SearchOverflowName);
        MenuFlyout menu = (MenuFlyout)anchor.Flyout!;
        menu.ShowAt(anchor);
        return menu;
    }

    private static MenuItem FilterEntry(MenuFlyout menu, string id) => menu.Items.OfType<MenuItem>()
        .Single(item => AutomationProperties.GetAutomationId(item) == id);

    internal static void InvokeFilterCommand(BooruPage page, string id)
    {
        MenuFlyout menu = OpenFilter(page);
        MenuItem entry = FilterEntry(menu, id);
        Require(entry.Command?.CanExecute(null) == true, "Filter command unavailable: " + id);
        entry.Command!.Execute(null);
        menu.Hide();
    }

    /// <summary>The page's confirmation toasts, still passed on to the shell's toast host when there is one.</summary>
    private static List<string> CaptureToasts(BooruPage page)
    {
        List<string> toasts = new();
        Action<string>? host = page.View.ShowInfoNotice;
        page.View.ShowInfoNotice = message =>
        {
            toasts.Add(message);
            host?.Invoke(message);
        };
        return toasts;
    }

    private static async Task CheckResultAnnouncementsAsync(BooruPage page, List<string> toasts)
    {
        // booru-design-final 3: a load confirmation is a toast, said once; no notice line opens under the results.
        TextBlock notice = Find<TextBlock>(page, BooruWorkbenchView.NoticeName);
        await Program.WaitUntilAsync(() => toasts.Contains("Post #101: Added to the download queue."),
            () => "the load result was not confirmed by a toast: " + string.Join(" | ", toasts));
        Require(toasts.Count(text => text == "Post #101: Added to the download queue.") == 1 && !notice.IsEffectivelyVisible,
            "The load confirmation was repeated or also took a notice line.");
        Require(AutomationProperties.GetLiveSetting(notice) == AutomationLiveSetting.Polite, "The search notice line is not a polite live region.");
        RequireSilentCards(page, "BooruResult:");
        Control card = Cards(page, "BooruResult:").First(control => control.Name == "BooruResult:101");
        Require(card.GetVisualDescendants().OfType<Control>().Count(control => AutomationProperties.GetName(control) == "Post #101") == 0
            && card.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text == "Post #101") == 1,
            "\"Post #101\" is named more than once in its card.");
        // I8: the address is not a text line any more; it is the tooltip of the copy button, and the open button names the post.
        Require(!card.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text => text.Text == "https://danbooru.donmai.us/posts/101"),
            "The post address is still a text line in its card.");
        Button copy = card.GetVisualDescendants().OfType<Button>().Single(button => button.Name == BooruWorkbenchView.CopyLinkPrefix + "101");
        Require((ToolTip.GetTip(copy) as string)?.EndsWith("https://danbooru.donmai.us/posts/101", StringComparison.Ordinal) == true && !string.IsNullOrEmpty(AutomationProperties.GetName(copy)),
            "The copy button lacks the address as its tooltip or a name.");
    }

    private static void RequireSilentCards(Control root, string prefix)
    {
        // Rebuilt card lines never announce (their peers are new); the persistent notice lines do it once instead.
        foreach (Control card in Cards(root, prefix))
        {
            // A card that is a keyboard stop (hit and watcher cards) carries the short name the focus reads; the others stay unnamed.
            Require(card.Focusable != string.IsNullOrEmpty(AutomationProperties.GetName(card)),
                "Card " + card.Name + (card.Focusable ? " has no name for its keyboard stop." : " repeats its title as a name."));
            Require(card.GetVisualDescendants().OfType<Control>().All(control => AutomationProperties.GetLiveSetting(control) == AutomationLiveSetting.Off),
                "Card " + card.Name + " carries its own live region.");
        }
    }

    private static async Task CheckRemovalKeyboardAsync(BooruPage page, BooruUiHarness h)
    {
        Button remove = Find<Button>(page, BooruWorkbenchView.RemovePrefix + "w-error");
        bool onCard = remove.IsEffectivelyVisible;
        if (onCard)
        {
            remove.Focus(NavigationMethod.Tab);
            await Program.WaitUntilAsync(() => ReferenceEquals(Focused(page), remove), () => "Remove not focused: " + Describe(Focused(page)));
        }
        await PressWatcherAsync(page, "w-error", BooruWorkbenchView.RemovePrefix, BooruWorkbenchView.MenuRemove);
        await Program.WaitUntilAsync(() => Focused(page) is Button { Name: { } name } && name == BooruWorkbenchView.RemoveCancelPrefix + "w-error",
            () => "the removal question did not focus Cancel: " + Describe(Focused(page)));
        Button cancel = Find<Button>(page, BooruWorkbenchView.RemoveCancelPrefix + "w-error");
        Button confirm = Find<Button>(page, BooruWorkbenchView.RemoveConfirmPrefix + "w-error");
        Require(cancel.Parent is Panel answers && answers.Children.IndexOf(cancel) < answers.Children.IndexOf(confirm),
            "The destructive answer comes before Cancel.");
        cancel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => !Exists(page, BooruWorkbenchView.RemoveConfirmPrefix + "w-error")
                && Focused(page) is Button { Name: { } back, IsEffectivelyEnabled: true, IsEffectivelyVisible: true }
                && back == (onCard ? BooruWorkbenchView.RemovePrefix : BooruWorkbenchView.WatcherSearchPrefix) + "w-error",
            () => "Escape did not answer the question with Cancel: " + Describe(Focused(page)));
        Require(Shell(page).IsVisible && page.IsEffectivelyVisible && !h.Watchers.Calls.Contains("remove:w-error"), "Escape closed the shell/page or removed the watcher.");
    }

    // A work view can keep a watcher's buttons off its card; the card menu then carries the same actions under the same words.
    private static async Task PressWatcherAsync(BooruPage page, string watcherId, string buttonPrefix, string actionId, string? labelKey = null)
    {
        Button button = Find<Button>(page, buttonPrefix + watcherId);
        if (button.IsEffectivelyVisible) { Click(button); return; }
        MainWindow owner = Shell(page);
        Control card = button.GetVisualAncestors().OfType<Control>().First(control => control.ContextMenu != null
            || control.Name == "BooruWatcher:" + watcherId);
        using MediaNativeInput native = new(owner);
        card.BringIntoView();
        await SettleAsync(owner);
        await native.RightClickAsync(card, new Point(4, card.Bounds.Height / 2));
        await Program.WaitUntilAsync(() => card.ContextMenu is { IsOpen: true }, () => "watcher card menu missing");
        MenuItem action = card.ContextMenu!.Items.OfType<MenuItem>()
            .Single(item => AutomationProperties.GetAutomationId(item) == actionId);
        string? expectedLabel = labelKey == null ? button.Content as string ?? AutomationProperties.GetName(button) : Texts.T(labelKey);
        Require(action.IsEffectivelyEnabled && !string.IsNullOrEmpty(expectedLabel) && Equals(action.Header, expectedLabel),
            "The watcher card menu action is unavailable: " + actionId + " " + action.Header);
        action.BringIntoView();
        await SettleAsync(owner);
        await native.ClickAsync(action);
        await Program.WaitUntilAsync(() => card.ContextMenu is not { IsOpen: true }, () => "watcher card menu stayed open");
    }

    private static object? Focused(BooruPage page) => Shell(page).FocusManager?.GetFocusedElement();

    private static MainWindow Shell(BooruPage page) => TopLevel.GetTopLevel(page.View) as MainWindow
        ?? throw new InvalidOperationException("The Booru view has no owning shell.");

    private static string Describe(object? focused) => focused is Control { Name: { } name } ? focused.GetType().Name + ":" + name : focused?.GetType().Name ?? "nothing";

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    // The programmatic workbench names are not registered in the shell's XAML namescope.
    // Search the current view's visual tree. Presentation checks also test effective visibility.
    private static IEnumerable<Control> Controls(Control root) =>
        (root is BooruPage page ? page.View : root).GetVisualDescendants().OfType<Control>();

    private static T Find<T>(Control root, string name) where T : Control =>
        Controls(root).OfType<T>().SingleOrDefault(control => control.Name == name)
        ?? throw new InvalidOperationException("Control not found: " + name);

    private static List<FeedbackToastContent> Toasts(Window window) => window.GetVisualDescendants().OfType<NotificationCard>()
        .Where(card => !card.IsClosing && !card.IsClosed).Select(card => card.Content).OfType<FeedbackToastContent>().ToList();

    internal static T FindById<T>(Control root, string id) where T : Control =>
        Controls(root).OfType<T>().SingleOrDefault(control => AutomationProperties.GetAutomationId(control) == id)
        ?? throw new InvalidOperationException("Automation control not found: " + id);

    private static async Task InvokeResultMenuAsync(Control hit, string actionId, Key key, KeyModifiers modifiers)
    {
        Require(hit.Focus(NavigationMethod.Tab), "The result card did not take keyboard focus.");
        hit.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
        await Program.WaitUntilAsync(() => hit.ContextMenu is { IsOpen: true }, () => "The keyboard did not open the result menu.");
        ContextMenu menu = hit.ContextMenu!;
        menu.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = modifiers });
        try
        {
            MenuItem item = menu.Items.OfType<MenuItem>().Single(entry => AutomationProperties.GetAutomationId(entry) == actionId);
            Require(item.IsEffectivelyEnabled && item.Command?.CanExecute(null) == true, "The keyboard result menu disabled " + actionId);
            item.Command!.Execute(null);
        }
        finally { menu.Close(); }
    }

    private static async Task CheckLocalLoadFilterAndFollowTagAsync(Window owner, string shots)
    {
        BooruUiHarness fixture = new();
        fixture.Queue.States["101"] = BooruLocalState.NotLoaded;
        fixture.Queue.States["102"] = BooruLocalState.Loaded;
        fixture.Queue.States["103"] = BooruLocalState.Unknown;
        fixture.Queue.States["104"] = BooruLocalState.Queued;
        fixture.Queue.States["105"] = BooruLocalState.DownloadFailed;
        fixture.Queue.States["106"] = BooruLocalState.NotLoaded;
        fixture.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(page == 1
            ? BooruUiFixtures.Page(query, page, false, BooruUiFixtures.Post("101"), BooruUiFixtures.Post("102"),
                BooruUiFixtures.Post("103"), BooruUiFixtures.Post("104"), BooruUiFixtures.Post("105"),
                BooruUiFixtures.Post("106", original: BooruOriginalAccess.Restricted))
            : BooruUiFixtures.Page(query, page, true)));
        using BooruPage page = new(fixture.Services);
        Window window = new() { Content = page, Width = 1040, Height = 720 };
        try
        {
            window.Show(owner);
            page.ApplyWorkView(WorkView.Advanced, viewChanged: true);
            page.ShowQuery("cat blue_eyes");
            await page.View.SubmitSearchAsync();
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 6
                && page.Model.Search.View.Rows.Any(row => row.Load == BooruRowLoad.DownloadFailed));
            Require(Text(page).Contains(Texts.T("booru.ui.loadFilter.unknown")), "The result without local data lost its unknown state.");
            CaptureState("load-all");

            Button filter = FindById<Button>(page, BooruWorkbenchView.SearchOverflowName);
            TextBlock notice = Find<TextBlock>(page, BooruWorkbenchView.NoticeName);
            List<string> toasts = CaptureToasts(page);
            Require(Find<Border>(page, "BooruResult:104").Focus(), "The result receiving a load notice could not take focus.");
            fixture.Queue.States["104"] = BooruLocalState.Loaded;
            fixture.Queue.RaiseLocalStatesChanged();
            await Program.WaitUntilAsync(() => toasts.Contains("Post #104: Already in your library."));
            Require(!notice.IsEffectivelyVisible, "The load confirmation of post #104 also took a notice line.");
            Require(Find<Border>(page, "BooruResult:101").Focus(), "A different result could not take focus.");
            Require(toasts.Count == 1 && !notice.IsEffectivelyVisible, "Moving to #101 repeated the confirmation of post #104.");
            fixture.Queue.States["104"] = BooruLocalState.Queued;
            fixture.Queue.RaiseLocalStatesChanged();
            await Program.WaitUntilAsync(() => page.Model.Search.View.Rows.Any(row => row.Post.PostId == "104" && row.Load == BooruRowLoad.AlreadyQueued));
            await MarkAsync("101");
            await MarkAsync("102");
            await SelectFilterAsync(BooruLoadFilter.Saved, "102");
            Require(Selected("102"), "Saved lost the selection of its visible hit.");
            CaptureState("load-saved");
            ChooseFilter(BooruLoadFilter.All);
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 6);
            Require(Selected("101") && Selected("102"), "All did not recover both marked hits.");
            await SelectFilterAsync(BooruLoadFilter.Saved, "102");

            Require(page.View.OpenResultViewer("102"), "The saved result did not open in its own window.");
            BooruResultViewerWindow viewer = window.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
            await Program.WaitUntilAsync(() => viewer.IsVisible && !Find<Button>(viewer, "BooruViewerNext").IsEnabled);
            fixture.Queue.States["104"] = BooruLocalState.Loaded;
            fixture.Queue.RaiseLocalStatesChanged();
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 2);
            await Program.WaitUntilAsync(() => viewer.IsVisible && Find<Button>(viewer, "BooruViewerNext").IsEnabled,
                () => "The saved viewer closed or did not add its newly visible neighbor.");
            Require(viewer.CurrentPostId == "102", "A different download changed the viewer's current post.");
            Click(Find<Button>(viewer, "BooruViewerNext"));
            Require(viewer.CurrentPostId == "104", "Next did not reach the newly visible result.");
            Click(Find<Button>(viewer, "BooruViewerPrevious"));
            Require(viewer.CurrentPostId == "102", "Previous did not return to the still-visible result.");

            await SelectFilterAsync(BooruLoadFilter.ToLoad, "101");
            await Program.WaitUntilAsync(() => !viewer.IsVisible);
            await viewer.Cleanup;
            Require(Selected("101"), "To load lost the selection of its visible hit.");
            CaptureState("load-to-download");
            page.View.SetResultView(BooruResultView.Grid, save: false);
            await SettleAsync(window);
            Require(Cards(page, "BooruResult:").Single().Name == "BooruResult:101", "The grid lost the filter.");
            CaptureState("load-grid");
            page.View.SetResultView(BooruResultView.Gallery, save: false);
            await SettleAsync(window);
            Require(page.View.Gallery.CurrentPostId == "101", "The gallery lost the filter.");
            // The filter explanation is available on the page number and the filter.
            Require(AutomationProperties.GetHelpText(FindById<TextBox>(page, "BooruPageNumber"))?.Contains(LoadSummary(1)) == true
                && AutomationProperties.GetHelpText(filter)?.Contains(LoadSummary(1)) == true
                && !notice.IsEffectivelyVisible, "The gallery hid the filter explanation or showed another post’s notice.");
            CaptureState("load-gallery");
            page.View.SetResultView(BooruResultView.List, save: false);
            await SettleAsync(window);
            Require(fixture.Search.Requests == 1 && fixture.Queue.Loads.Count == 0,
                "A local filter change searched the source or queued an original.");

            Button chip = FindById<Button>(page, BooruWorkbenchView.ResultTagPrefix + "101:cat");
            await InvokeResultMenuAsync(chip, BooruWorkbenchView.MenuTagFollow, Key.F10, KeyModifiers.Shift);
            await Program.WaitUntilAsync(() => page.Model.Watchers.HasWatcherFor("cat"));
            Require(fixture.Watchers.Snapshot.Single().Query == "cat" && fixture.Watchers.Checks == 0
                && fixture.Queue.Loads.Count == 0 && fixture.Search.Requests == 1 && page.Model.Search.View.Input == "cat blue_eyes",
                "Following the tag changed the draft, ran a check, or used a query other than the tag.");
            page.View.ShowWatchers();
            await SettleAsync(window);
            CaptureState("follow-watcher");
            page.View.CloseWatchers();

            fixture.Queue.States["101"] = BooruLocalState.Queued;
            fixture.Queue.RaiseLocalStatesChanged();
            string filterEmpty = Texts.T("booru.ui.loadFilter.noMatches", Texts.T("booru.ui.loadFilter.toLoad"));
            await Program.WaitUntilAsync(() => filter.IsEffectivelyVisible && Cards(page, "BooruResult:").Count == 0
                && Text(page).Contains(LoadSummary(0)) && Text(page).Contains(filterEmpty, StringComparison.Ordinal));
            Require(page.Model.Search.View.HasNextPage && fixture.Search.Requests == 1,
                "A local state transition affected the source paging.");
            CaptureState("load-empty-filter");

            ChooseFilter(BooruLoadFilter.All);
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 6);
            Require(Selected("101") && Selected("102"), "A queue event cleared a mark hidden by the active filter.");
            ChooseFilter(BooruLoadFilter.ToLoad);
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 0);
            await SettleAsync(window);
            // List and grid carry the page number inline (r27), also while the local filter hides every hit.
            TextBox jump = FindById<TextBox>(page, "BooruPageNumber");
            Require(jump.Focus(), "The empty local filter lost keyboard access to the page number.");
            jump.Text = "2";
            Press(jump, Key.Enter);
            await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Count == 0 && filter.IsEffectivelyVisible
                && !Text(page).Contains(LoadSummary(0)) && !Text(page).Contains(filterEmpty, StringComparison.Ordinal));
            Require(page.Model.Search.View.Status == BooruSearchStatus.Empty && page.Model.Search.View.LoadFilter == BooruLoadFilter.ToLoad,
                "The actual empty page lost the filter or the source's empty result.");
            CaptureState("load-empty-page");

            bool Selected(string id) => Find<CheckBox>(page, "BooruSelect:" + id).IsChecked == true;
            static string LoadSummary(int shown) => Texts.T("booru.ui.loadFilter.summary",
                shown, 6, Texts.T("booru.ui.loadFilter.toLoad"), 6 - shown);

            async Task MarkAsync(string id)
            {
                Control hit = Find<Border>(page, "BooruResult:" + id);
                Require(hit.Focus(), "The result did not take focus for selection.");
                Press(hit, Key.Space);
                await SettleAsync(window);
                Require(Selected(id), "Space did not mark " + id);
            }

            static void Press(Control source, Key key) =>
                source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = source, Key = key });

            void ChooseFilter(BooruLoadFilter choice)
            {
                MenuFlyout menu = OpenFilter(page);
                FilterEntry(menu, "BooruLoadFilter:" + choice).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Hide();
            }

            async Task SelectFilterAsync(BooruLoadFilter choice, string postId)
            {
                await SettleAsync(window);
                ChooseFilter(choice);
                await Program.WaitUntilAsync(() => Cards(page, "BooruResult:").Select(card => card.Name)
                    .SequenceEqual(new[] { "BooruResult:" + postId }));
                Require(page.Model.Search.View.HasNextPage, "A local filter removed the next source page.");
            }
        }
        finally { window.Close(); }

        void CaptureState(string state) => Program.CaptureWindow(window, $"smoke-booru-r1b-{state}-light-en.png", shots);
    }

    private static bool Exists(Control root, string name) => Controls(root).Any(control => control.Name == name);

    private static List<Control> Cards(Control root, string prefix) => Controls(root).OfType<Border>()
        .Where(border => border.Name is { } name && name.StartsWith(prefix, StringComparison.Ordinal)).Cast<Control>().ToList();

    private static int Previews(Control root) =>
        Controls(root).OfType<Image>().Count(image => image.IsEffectivelyVisible && image.Source is Bitmap
            && AutomationProperties.GetAutomationId(image)?.StartsWith("BooruPreview:", StringComparison.Ordinal) == true);

    private static string Text(Control root) => string.Join('\n', Controls(root).Where(control => control.IsEffectivelyVisible)
        .Select(control => control switch
        {
            TextBlock block => block.Text,
            ContentControl { Content: string content } => content,
            _ => null
        }).Where(text => !string.IsNullOrEmpty(text)));

    private static void Click(Button button)
    {
        Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "Button is not clickable: " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Capture(Window window, string directory, string name)
    {
        window.UpdateLayout();
        double scale = window.RenderScaling;
        PixelSize size = new((int)Math.Ceiling(window.Bounds.Width * scale), (int)Math.Ceiling(window.Bounds.Height * scale));
        using RenderTargetBitmap bitmap = new(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        string path = Path.Combine(directory, "booru-" + name + ".png");
        bitmap.Save(path);
        Console.WriteLine("SMOKE booru screenshot: " + path + " (" + size + ")");
    }

    private static async Task SettleAsync(Window? window = null)
    {
        await Dispatcher.UIThread.InvokeAsync(() => window?.UpdateLayout(), DispatcherPriority.Background);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
