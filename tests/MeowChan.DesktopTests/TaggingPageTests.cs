using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// PT2 (PLAN-POWER-TAGGEN §1.3): the tagging page. The pure rules (filter, counters, start label, moves), the catalog commands of its
// list and the work-view rows, then the page itself over a real host and tag-queue.json: states, order, removal, clearing and the
// stamp change the file, and 2 000 entries open well inside the budget.
[Collection("Localization")]
public sealed class TaggingPageTests : IDisposable
{
    private static readonly ResourceId Thread = new("4chan", "g", "123");
    private static readonly DateTimeOffset T0 = new(2026, 11, 14, 8, 0, 0, TimeSpan.Zero);

    public TaggingPageTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static TagQueueItem Item(int n, TagQueueState state = TagQueueState.Open, ResourceId? thread = null) =>
        new(thread ?? Thread, "/media/123", "asset-" + n, (n % 16).ToString("x") + new string('a', 63), 100 + n, "media-" + n, "original",
            "p" + n, null, null, null, false, null, "file-" + n + ".png", SavedMediaKind.Image, state, T0.AddSeconds(n));

    private static TagQueueSnapshot Queue(int cursor, params TagQueueItem[] items) =>
        new(1, cursor, Array.Empty<string>(), items, TagQueueLoadState.Ready);

    private static T FindByAutomationId<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);

    [Fact]
    public void TheFilterKeepsTheQueueOrderAndMarksWhereTheWalkContinues()
    {
        TagQueueSnapshot queue = Queue(1, Item(1, TagQueueState.Done), Item(2, TagQueueState.Skipped), Item(3), Item(4, TagQueueState.Done), Item(5));
        IReadOnlyList<TaggingQueueRow> all = TaggingQueueView.Rows(queue, TaggingQueueFilter.All);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, all.Select(row => row.Number));
        // The cursor stands on a skipped entry: "continue" starts at the next open one, and only that row is marked.
        Assert.Equal(new[] { 3 }, all.Where(row => row.Next).Select(row => row.Number));
        Assert.Equal(new[] { 3, 5 }, TaggingQueueView.Rows(queue, TaggingQueueFilter.Open).Select(row => row.Number));
        Assert.Equal(new[] { 1, 4 }, TaggingQueueView.Rows(queue, TaggingQueueFilter.Done).Select(row => row.Number));
        Assert.Equal(new[] { 2 }, TaggingQueueView.Rows(queue, TaggingQueueFilter.Skipped).Select(row => row.Number));
        Assert.Equal("Entry 3: file-3.png, Open, the walk continues here", all[2].AccessibleName);
        Assert.Equal("Entry 1: file-1.png, Finished", all[0].AccessibleName);
        Assert.Equal("4chan · /g/ · No. 123", all[0].SourceText);
        Assert.Equal("Image", all[0].KindText);
    }

    [Fact]
    public void NamedGroupRowsCountersAndStartPositionStayInsideTheSelectedScope()
    {
        TagQueueGroup group = new("group-1", "Review", 0, new[] { "common" });
        TagQueueItem[] items =
        {
            Item(1, TagQueueState.Done) with { GroupId = group.Id },
            Item(2) with { GroupId = group.Id },
            Item(3),
            Item(4, TagQueueState.Skipped) with { GroupId = group.Id },
            Item(5)
        };
        TagQueueSnapshot queue = new(1, 1, Array.Empty<string>(), items, TagQueueLoadState.Ready, new[] { group });
        IReadOnlyList<TaggingQueueRow> rows = TaggingQueueView.Rows(queue, TaggingQueueFilter.All, null, group.Id, false);
        Assert.Equal(new[] { 1, 2, 4 }, rows.Select(row => row.Number));
        Assert.Equal(new[] { "Review", "Review", "Review" }, rows.Select(row => row.GroupName));
        Assert.Equal(1, rows.Count(row => row.Next));
        Assert.Equal(new TaggingQueueCounts(1, 1, 1), TaggingQueueView.Counts(queue, group.Id));
        Assert.Equal("Open: 1 · Finished: 1 · Skipped: 1", TaggingQueueView.ProgressText(queue, group.Id, false));
        Assert.Equal("Continue tagging (no. 2)", TaggingQueueView.StartLabel(queue, group.Id, false));
        Assert.Equal(new[] { "All groups", "Without group", "Review" }, TaggingQueueView.GroupChoices(queue).Select(choice => choice.Label));
        Assert.Equal(new[] { 3, 5 }, TaggingQueueView.Rows(queue, TaggingQueueFilter.All, null, null, true).Select(row => row.Number));
    }

    [Fact]
    public void TheProgressCountsEveryStateAndNeverRoundsUpToAHundredPercent()
    {
        TagQueueSnapshot queue = Queue(0, Enumerable.Range(1, 200).Select(n => Item(n, n <= 199 ? TagQueueState.Done : TagQueueState.Open)).ToArray());
        Assert.Equal("Open: 1 · Finished: 199 · Skipped: 0", TaggingQueueView.ProgressText(queue));
        Assert.Equal(0.995, TaggingQueueView.Share(queue), 3);
        Assert.Equal("99%", TaggingQueueView.PercentText(queue));
        Assert.Equal(0, TaggingQueueView.Share(TagQueueSnapshot.Empty));
        Texts.SetLanguage("de");
        Assert.Equal("Offen: 1 · Erledigt: 199 · Übersprungen: 0", TaggingQueueView.ProgressText(queue));
        Assert.Equal("99 %", TaggingQueueView.PercentText(queue));
    }

    [Fact]
    public void TheStartButtonStartsAFreshQueueContinuesAWalkedOneAndIsOffWithoutOpenEntries()
    {
        Assert.Equal("Start tagging", TaggingQueueView.StartLabel(Queue(0, Item(1), Item(2))));
        Assert.Equal("Continue tagging (no. 2)", TaggingQueueView.StartLabel(Queue(1, Item(1, TagQueueState.Done), Item(2), Item(3))));
        // Nothing decided, but the cursor was moved behind the first open entry: that is a continue, too.
        Assert.Equal("Continue tagging (no. 2)", TaggingQueueView.StartLabel(Queue(1, Item(1), Item(2))));
        Assert.Null(TaggingQueueView.StartLabel(Queue(0, Item(1, TagQueueState.Done), Item(2, TagQueueState.Skipped))));
        Assert.Null(TaggingQueueView.StartLabel(TagQueueSnapshot.Empty));
    }

    [Fact]
    public void AMoveLandsOnTheNeighbouringShownEntryAndStopsAtTheEdges()
    {
        TagQueueSnapshot queue = Queue(0, Item(1), Item(2, TagQueueState.Done), Item(3), Item(4));
        Assert.Null(TaggingQueueView.MoveTarget(queue, TaggingQueueFilter.All, Item(1).Key, -1));
        Assert.Equal(1, TaggingQueueView.MoveTarget(queue, TaggingQueueFilter.All, Item(1).Key, 1));
        // Under "Open" the finished entry 2 is hidden: entry 3 moves past it in one step.
        Assert.Equal(0, TaggingQueueView.MoveTarget(queue, TaggingQueueFilter.Open, Item(3).Key, -1));
        Assert.Equal(2, TaggingQueueView.MoveTarget(queue, TaggingQueueFilter.Open, Item(1).Key, 1));
        Assert.Null(TaggingQueueView.MoveTarget(queue, TaggingQueueFilter.All, Item(4).Key, 1));
        Assert.Null(TaggingQueueView.MoveTarget(queue, TaggingQueueFilter.All, Item(9).Key, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TaggingQueueView.MoveTarget(queue, TaggingQueueFilter.All, Item(1).Key, 2));
    }

    [Fact]
    public void TheGroupComboBoxSurvivesItsItemsSourceBeingSwappedAndTheTemplateToleratesAMissingItem()
    {
        IDataTemplate template = TaggingPage.GroupChoiceTemplate();
        // The selection box builds the template without an item while the source is replaced: no exception, empty text.
        Assert.Equal(string.Empty, Assert.IsType<Desktop.Controls.IconLabel>(template.Build(null)).Label.Text ?? string.Empty);
        Assert.Equal("Review", Assert.IsType<Desktop.Controls.IconLabel>(template.Build(new TaggingGroupChoice("g", false, "Review"))).Label.Text);

        TagQueueGroup group = new("group-1", "Review", 0, new[] { "common" });
        TagQueueSnapshot queue = new(1, 0, Array.Empty<string>(), new[] { Item(1) with { GroupId = group.Id } }, TagQueueLoadState.Ready, new[] { group });
        IReadOnlyList<TaggingGroupChoice> first = TaggingQueueView.GroupChoices(queue);
        IReadOnlyList<TaggingGroupChoice> second = TaggingQueueView.GroupChoices(queue);
        ComboBox box = new()
        {
            ItemTemplate = template,
            Template = new FuncControlTemplate<ComboBox>((owner, scope) =>
            {
                ContentPresenter selected = new() { Name = "PART_SelectedItem" };
                selected[!ContentPresenter.ContentProperty] = owner[!ComboBox.SelectionBoxItemProperty];
                selected[!ContentPresenter.ContentTemplateProperty] = owner[!ItemsControl.ItemTemplateProperty];
                scope.Register("PART_SelectedItem", selected);
                Avalonia.Controls.Primitives.Popup popup = new() { Name = "PART_Popup" };
                scope.Register("PART_Popup", popup);
                return new Panel { Children = { selected, popup } };
            })
        };
        box.ApplyTemplate();
        // The order RenderGroups uses on every Render: replace the source, then restore the selection (here by an equal choice).
        box.ItemsSource = first;
        box.SelectedItem = first[2];
        box.ItemsSource = second;
        box.SelectedItem = second[2];
        box.ItemsSource = TaggingQueueView.GroupChoices(TagQueueSnapshot.Empty);
        box.SelectedItem = ((IReadOnlyList<TaggingGroupChoice>)box.ItemsSource)[0];
        Assert.Equal("All groups", ((TaggingGroupChoice)box.SelectedItem!).Label);
    }

    [Fact]
    public void ImportsAndProviderMediaAreNamedByTheirSource()
    {
        Assert.Equal("Own imports", TaggingQueueView.SourceText(Item(1, thread: Import.ManualImportIdentity.Thread(Guid.NewGuid()))));
        Assert.Equal("Danbooru", TaggingQueueView.SourceText(Item(1, thread: new ResourceId(BooruMediaIdentity.Source, BooruMediaIdentity.Board, "7"))));
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux, "tagging.continue-here", "Ctrl+Enter")]
    [InlineData(ShortcutPlatform.Linux, "tagging.remove", "Delete")]
    [InlineData(ShortcutPlatform.Linux, "tagging.move-up", "Alt+Up")]
    [InlineData(ShortcutPlatform.Linux, "tagging.move-down", "Alt+Down")]
    [InlineData(ShortcutPlatform.MacOS, "tagging.remove", "⌘⌫ / ⌦")]
    public void TheListKeysAreCatalogCommandsOfTheTaggingContextWithoutConflicts(ShortcutPlatform platform, string id, string display)
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.Empty(bindings.Issues);
        Assert.Equal(display, bindings.Display(id));
        // Delete also acts on the media page (revision 20): there it removes selected media that are queued from the queue, never files.
        Assert.Equal(id == "tagging.remove" ? new[] { "tagging", "media" } : new[] { "tagging" }, CommandCatalog.Get(id).ExecutionContexts);
        Assert.Contains(id, EffectiveShortcutBindings.YieldingDefaultCommandIds);
    }

    [Fact]
    public void ThePageIsAFooterPageBehindMediaWithTheDigitOfTheFooterNumberingAndKeepsItsAppMenuEntry()
    {
        Assert.True(MainPageOrder.Contains("navigation.tagging"));
        Assert.Equal("navigation.media", MainPageOrder.CommandIds[MainPageOrder.CommandIds.ToList().IndexOf("navigation.tagging") - 1]);
        Assert.Equal(4, MainPageOrder.Digit("navigation.tagging")); // F1: numbered like every footer page, behind Media in the default layout
        Assert.Equal(MainWindow.WorkspacePage.Tagging, MainWindow.PageFor("navigation.tagging"));
        CommandDefinition navigation = CommandCatalog.Get("navigation.tagging");
        Assert.Equal(new[] { "footer", "tools-menu" }, navigation.Contexts); // F1: no ⋯ menu entry any more
        Assert.Equal("tag", navigation.Icon);
        Assert.Equal(CommandScope.Application, navigation.Scope);
        Assert.Null(navigation.Shortcut);
        // The footer digit first, then the fixed letter K (revision 15).
        Assert.Equal(new[] { "Ctrl+4", "Ctrl+Shift+K" }, EffectiveShortcutBindings.Defaults(navigation).Select(g => g.Display(ShortcutPlatform.Linux)));
        Assert.Equal("Tagging", navigation.Label);
        foreach (string id in new[] { "tagging.start", "tagging.mark-done", "tagging.mark-open", "tagging.mark-skipped", "tagging.add", "tagging.clear-done", "tagging.clear" })
        {
            // Revision 19 (decision #125) / revision 38 (K1): Primary+P starts tagging; D, O and S mark done, open and skipped in the queue list; the remaining page commands stay without a key.
            string[] expected = id switch { "tagging.start" => ["P"], "tagging.mark-done" => ["D"], "tagging.mark-open" => ["O"], "tagging.mark-skipped" => ["S"], _ => [] };
            Assert.Equal(expected, EffectiveShortcutBindings.Defaults(CommandCatalog.Get(id)).Select(g => g.Key));
            Assert.Equal(new[] { "tagging" }, CommandCatalog.Get(id).ExecutionContexts);
        }
    }

    [Fact]
    public void TheFooterButtonIsWiredLikeTheOtherPagesWithAnIconAndALocalizedName()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Source())!, "../.."));
        string markup = File.ReadAllText(Path.Combine(root, "Desktop/Shell/MainWindow.axaml"));
        // Footer button and More entry (the ⋯ menu has no page entries since F1) call the one handler, which builds the page lazily through ShowTaggingPage.
        Assert.Contains("x:Name=\"TaggingNavigationButton\" Classes=\"nav localized\" Tag=\"nav.tagging\"", markup, StringComparison.Ordinal);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(markup, "Tag=\"nav.tagging\"[^>]*Click=\"OnTaggingNavigationClick\"").Count);
        string navigation = File.ReadAllText(Path.Combine(root, "Desktop/Shell/MainWindow.Navigation.cs"));
        Assert.Contains("if (!ShowTaggingPage()) return;", navigation[navigation.IndexOf("private void OnTaggingNavigationClick", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains("TaggingNavigationButton.IsSelected = page == WorkspacePage.Tagging;", navigation, StringComparison.Ordinal);
        // Tooltip and accessible name come from the command adapter; the icon is a catalog mask that exists as a file.
        Assert.True(File.Exists(Path.Combine(root, "Assets/icons/feather/masks/" + CommandCatalog.Get("navigation.tagging").Icon + ".png")));
        Assert.StartsWith("Tagging", CommandBindings.Tooltip("navigation.tagging"), StringComparison.Ordinal);
        Texts.SetLanguage("de");
        Assert.Equal("Taggen", CommandCatalog.Label("navigation.tagging"));
        Assert.Equal("Taggen", Texts.T("nav.tagging"));
        Texts.SetLanguage("en");
        Assert.Equal("Tagging", Texts.T("nav.tagging"));
    }

    private static string Source([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Fact]
    public void TheWorkViewsKeepTheQueueAndThinOutOnlyTheToolbar()
    {
        foreach (WorkView view in WorkViewSetting.All)
        {
            foreach (string id in new[] { "tagging.progress", "tagging.start", "tagging.list", "tagging.error", "tagging.stamp", "tagging.filter" })
                Assert.True(WorkViewPolicy.OnSurface(WorkViewPolicy.Resolve(id, view)), id + " in " + view);
            Assert.Equal(Presence.Required, WorkViewPolicy.Resolve("tagging.help", view));
        }
        Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve("tagging.toolbar.clear-done", WorkView.Barebones));
        // The work views prefer overflow. The header uses spare space for these actions.
        foreach (WorkView view in WorkViewSetting.All)
        {
            Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve("tagging.toolbar.clear-done", view));
            Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve("tagging.toolbar.clear", view));
        }
        // The footer button: Barebones keeps the page under More, Simple and Advanced show it directly (like Media).
        Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve("shell.footer.tagging", WorkView.Barebones));
        Assert.Equal(Presence.Direct, WorkViewPolicy.Resolve("shell.footer.tagging", WorkView.Simple));
        Assert.Equal(Presence.Direct, WorkViewPolicy.Resolve("shell.footer.tagging", WorkView.Advanced));
        Assert.Equal("navigation.tagging", WorkViewPolicy.Get("shell.footer.tagging").CommandId);
        Assert.Equal(new[] { WorkViewPage.Shell, WorkViewPage.Tagging }, WorkViewHelp.HelpPages(nameof(MainWindow.WorkspacePage.Tagging), false));
    }

    private static async Task<DesktopSessionHost> StartAsync(string directory)
    {
        DesktopSessionHost host = new(directory, Array.Empty<IImageBoard>());
        await host.StartAsync();
        return host;
    }

    [Fact]
    public async Task ThePageWorkChangesStatesOrderAndEntriesInTheQueueFile()
    {
        using TempDirectory temp = new();
        await using (DesktopSessionHost host = await StartAsync(temp.Path))
        {
            await host.EnqueueTagQueueAsync(Enumerable.Range(1, 4).Select(n => Item(n)).ToArray());
            TaggingQueueController work = new(host);
            await work.LoadAsync();
            Assert.True(work.CanChange);
            Assert.Equal(4, work.Queue.Count);
            Assert.Equal("Start tagging", TaggingQueueView.StartLabel(work.Queue));

            Assert.True(await work.SetStatesAsync(new[] { Item(1).Key, Item(2).Key }, TagQueueState.Done));
            Assert.Equal(new[] { TagQueueState.Done, TagQueueState.Done, TagQueueState.Open, TagQueueState.Open }, host.GetTagQueue()!.Items.Select(item => item.State));
            Assert.Equal("Marked as finished: 2.", work.Status);
            Assert.Equal("Open: 2 · Finished: 2 · Skipped: 0", TaggingQueueView.ProgressText(work.Queue));
            Assert.Equal("Continue tagging (no. 3)", TaggingQueueView.StartLabel(work.Queue));
            // Marking what already has the state is no change and no write.
            long revision = work.Queue.Revision;
            Assert.False(await work.SetStatesAsync(new[] { Item(1).Key }, TagQueueState.Done));
            Assert.Equal(revision, host.GetTagQueue()!.Revision);

            // Entry 4 moves up past entry 3; "continue here" on it puts the walk's cursor there.
            Assert.True(await work.MoveAsync(Item(4).Key, TaggingQueueFilter.All, -1));
            Assert.Equal(new[] { "asset-1", "asset-2", "asset-4", "asset-3" }, host.GetTagQueue()!.Items.Select(item => item.AssetId));
            Assert.Equal("Moved to position 3.", work.Status);
            Assert.False(await work.MoveAsync(Item(1).Key, TaggingQueueFilter.All, -1));
            Assert.True(await work.SetCursorAsync(2));
            Assert.Equal(2, host.GetTagQueue()!.Cursor);
            Assert.Equal("Continue tagging (no. 3)", TaggingQueueView.StartLabel(work.Queue));

            Assert.True(await work.ClearFinishedAsync());
            Assert.Equal(new[] { "asset-4", "asset-3" }, host.GetTagQueue()!.Items.Select(item => item.AssetId));
            Assert.Equal("Finished entries removed: 2.", work.Status);
            Assert.False(await work.ClearFinishedAsync());

            Assert.True(await work.RemoveAsync(new[] { Item(3).Key }));
            Assert.Equal(new[] { "asset-4" }, host.GetTagQueue()!.Items.Select(item => item.AssetId));
            Assert.Equal("Removed from the queue: 1.", work.Status);

            // A change made elsewhere (the media page adds) reaches the page through the passive refresh.
            await host.EnqueueTagQueueAsync(new[] { Item(7) });
            Assert.True(await work.RefreshAsync());
            Assert.Equal(2, work.Queue.Count);
            Assert.False(await work.RefreshAsync());
        }
        // Everything above was written before it completed.
        await using DesktopSessionHost again = await StartAsync(temp.Path);
        Assert.Equal(new[] { "asset-4", "asset-7" }, (await again.LoadTagQueueAsync()).Items.Select(item => item.AssetId));
    }

    [Fact]
    public async Task TheStampEditorChecksNamesKeepsTheLimitAndWritesTheQueueStamp()
    {
        using TempDirectory temp = new();
        await using DesktopSessionHost host = await StartAsync(temp.Path);
        TaggingQueueController work = new(host);
        await work.LoadAsync();
        Assert.True(await work.AddStampAsync("surface", 2));
        Assert.True(await work.AddStampAsync("  wip ", 2));
        Assert.Equal(new[] { "surface", "wip" }, host.GetTagQueue()!.Stamp);
        Assert.Equal("“wip” added to the stamp.", work.Status);
        Assert.False(await work.AddStampAsync("Surface", 2));
        Assert.Equal("“Surface” is already in the stamp.", work.Status);
        Assert.False(await work.AddStampAsync("third", 2));
        Assert.Equal("The stamp is full (limit: 2). Remove a tag from it first.", work.Status);
        Assert.False(await work.AddStampAsync("   ", 2));
        Assert.True(await work.AddStampAsync("third", 3));
        Assert.Equal(new[] { "surface", "wip", "third" }, host.GetTagQueue()!.Stamp);
        Assert.True(await work.RemoveStampAsync("surface"));
        Assert.Equal(new[] { "wip", "third" }, host.GetTagQueue()!.Stamp);
        Assert.Equal("“surface” removed from the stamp.", work.Status);
        Assert.False(await work.RemoveStampAsync("surface"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearingEmptiesTheQueueAndRecoversAnUnreadableFile(bool hasPreviousSnapshot) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory temp = new();
            await using DesktopSessionHost host = await StartAsync(temp.Path);
            TagQueueItem[] items = [Item(1), Item(2)];
            await host.EnqueueTagQueueAsync(items);
            TaggingQueueController work = new(host);
            await work.LoadAsync();
            Assert.True(await work.ClearAllAsync(resetDamaged: false));
            Assert.Equal(0, host.GetTagQueue()!.Count);
            Assert.Equal("The tagging queue is empty now.", work.Status);
            Assert.Null(TaggingQueueView.StartLabel(work.Queue));

            await host.EnqueueTagQueueAsync(items);
            TaggingPage page = new(host);
            Window window = new() { Content = page, Width = 760, Height = 640 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                if (hasPreviousSnapshot) await page.ActivateAsync();

                const string brokenJson = "{ not json";
                string file = Path.Combine(temp.Path, TagQueueStore.FileName);
                await File.WriteAllTextAsync(file, brokenJson);
                await page.ActivateAsync();
                Assert.Equal(hasPreviousSnapshot ? items.Length : 0, page.Queue.Count);
                TaggingQueueController damaged = new(host);
                await damaged.LoadAsync();
                Assert.NotNull(damaged.LoadError);
                Assert.False(damaged.CanChange);
                Assert.Equal(Texts.T("queue.error.unreadable"), damaged.ErrorText);

                Dispatcher.UIThread.RunJobs();
                TextBlock question = FindByAutomationId<TextBlock>(page, "tagging.clear-question");
                Button cancel = FindByAutomationId<Button>(page, "tagging.clear-cancel");
                Button confirm = FindByAutomationId<Button>(page, "tagging.clear-confirm-action");
                AskReset();
                Assert.True(cancel.IsFocused);
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(page.ClearQuestionOpen);
                Assert.Equal(brokenJson, await File.ReadAllTextAsync(file));
                Assert.Empty(Directory.GetFiles(temp.Path, TagQueueStore.FileName + ".corrupt-*"));

                AskReset();
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !page.IsBusy && host.TagQueueError == null, "the confirmed queue reset");
                Assert.True(await damaged.RefreshAsync());
                Assert.Null(damaged.LoadError);
                TagQueueSnapshot reset = await host.LoadTagQueueAsync();
                Assert.Equal(0, reset.Count);
                Assert.Empty(reset.Groups);
                Assert.Empty(reset.Stamp);
                Assert.Contains(Directory.GetFiles(temp.Path, TagQueueStore.FileName + ".corrupt-*"),
                    path => File.ReadAllText(path) == brokenJson);

                void AskReset()
                {
                    Assert.True(page.ClearButton.Command!.CanExecute(null));
                    page.ClearButton.Command.Execute(null);
                    window.UpdateLayout();
                    Assert.True(question.IsEffectivelyVisible);
                    string prompt = question.Text!;
                    Assert.Contains("The number of entries is unknown.", prompt);
                    Assert.Contains("including its groups and stamps", prompt);
                    Assert.Contains("a copy is kept as a backup", prompt);
                    Assert.DoesNotContain("Entries to remove:", prompt);
                    Assert.Equal("Reset tagging queue", confirm.Content);
                }
            }
            finally
            {
                page.End();
                window.Close();
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkDoneRequiresExplicitChecklistBypassForSingleOrMixedGroupSelection(bool multiple) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory temp = new();
            await using DesktopSessionHost host = await StartAsync(temp.Path);
            TagQueueItem first = Item(1), second = Item(2);
            await host.EnqueueTagQueueAsync([first, second]);
            TagQueueGroup group = Assert.Single((await host.CreateTagQueueGroupAsync("Review", [first.Key])).Groups);
            await host.SetTagQueueChecklistAsync(group.Id, ["portrait"]);
            TaggingPage page = new(host);
            Window owner = new() { Content = page, Width = 760, Height = 640 };
            try
            {
                owner.Show();
                owner.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync();
                ListBox list = page.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "TaggingList");
                list.Selection.Select(0);
                if (multiple) list.Selection.Select(1);
                Assert.Equal(multiple ? 2 : 1, page.SelectedCount);

                Task cancelled = page.ExecuteRowCommandAsync(TaggingCommands.MarkDone);
                await BooruTestSupport.WaitAsync(() => Prompt()?.IsVisible == true, "the checklist prompt");
                Prompt()!.Close(false);
                await cancelled;
                Assert.All(host.GetTagQueue()!.Items, item => Assert.Equal(TagQueueState.Open, item.State));
                Assert.Equal(multiple ? 2 : 1, page.SelectedCount);

                Task accepted = page.ExecuteRowCommandAsync(TaggingCommands.MarkDone);
                await BooruTestSupport.WaitAsync(() => Prompt()?.IsVisible == true, "the checklist prompt");
                Prompt()!.GetVisualDescendants().OfType<Button>()
                    .Single(button => AutomationProperties.GetAutomationId(button) == "tagging.checklist.batch.accept")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await accepted;
                Assert.Equal(multiple ? 2 : 1, host.GetTagQueue()!.Done);
                Assert.Equal(group.Id, host.GetTagQueue()!.Items.Single(item => item.Key == first.Key).GroupId);
            }
            finally
            {
                page.End();
                owner.Close();
            }

            Window? Prompt() => owner.OwnedWindows.SingleOrDefault(window =>
                AutomationProperties.GetAutomationId(window) == "tagging.checklist.batch");
        }
    });

    [Fact]
    public void DeletingAGroupConfirmsStampLossAndOnlyUngroupsItsOwnEntries() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory temp = new();
            await using DesktopSessionHost host = await StartAsync(temp.Path);
            TagQueueItem first = Item(1), second = Item(2);
            await host.EnqueueTagQueueAsync([first, second]);
            TagQueueGroup target = Assert.Single((await host.CreateTagQueueGroupAsync("Review", [first.Key])).Groups);
            TagQueueGroup kept = (await host.CreateTagQueueGroupAsync("Keep", [second.Key])).Groups.Single(group => group.Id != target.Id);
            await host.SetTagQueueGroupStampAsync(target.Id, ["reviewed"]);
            await host.SetTagQueueGroupStampAsync(kept.Id, ["saved"]);

            TaggingPage page = new(host);
            Window window = new() { Content = page, Width = 760, Height = 640 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync();
                ComboBox groups = Find<ComboBox>(page, "tagging.group");
                groups.SelectedItem = page.GroupChoices.Single(choice => choice.Id == target.Id);
                page.GroupManageMenuModel()!.Entries.Single(entry => entry.Id == "tagging.group.delete").Invoke!();
                Window? Prompt() => window.OwnedWindows.SingleOrDefault(owned =>
                    AutomationProperties.GetAutomationId(owned) == "tagging.group.delete");
                await BooruTestSupport.WaitAsync(() => Prompt()?.IsVisible == true, "the group deletion prompt");
                Window dialog = Prompt()!;
                string? question = Find<TextBlock>(dialog, "tagging.group.delete.message").Text;
                Assert.Contains("Its entries stay in the queue without a group.", question);
                Assert.Contains("This also deletes the group's stamp.", question);
                Assert.Equal(new[] { "reviewed" }, host.GetTagQueue()!.Group(target.Id)!.Stamp);
                Find<Button>(dialog, "tagging.group.delete.accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => page.Queue.Groups.Count == 1, "the selected group is deleted");

                TagQueueSnapshot saved = (await host.LoadTagQueueAsync());
                Assert.Equal(kept.Id, Assert.Single(saved.Groups).Id);
                Assert.Equal(new[] { "saved" }, saved.Groups[0].Stamp);
                Assert.Null(saved.Items.Single(item => item.Key == first.Key).GroupId);
                Assert.Equal(kept.Id, saved.Items.Single(item => item.Key == second.Key).GroupId);
            }
            finally
            {
                page.End();
                window.Close();
            }
        }

        static T Find<T>(Control root, string id) where T : Control => root.GetVisualDescendants().OfType<T>()
            .Single(control => AutomationProperties.GetAutomationId(control) == id);
    });

    [Fact]
    public void ConfirmingAClearAfterTheFileBecomesUnreadableRequiresASeparateReset() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using DockLayoutCycleProbe cycles = new();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory temp = new();
            await using DesktopSessionHost host = await StartAsync(temp.Path);
            TagQueueItem item = Item(1);
            await host.EnqueueTagQueueAsync([item]);
            TagQueueGroup group = Assert.Single((await host.CreateTagQueueGroupAsync("Review", [item.Key])).Groups);
            await host.SetTagQueueGroupStampAsync(group.Id, ["reviewed"]);
            await host.SetTagQueueStampAsync(["general"]);
            TaggingPage page = new(host);
            Window window = new() { Content = page, Width = 760, Height = 640 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.False(page.ErrorPanel.IsEffectivelyVisible);
                Assert.Equal(new[] { "reviewed" }, Assert.Single(page.Queue.Groups).Stamp);
                Assert.Equal(new[] { "general" }, page.Queue.Stamp);
                Button clear = page.Actions.Children.OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "tagging.clear");
                Assert.True(clear.Command!.CanExecute(null));
                clear.Command.Execute(null);
                ContextGestures.Settle(window);
                Button confirm = Find<Button>("tagging.clear-confirm-action");
                Button cancel = Find<Button>("tagging.clear-cancel");
                Assert.True(cancel.IsFocused);
                Assert.Equal("Clear tagging queue", confirm.Content);

                string path = Path.Combine(temp.Path, TagQueueStore.FileName);
                byte[] damaged = [.. (await File.ReadAllBytesAsync(path)), (byte)'{'];
                await File.WriteAllBytesAsync(path, damaged);
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => page.ClearQuestionOpen && Equals(confirm.Content, "Reset tagging queue"),
                    "a separate queue reset confirmation");

                ContextGestures.Settle(window);
                Assert.True(page.ErrorPanel.IsEffectivelyVisible);
                Assert.True(cancel.IsFocused);
                Assert.Contains("including its groups and stamps", Find<TextBlock>("tagging.clear-question").Text);
                Assert.Equal(damaged, await File.ReadAllBytesAsync(path));
                Assert.Empty(Directory.GetFiles(temp.Path, TagQueueStore.FileName + ".corrupt-*"));

                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !page.IsBusy && host.TagQueueError == null, "the explicitly confirmed queue reset");
                ContextGestures.Settle(window);
                Assert.False(page.ErrorPanel.IsEffectivelyVisible);
                Assert.False(page.ClearQuestionOpen);
                cycles.AssertNoCycles("Tagging confirmation and error changes at 760×640");
                TagQueueSnapshot reset = await host.LoadTagQueueAsync();
                Assert.Empty(reset.Items);
                Assert.Empty(reset.Groups);
                Assert.Empty(reset.Stamp);
                string preserved = Assert.Single(Directory.GetFiles(temp.Path, TagQueueStore.FileName + ".corrupt-*"));
                Assert.Equal(damaged, await File.ReadAllBytesAsync(preserved));

                T Find<T>(string id) where T : Control => page.GetVisualDescendants().OfType<T>()
                    .Single(control => AutomationProperties.GetAutomationId(control) == id);
            }
            finally
            {
                page.End();
                window.Close();
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmingAResetAfterRecoveryPreservesTheQueue(bool retryBeforeConfirming) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory temp = new();
            await using DesktopSessionHost host = await StartAsync(temp.Path);
            await host.EnqueueTagQueueAsync([Item(1), Item(2)]);
            TagQueueItem[] entries = (await host.LoadTagQueueAsync()).Items.ToArray();
            string path = Path.Combine(temp.Path, TagQueueStore.FileName);
            byte[] restored = await File.ReadAllBytesAsync(path);
            await File.WriteAllTextAsync(path, "{ not json");

            TaggingPage page = new(host);
            Window window = new() { Content = page, Width = 760, Height = 640 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync();
                Dispatcher.UIThread.RunJobs();
                Button clear = page.Actions.Children.OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "tagging.clear");
                Button confirm = FindByAutomationId<Button>(page, "tagging.clear-confirm-action");
                Assert.True(clear.Command!.CanExecute(null));
                clear.Command.Execute(null);
                Assert.True(page.ClearQuestionOpen);
                Assert.Equal("Reset tagging queue", confirm.Content);

                await File.WriteAllBytesAsync(path, restored);
                if (retryBeforeConfirming)
                {
                    Button retry = FindByAutomationId<Button>(page, "tagging.retry");
                    retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await BooruTestSupport.WaitAsync(() => !page.IsBusy && page.Rows.Count == entries.Length, "the restored queue after retry");
                    Assert.True(page.ClearQuestionOpen);
                }

                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !page.IsBusy && host.TagQueueError == null, "the reset confirmation to finish");
                Assert.False(page.ClearQuestionOpen);
                Assert.Equal(entries, page.Queue.Items.ToArray());
                Assert.Equal(entries.Select(item => item.Key), page.Rows.Select(row => row.Key));
                Assert.Equal(entries, (await host.LoadTagQueueAsync()).Items.ToArray());
                Assert.Equal(restored, await File.ReadAllBytesAsync(path));

                Assert.True(clear.Command.CanExecute(null));
                clear.Command.Execute(null);
                Assert.True(page.ClearQuestionOpen);
                Assert.Equal("Clear tagging queue", confirm.Content);
                Assert.Contains("Entries to remove: 2.", FindByAutomationId<TextBlock>(page, "tagging.clear-question").Text);
            }
            finally
            {
                page.End();
                window.Close();
            }
        }
    });

    [Theory]
    [InlineData("en", 1.0, "Cancel", "Clear tagging queue", true)]
    [InlineData("de", 1.5, "Abbrechen", "Tagging-Warteschlange leeren", true)]
    [InlineData("en", 1.0, "Cancel", "Clear tagging queue", false)]
    public void ClearConfirmationStartsOnCancelAndOnlyClearsTheQueue(string language, double scale, string safeLabel, string clearLabel, bool overflow) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            Texts.SetLanguage(language);
            BooruComponentDispatcher.Wait(ExerciseAsync());

            async Task ExerciseAsync()
            {
                await using DesktopSessionHost host = await StartAsync(temp.Path);
                TagQueueItem item = Item(1) with { Directory = temp.Path };
                string media = Path.Combine(temp.Path, "file-1.png");
                File.WriteAllText(media, "keep the media");
                await host.EnqueueTagQueueAsync([item]);
                TaggingPage page = new(host);
                Window window = new() { Content = page, Width = overflow ? 760 : 1920, Height = 640 };
                ToolbarLayoutSet originalLayouts = ToolbarCustomization.Current;
                try
                {
                    // Exercise the overflow route even when the responsive header has room for Clear.
                    ToolbarLayout layout = overflow ? ToolbarLayout.Default with
                    {
                        Items = [new("tagging.toolbar.clear", ToolbarPlacement.Menu, false)]
                    } : ToolbarLayout.Default;
                    ToolbarCustomization.Load(originalLayouts.With("TaggingActions", layout).Format());
                    window.Show();
                    window.PlatformImpl!.Activated?.Invoke();
                    window.SetRenderScaling(scale);
                    await page.ActivateAsync();
                    Dispatcher.UIThread.RunJobs();
                    long revision = host.GetTagQueue()!.Revision;
                    Button cancel = FindByAutomationId<Button>(page, "tagging.clear-cancel");
                    Button clear = FindByAutomationId<Button>(page, "tagging.clear-confirm-action");
                    Button more = FindByAutomationId<Button>(page, "tagging.actions.more");
                    ComboBox filter = FindByAutomationId<ComboBox>(page, "tagging.filter");
                    ListBox list = FindByAutomationId<ListBox>(page, "tagging.list");
                    Control feedback = page.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "TaggingFeedback");
                    Border confirmation = page.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "TaggingClearConfirm");
                    foreach ((Key key, PhysicalKey physical) in new[] { (Key.Escape, PhysicalKey.Escape), (Key.Enter, PhysicalKey.Enter) })
                    {
                        await AskAsync();
                        Press(key, physical);
                        Assert.False(page.ClearQuestionOpen);
                        Assert.True(overflow ? list.IsKeyboardFocusWithin : page.ClearButton.IsFocused);
                        Assert.Equal(revision, host.GetTagQueue()!.Revision);
                    }
                    await AskAsync();
                    Press(Key.Tab, PhysicalKey.Tab);
                    Assert.True(clear.IsFocused);
                    Press(Key.Enter, PhysicalKey.Enter);
                    string cleared = Texts.T("tagging.page.cleared");
                    await BooruTestSupport.WaitAsync(() => page.StatusText.Text == cleared, "the clear result is reported");
                    window.UpdateLayout();
                    Assert.Empty(page.Queue.Items);
                    Assert.Empty(page.Rows);
                    Assert.Empty(host.GetTagQueue()!.Items);
                    Assert.Equal(TaggingEmptyKind.QueueEmpty, page.EmptyKind);
                    Assert.False(confirmation.IsEffectivelyVisible);
                    Assert.True(feedback.IsEffectivelyVisible);
                    Assert.Contains(page.StatusText, feedback.GetVisualDescendants());
                    Assert.True(page.StatusText.IsEffectivelyVisible && page.StatusText.Bounds.Height > 0);
                    Assert.Equal("keep the media", File.ReadAllText(media));
                    Assert.True(filter.IsFocused);

                    async Task AskAsync()
                    {
                        Assert.Equal(overflow, more.IsEffectivelyVisible);
                        if (overflow)
                        {
                            page.ShowSelectionMenu();
                            ContextMenu menu = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
                            MenuItem action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tagging.clear"));
                            Assert.True(action.IsEffectivelyEnabled && action.Command!.CanExecute(null));
                            ContextGestures.Click(action);
                        }
                        else
                        {
                            Assert.True(page.ClearButton.IsEffectivelyVisible && page.ClearButton.IsEffectivelyEnabled);
                            ((IInvokeProvider)new ButtonAutomationPeer(page.ClearButton)).Invoke();
                        }
                        window.UpdateLayout();
                        Assert.Null(page.OpenSelectionMenu);
                        Assert.True(page.ClearQuestionOpen);
                        Assert.True(confirmation.IsEffectivelyVisible);
                        Assert.False(feedback.IsEffectivelyVisible);
                        Point headerEnd = page.Header.TranslatePoint(new Point(0, page.Header.Bounds.Height), confirmation)!.Value;
                        Assert.InRange(-headerEnd.Y, 7, 9); // Hidden feedback must not leave a gap before the inline response.
                        Assert.True(cancel.IsFocused);
                        Point endOfCancel = cancel.TranslatePoint(new Point(cancel.Bounds.Width, 0), clear)!.Value;
                        Assert.InRange(-endOfCancel.X, 7, 9);
                        Assert.Equal(safeLabel, cancel.Content);
                        Assert.Equal(clearLabel, clear.Content);
                    }

                    void Press(Key key, PhysicalKey physical)
                    {
                        window.KeyPress(key, RawInputModifiers.None, physical, null);
                        window.KeyRelease(key, RawInputModifiers.None, physical, null);
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                    }
                }
                finally
                {
                    page.End();
                    window.Close();
                    ToolbarCustomization.Load(originalLayouts.Format());
                }
            }
        });

    [Fact]
    public async Task AQueueReadErrorKeepsTheLastSnapshotNamesItsSourceAndCanBeReloaded()
    {
        using TempDirectory temp = new();
        await using DesktopSessionHost host = await StartAsync(temp.Path);
        await host.EnqueueTagQueueAsync(new[] { Item(1) });
        TaggingQueueController work = new(host);
        await work.LoadAsync();
        Assert.Equal(1, work.Queue.Count);

        await File.WriteAllTextAsync(Path.Combine(temp.Path, TagQueueStore.FileName), "{ not json");
        await work.LoadAsync();

        Assert.NotNull(work.LoadError);
        Assert.Equal(1, work.Queue.Count); // A failed read must not become a plausible empty queue.
        Assert.Contains("tag-queue.json", work.ErrorSource, StringComparison.Ordinal);
        Assert.Contains("Tagging queue", work.ErrorSource, StringComparison.Ordinal);
        Assert.True(work.CanReload);

        File.Delete(Path.Combine(temp.Path, TagQueueStore.FileName));
        await work.LoadAsync();
        Assert.Null(work.LoadError);
        Assert.Equal(0, work.Queue.Count);
    }

    [Fact]
    public async Task TwoThousandEntriesAreListedWellInsideTheBudget()
    {
        using TempDirectory temp = new();
        await using DesktopSessionHost host = await StartAsync(temp.Path);
        await host.EnqueueTagQueueAsync(Enumerable.Range(1, 2_000).Select(n => Item(n)).ToArray());
        TaggingQueueController work = new(host);
        Stopwatch watch = Stopwatch.StartNew();
        await work.LoadAsync();
        IReadOnlyList<TaggingQueueRow> rows = TaggingQueueView.Rows(work.Queue, TaggingQueueFilter.All);
        string progress = TaggingQueueView.ProgressText(work.Queue);
        watch.Stop();
        Assert.Equal(2_000, rows.Count);
        Assert.Equal("Open: 2,000 · Finished: 0 · Skipped: 0", progress);
        // §1.8: the page opens in at most 100 ms; the list is virtualized, so reading and the rows are the cost. The test machine
        // shares its cores, so it allows ten times that.
        Assert.True(watch.ElapsedMilliseconds < 1_000, "Opening took " + watch.ElapsedMilliseconds + " ms.");
    }

}
