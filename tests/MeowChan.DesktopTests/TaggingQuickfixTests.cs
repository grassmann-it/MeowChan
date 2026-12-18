using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// TQ1-TQ6 (UX review of the tagging page, 21.11.2026): nothing is selected when the page opens, the progress and start texts say what they
// count, "Without tags" is a fifth filter value behind the four that existed (the saved indexes stay), and the Type and Group columns stand
// only while the shown rows differ in them.
[Collection("Gallery viewer construction")]
public sealed class TaggingQuickfixTests : IDisposable
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly DateTimeOffset T0 = new(2026, 11, 21, 8, 0, 0, TimeSpan.Zero);

    public TaggingQuickfixTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static TagQueueItem Item(int n, TagQueueState state = TagQueueState.Open, SavedMediaKind kind = SavedMediaKind.Image) =>
        new(new ResourceId("4chan", "g", "123"), "/media/123", "asset-" + n, (n % 16).ToString("x") + new string('a', 63), 100 + n, "media-" + n,
            "original", "p" + n, null, null, null, false, null, "file-" + n + ".png", kind, state, T0.AddSeconds(n));

    private static TagQueueSnapshot Queue(int cursor, params TagQueueItem[] items) =>
        new(1, cursor, Array.Empty<string>(), items, TagQueueLoadState.Ready);

    private static void WithPage(Action<TaggingPage> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        TaggingPage page = new(host);
        page.Styles.Add(new StyleInclude(new Uri("avares://MeowChan/"))
            { Source = new Uri("avares://MeowChan/Desktop/WorkspaceStyles.axaml") });
        try { test(page); }
        finally { page.End(); host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    });

    private static void Render(TaggingPage page, TagQueueSnapshot snapshot, TaggingQueueFilter filter = TaggingQueueFilter.All)
    {
        object work = typeof(TaggingPage).GetField("_queueWork", Private)!.GetValue(page)!;
        foreach ((string name, object? value) in new (string, object?)[] { ("Queue", snapshot), ("Loaded", true), ("Loading", false), ("LoadError", null) })
            typeof(TaggingQueueController).GetProperty(name, Private)!.SetValue(work, value);
        page.Filter = filter;
        typeof(TaggingPage).GetMethod("Show", Private)!.Invoke(page, [false]);
    }

    [Fact]
    public void TheFilterKeepsItsFourSavedIndexesAndAppendsWithoutTags()
    {
        Assert.Equal(new[] { "All", "Open", "Done", "Skipped", "Untagged" }, Enum.GetNames<TaggingQueueFilter>());
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, Enum.GetValues<TaggingQueueFilter>().Select(value => (int)value));
        Assert.Equal("Without tags", TaggingQueueView.FilterText(TaggingQueueFilter.Untagged));
        Assert.Equal("Ohne Tags", WithLanguage("de", () => TaggingQueueView.FilterText(TaggingQueueFilter.Untagged)));
        // It narrows by tags, not by state: every state shows.
        foreach (TagQueueState state in Enum.GetValues<TagQueueState>())
            Assert.True(TaggingQueueView.Shows(TaggingQueueFilter.Untagged, state));
    }

    [Fact]
    public void ThePageFilterBoxHoldsFiveValuesAndRoundTripsEachOfThem() => WithPage(page =>
    {
        Assert.Equal(5, page.FilterBox.ItemCount);
        foreach (TaggingQueueFilter filter in Enum.GetValues<TaggingQueueFilter>())
        {
            page.Filter = filter;
            Assert.Equal((int)filter, page.FilterBox.SelectedIndex);
            Assert.Equal(filter, page.Filter);
        }
    });

    [Fact]
    public void AnUnknownTagCountIsNeverTakenForNoTagsSoWithoutTagsStaysEmptyUntilTheStoreIsKnown() => WithPage(page =>
    {
        Render(page, Queue(0, Item(1), Item(2), Item(3)));
        Assert.Equal(3, page.Rows.Count);
        Assert.Null(page.TagCountOf(Item(1))); // no tag source in this page: unknown, not zero
        Render(page, Queue(0, Item(1), Item(2), Item(3)), TaggingQueueFilter.Untagged);
        Assert.Empty(page.Rows);
        Assert.Equal(TaggingEmptyKind.FilterNoHits, page.EmptyKind);
    });

    // TQ5 rest: the queue entry knows (or the media index tells) its bound version, so its own media tags are counted; no key stays unknown.
    private static readonly string K1 = "att-v1:" + new string('a', 64), K2 = "att-v1:" + new string('b', 64);

    private static TagQueueItem Bound(int n, string? key = null) => Item(n) with { Position = 0, AttachmentRevisionKey = key };

    private static MediaLibraryUserData UserData(params TagQueueItem[] tagged)
    {
        Assert.True(PrivateTagName.TryCreate("cat", out PrivateTagName? name, out _));
        PrivateTagDefinition tag = new(new TagId(Guid.NewGuid()), name!);
        PrivateMediaTagAssignment[] media = tagged.Select(item => new PrivateMediaTagAssignment(tag.Id, MediaLibraryFilterEngine.TagTarget(item.ToLibraryEntry())!)).ToArray();
        return new MediaLibraryUserData(new PrivateTagStoreSnapshot(1, "tq5", new[] { tag }, tagged.Select(item => new PrivateThreadTagAssignment(tag.Id, item.Thread)).Distinct().ToArray(), media), [], []);
    }

    [Fact]
    public void AnInMemoryRevisionKeyMakesTheTagCountKnownAndWithoutTagsFindsTheUntaggedOnes() => WithPage(page =>
    {
        TagQueueItem tagged = Bound(1, K1), bare = Bound(2, K2), unknown = Bound(3);
        MediaLibraryUserData data = UserData(tagged);
        page.ReadUserData = () => data;
        Render(page, Queue(0, tagged, bare, unknown));
        Assert.Equal(1, page.TagCountOf(tagged));
        Assert.Equal(0, page.TagCountOf(bare));
        Assert.Null(page.TagCountOf(unknown)); // no key and no index: unknown, never "no tags"
        Render(page, Queue(1, tagged, bare, unknown), TaggingQueueFilter.Untagged);
        Assert.Equal(new[] { bare.Key }, page.Rows.Select(row => row.Key).ToArray());
        Assert.Equal("0/3", page.ProgressText.Text);
        Assert.Equal("Continue tagging (no. 2)", AutomationProperties.GetName(page.StartButton));
        Assert.Contains("Last shown: file-2.png · position 2 of 3", AutomationProperties.GetHelpText(page.StartButton));
    });

    [Fact]
    public void StartUsesTheMarkedUntaggedEntryAndKeepsItsMembershipAcrossRefresh() => WithPage(page =>
    {
        DesktopSessionHost host = (DesktopSessionHost)typeof(TaggingPage).GetField("_host", Private)!.GetValue(page)!;
        Task.Run(() => host.StartAsync()).GetAwaiter().GetResult();
        TagQueueItem tagged = Bound(1, K1), bare = Bound(2, K2), later = Bound(3, K1);
        TagQueueSnapshot queue = Queue(0, tagged, bare, later);
        MediaLibraryUserData data = UserData(tagged);
        page.ReadUserData = () => data;
        TaggingWalkScope? walk = null;
        page.StartTagging = scope => { walk = scope; return Task.CompletedTask; };
        Render(page, queue, TaggingQueueFilter.Untagged);
        Assert.Equal(bare.Key, Assert.Single(page.Rows, row => row.Next).Key);
        Assert.True(page.StartButton.IsEnabled);
        page.StartAsync(null).GetAwaiter().GetResult();

        data = UserData(bare, later, tagged);
        Render(page, queue, TaggingQueueFilter.Untagged);
        Assert.Empty(page.Rows);
        Assert.False(page.StartButton.IsEnabled);
        Assert.Equal(new[] { bare.Key, later.Key }, walk!.OpenEntries(Queue(2, tagged, bare, later)).Select(item => item.Key));
    });

    [Fact]
    public void AReloadCannotExpandTheSetOfOpenEntriesThePageOffered() => WithPage(page =>
    {
        DesktopSessionHost host = (DesktopSessionHost)typeof(TaggingPage).GetField("_host", Private)!.GetValue(page)!;
        Task.Run(() => host.StartAsync()).GetAwaiter().GetResult();
        TagQueueItem decided = Item(1, TagQueueState.Done), first = Item(2), stillOpen = Item(3), newlyQueued = Item(4);
        TaggingWalkScope? captured = null;
        page.StartTagging = walk => { captured = walk; return Task.CompletedTask; };
        Render(page, Queue(0, decided, first, stillOpen));
        Assert.True(page.StartButton.IsEnabled);
        page.StartAsync(null).GetAwaiter().GetResult();

        TaggingWalkScope scope = Assert.IsType<TaggingWalkScope>(captured);
        Assert.Equal(first.Key, scope.Start);
        TagQueueSnapshot reloaded = Queue(0, decided with { State = TagQueueState.Open },
            first with { State = TagQueueState.Done }, stillOpen, newlyQueued);
        Assert.Equal(stillOpen.Key, Assert.Single(scope.OpenEntries(reloaded)).Key);
        Assert.Empty((scope with { RequireStart = true }).OpenEntries(reloaded));
    });

    [Fact]
    public void OnlyAnExactMediaIndexMatchResolvesTheTagCountOfAVersionTwoEntry() => WithPage(page =>
    {
        TagQueueItem tagged = Bound(1), bare = Bound(2), absent = Bound(3), ambiguous = Bound(4);
        MediaLibraryEntry Indexed(TagQueueItem item, string key) => item.ToLibraryEntry() with { AttachmentRevisionKey = key };
        MediaLibraryUserData data = UserData(tagged with { AttachmentRevisionKey = K1 });
        page.ReadUserData = () => data;
        IReadOnlyList<MediaLibraryEntry>? index = null;
        page.ReadIndexEntries = () => index;
        Render(page, Queue(0, tagged, bare, absent, ambiguous), TaggingQueueFilter.Untagged);
        Assert.Null(page.TagCountOf(tagged));
        Assert.Empty(page.Rows); // the index is not there yet: nothing is called untagged
        index = new[] { Indexed(tagged, K1), Indexed(bare, K2), Indexed(ambiguous, K1), Indexed(ambiguous, K2) };
        Render(page, Queue(0, tagged, bare, absent, ambiguous), TaggingQueueFilter.Untagged);
        Assert.Equal(1, page.TagCountOf(tagged));
        Assert.Equal(0, page.TagCountOf(bare));
        Assert.Null(page.TagCountOf(ambiguous));
        Assert.Null(page.TagCountOf(absent)); // not in the index: still unknown
        Assert.Equal(new[] { bare.Key }, page.Rows.Select(row => row.Key).ToArray());
    });

    [Fact]
    public void AnEmptyWithoutTagsFilterSaysSoInsteadOfTheGenericStateText() => WithPage(page =>
    {
        page.ReadUserData = () => UserData(Bound(1, K1));
        Render(page, Queue(0, Bound(1, K1)), TaggingQueueFilter.Untagged);
        Assert.Equal(TaggingEmptyKind.FilterNoHits, page.EmptyKind);
        Assert.Empty(page.Rows);
        Assert.Equal("0/1", page.ProgressText.Text);
        Assert.Equal("No entry without tags.", page.EmptyText.Text);
        Assert.Equal("Kein Eintrag ohne Tags.", WithLanguage("de", () => Texts.T("tagging.page.filterEmpty.untagged")));
        Render(page, Queue(0, Item(1, TagQueueState.Open)), TaggingQueueFilter.Done);
        Assert.Equal("No entry has this state.", page.EmptyText.Text);
    });

    [Fact]
    public void OpeningThePageSelectsNothingAndKeepsTheSelectionBarAway() => WithPage(page =>
    {
        Render(page, Queue(0, Item(1), Item(2), Item(3)));
        page.FocusOnOpen();
        Assert.Equal(0, page.SelectedCount);
        Assert.False(page.SelectionBar.IsVisible);
        // A real selection raises the bar again.
        page.List.SelectedIndex = 1;
        Assert.Equal(1, page.SelectedCount);
        Assert.True(page.SelectionBar.IsVisible);
        page.ClearSelection();
        Assert.False(page.SelectionBar.IsVisible);
    });

    [Fact]
    public void ProgressAndStartSayWhatTheyCountAndTheLongSentenceIsTheTooltip() => WithPage(page =>
    {
        TagQueueSnapshot queue = Queue(2, Item(1, TagQueueState.Done), Item(2, TagQueueState.Skipped), Item(3), Item(4), Item(5));
        Assert.Equal("2 of 5 reviewed", TaggingQueueView.ProgressCount(queue, null, false));
        Assert.Equal("Continue tagging (no. 3)", TaggingQueueView.StartLabel(queue));
        Render(page, queue);
        Assert.Equal("2/5", page.ProgressText.Text);
        Assert.Equal("Progress of the tagging queue · 2 of 5 reviewed", AutomationProperties.GetName(page.ProgressText));
        Assert.Equal("Open: 3 · Finished: 1 · Skipped: 1", ToolTip.GetTip(page.ProgressText));
        Assert.Equal("2 von 5 bearbeitet", WithLanguage("de", () => TaggingQueueView.ProgressCount(queue, null, false)));
        Assert.Equal("Weiter taggen (Nr. 3)", WithLanguage("de", () => TaggingQueueView.StartLabel(queue)));
    });

    [Fact]
    public void ProgressUsesTheSelectedGroupTotalEvenWhenOnlyOpenRowsAreShown() => WithPage(page =>
    {
        TagQueueGroup empty = new("empty", "Empty", []);
        TagQueueGroup single = new("single", "Single", []);
        TagQueueGroup review = new("review", "Review", []);
        TagQueueItem[] items =
        [
            .. Enumerable.Range(1, 5).Select(n => Item(n) with { GroupId = review.Id }),
            Item(6, TagQueueState.Skipped) with { GroupId = single.Id },
            Item(7, TagQueueState.Done)
        ];
        Render(page, Snapshot(1, items), TaggingQueueFilter.Open);
        SelectGroup(empty.Id);
        Assert.Equal("0/0", page.ProgressText.Text);
        SelectGroup(single.Id);
        Assert.Equal("1/1", page.ProgressText.Text);
        SelectGroup(review.Id);
        Assert.Equal("0/5", page.ProgressText.Text);

        TagQueueItem[] reviewed =
            [items[0] with { State = TagQueueState.Done }, items[1] with { State = TagQueueState.Skipped }, .. items[2..]];
        Render(page, Snapshot(2, reviewed), TaggingQueueFilter.Open);
        Assert.Equal(review.Id, page.SelectedGroupId);
        Assert.Equal(3, page.Rows.Count);
        Assert.Equal("2/5", page.ProgressText.Text);
        Assert.Equal("Open: 3 · Finished: 1 · Skipped: 1", ToolTip.GetTip(page.ProgressText));

        page.GroupBox.SelectedIndex = 0;
        Assert.Equal("4/7", page.ProgressText.Text);

        TagQueueSnapshot Snapshot(long revision, TagQueueItem[] entries) =>
            new(revision, 0, [], entries, TagQueueLoadState.Ready, [empty, single, review]);

        void SelectGroup(string id) =>
            page.GroupBox.SelectedItem = page.GroupBox.Items.OfType<TaggingGroupChoice>().Single(choice => choice.Id == id);
    });

    [Fact]
    public void GroupChoicesStayBoundThroughStatusAndScopeChangesAndRebindOnRenameOrTranslation() => WithPage(page =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var window = new Window { Content = page, Width = 1000, Height = 750 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            var group = new TagQueueGroup("review", "Review", 0, []);
            var other = new TagQueueGroup("other", "Other", 1, []);
            TagQueueItem first = Item(1) with { GroupId = group.Id };
            TagQueueItem second = Item(2) with { GroupId = group.Id };
            TagQueueItem ungrouped = Item(3);
            var queue = new TagQueueSnapshot(1, 0, [], [first, second, ungrouped], TagQueueLoadState.Ready, [group, other]);
            Render(page, queue);
            ComboBox box = page.GroupBox;
            box.SelectedItem = box.Items.OfType<TaggingGroupChoice>().Single(choice => choice.Id == group.Id);
            object? selection = box.SelectedItem;
            window.UpdateLayout();
            Assert.True(box.Focus());
            int rebinds = 0;
            box.PropertyChanged += (_, change) =>
            {
                if (change.Property == ItemsControl.ItemsSourceProperty) rebinds++;
            };

            queue = new(2, 0, [], [first with { State = TagQueueState.Done }, second, ungrouped], TagQueueLoadState.Ready, [group, other]);
            page.Scope = item => item.Key != first.Key;
            Render(page, queue);
            Assert.Equal(0, rebinds);
            Assert.Same(selection, box.SelectedItem);
            Assert.True(box.IsFocused);
            Assert.Equal(second.Key, Assert.Single(page.Rows).Key);

            queue = new(3, 0, [], queue.Items, TagQueueLoadState.Ready, [group with { Name = "Renamed", Order = 2 }, other]);
            Render(page, queue);
            Assert.Equal(1, rebinds);
            Assert.Equal(["Other", "Renamed"], box.Items.OfType<TaggingGroupChoice>().Skip(2).Select(choice => choice.Label));
            Assert.Equal("Renamed", Assert.IsType<TaggingGroupChoice>(box.SelectedItem).Label);
            Assert.Equal("Renamed", AutomationProperties.GetHelpText(box));

            box.SelectedItem = box.Items.OfType<TaggingGroupChoice>().Single(choice => choice.Ungrouped);
            object? ungroupedSelection = box.SelectedItem;
            Render(page, queue);
            Assert.Same(ungroupedSelection, box.SelectedItem);
            Assert.Equal(ungrouped.Key, Assert.Single(page.Rows).Key);
            Texts.SetLanguage("de");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, rebinds);
            Assert.True(page.UngroupedGroupSelected);
            Assert.Null(page.SelectedGroupId);
            Assert.Equal(Texts.T("tagging.page.group.ungrouped"), Assert.IsType<TaggingGroupChoice>(box.SelectedItem).Label);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("en", "1,234 of 5,678 reviewed")]
    [InlineData("de", "1.234 von 5.678 bearbeitet")]
    public void ProgressFormatsBothCountsInTheSelectedLanguage(string language, string expected)
    {
        TagQueueSnapshot queue = Queue(0, Enumerable.Range(1, 5678)
            .Select(n => Item(n, n <= 1234 ? TagQueueState.Done : TagQueueState.Open)).ToArray());
        Assert.Equal(expected, WithLanguage(language, () => TaggingQueueView.ProgressCount(queue, null, false)));
    }

    [Fact]
    public void TheStartButtonCarriesTheResumeContextAndTheBrowseHintLivesInHelp() => WithPage(page =>
    {
        Render(page, Queue(0, Item(1), Item(2)));
        Assert.Equal("Start tagging", AutomationProperties.GetName(page.StartButton));
        Render(page, Queue(37, Enumerable.Range(1, 201).Select(n => Item(n)).ToArray()));
        Assert.Equal("Continue tagging (no. 38)", AutomationProperties.GetName(page.StartButton));
        Assert.Equal("0/201", page.ProgressText.Text);
        const string context = "Last shown: file-38.png · position 38 of 201";
        Assert.Contains(context, AutomationProperties.GetHelpText(page.StartButton));
        Assert.Contains(context, Assert.IsType<string>(ToolTip.GetTip(page.StartButton)));
        const string command = "tags.queue.done-next";
        Assert.Contains(Texts.T("tagging.strip.browseHint", CommandCatalog.ShortcutDisplay(command) ?? CommandCatalog.Label(command)),
            page.HelpButton.Resolve()!.Paragraphs);
    });

    [Fact]
    public void LanguageSwitchRefreshesTheProgressCountAndClearsOldFeedback() => WithPage(page =>
    {
        Render(page, Queue(0, Item(1), Item(2)));
        typeof(TaggingPage).GetMethod("ShowStatus", Private)!.Invoke(page, ["Marked as finished: 1."]);
        Assert.True(page.StatusText.IsVisible);
        Assert.Equal("0/2", page.ProgressText.Text);
        Texts.SetLanguage("de");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(page.StatusText.IsVisible);
        Assert.Equal("0/2", page.ProgressText.Text);
        Assert.Equal(Texts.T("tagging.page.progressName") + " · 0 von 2 bearbeitet", AutomationProperties.GetName(page.ProgressText));
        Assert.Equal("Alle Gruppen", ((TaggingGroupChoice)page.GroupBox.SelectedItem!).Label);
    });

    [Fact]
    public void TypeAndGroupColumnsStandOnlyWhileTheShownRowsDiffer() => WithPage(page =>
    {
        Render(page, Queue(0, Item(1), Item(2)));
        Assert.False(HeaderVisible(page, 2)); // type
        Assert.False(HeaderVisible(page, 5)); // group
        Assert.True(HeaderVisible(page, 3)); // file stays
        Render(page, Queue(0, Item(1), Item(2, kind: SavedMediaKind.Video)));
        Assert.True(HeaderVisible(page, 2));
        Assert.False(HeaderVisible(page, 5));
        TagQueueGroup group = new("g1", "Concert", 0, Array.Empty<string>());
        Render(page, new TagQueueSnapshot(1, 0, Array.Empty<string>(), new[] { Item(1) with { GroupId = "g1" }, Item(2) }, TagQueueLoadState.Ready, new[] { group }));
        Assert.True(HeaderVisible(page, 5));
    });

    private static bool HeaderVisible(TaggingPage page, int column) =>
        page.ColumnHeader.Children.OfType<Control>().Single(child => Grid.GetColumn(child) == column).IsVisible;

    private static T WithLanguage<T>(string code, Func<T> read)
    {
        Texts.SetLanguage(code);
        try { return read(); }
        finally { Texts.SetLanguage("en"); }
    }
}
