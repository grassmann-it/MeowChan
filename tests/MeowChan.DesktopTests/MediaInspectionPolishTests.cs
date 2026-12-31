using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaInspectionPolishTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public MediaInspectionPolishTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void LegacyTrashPlacesManagingActionsLeftUsesWorkspaceEmptyStateShowsNameTooltipAndFocusesEntries() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Window owner = OpenOwner();
            try
            {
                using (var emptyDialog = new LegacyTrashWindow(ReadOnly(() => [])) { Classes = { MotionPolicy.OffClass } })
                {
                    Task shown = emptyDialog.ShowDialog(owner);
                    TextBlock emptySentence = Find<TextBlock>(emptyDialog, "LegacyTrashEmpty");
                    WorkspaceEmptyState emptyState = Find<WorkspaceEmptyState>(emptyDialog, "LegacyTrashEmptyState");
                    await BooruTestSupport.WaitAsync(() => emptySentence.IsVisible && emptyState.IsVisible, "empty recycle bin state");
                    Assert.Same(emptySentence, emptyState.Sentence);
                    Assert.Equal(Texts.T("legacyTrash.empty"), emptySentence.Text);

                    WrapPanel leading = Find<WrapPanel>(emptyDialog, DialogFooter.LeadingName);
                    WrapPanel actions = Find<WrapPanel>(emptyDialog, DialogFooter.ActionsName);
                    Button refresh = Find<Button>(emptyDialog, "LegacyTrashRefresh");
                    Button emptyBin = Find<Button>(emptyDialog, "LegacyTrashPurge");
                    Button close = Find<Button>(emptyDialog, "LegacyTrashClose");
                    Assert.Contains(refresh, leading.Children);
                    Assert.Contains(emptyBin, leading.Children);
                    Assert.Contains(close, actions.Children);
                    Assert.DoesNotContain(emptyBin, actions.Children);

                    Click(close);
                    await shown;
                }

                const string longName = "very-long-archived-original-filename-for-recycle-bin-tooltip-check.png";
                LegacyTrashEntry parked = TrashEntry(longName, LegacyTrashPhase.Parked);
                using (var populatedDialog = new LegacyTrashWindow(ReadOnly(() => [parked])) { Width = 560, Classes = { MotionPolicy.OffClass } })
                {
                    Task shown = populatedDialog.ShowDialog(owner);
                    ListBox entries = Find<ListBox>(populatedDialog, "LegacyTrashEntries");
                    Button close = Find<Button>(populatedDialog, "LegacyTrashClose");
                    await BooruTestSupport.WaitAsync(() => entries.ItemCount == 1 && close.IsEffectivelyEnabled, "loaded recycle bin entry");
                    Assert.False(Find<WorkspaceEmptyState>(populatedDialog, "LegacyTrashEmptyState").IsVisible);
                    Assert.False(Find<TextBlock>(populatedDialog, "LegacyTrashEmpty").IsVisible);
                    Assert.True(entries.IsFocused || entries.IsKeyboardFocusWithin);
                    Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(entries));

                    await BooruTestSupport.WaitAsync(() =>
                    {
                        populatedDialog.UpdateLayout();
                        return entries.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == longName);
                    }, "realized recycle bin filename");
                    TextBlock nameBlock = Assert.Single(entries.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == longName);
                    Assert.Equal(TextWrapping.Wrap, nameBlock.TextWrapping);
                    Assert.Equal(TextTrimming.None, nameBlock.TextTrimming);
                    int visibleEnd = 0;
                    foreach (var line in nameBlock.TextLayout.TextLines)
                    {
                        Assert.False(line.HasCollapsed);
                        Assert.Equal(visibleEnd, line.FirstTextSourceIndex);
                        // The terminal line may include the formatter's end-of-paragraph marker.
                        visibleEnd = Math.Min(longName.Length, line.FirstTextSourceIndex + line.Length);
                        Assert.True(line.WidthIncludingTrailingWhitespace <= nameBlock.Bounds.Width);
                    }
                    Assert.Equal(longName.Length, visibleEnd);

                    Click(close);
                    await shown;
                }
            }
            finally { owner.Close(); }
        });

    [Fact]
    public void MediaOccurrencesHidesNonThreadActionsExplainsUnassignedUsesSelectableTextAndFocusesFirstAction() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string sha = new('b', 64);
            MediaLibraryEntry folder = new(new ResourceId("folder", "media", "f1"), "Local Folder", 1, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-folder", sha, 1024, "folder-1", "original",
                "folder-image.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false)
            {
                FolderItemId = "0123456789abcdef0123456789abcdef"
            };
            MediaLibraryEntry booru = new(BooruMediaIdentity.Thread(new BooruPostKey("danbooru", "default", "42")), "Post #42", 1,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-booru", sha, 1024,
                "booru-1", "original", "42.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false)
            {
                BooruPostId = "42"
            };
            MediaLibraryEntry unassigned = new(new ResourceId("4chan", "g", "100"), "Loose Thread", 1, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-loose", sha, 1024, "media-loose", "original",
                "loose.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false);
            MediaLibraryEntry assigned = new(new ResourceId("4chan", "g", "200"), "Assigned Thread", 1, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, "201", 1, DateTimeOffset.UnixEpoch, 0, null, null, "asset-assigned", sha, 1024, "media-assigned",
                "original", "assigned.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: false, Historical: false);

            MediaLibraryTile tile = new(assigned, [folder, booru, unassigned, assigned]);
            MediaOccurrencesWindow window = new(tile, _ => string.Empty, entry => entry.PostId != null, _ => { })
            {
                Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                StackPanel[] rows = window.GetVisualDescendants().OfType<StackPanel>()
                    .Where(panel => panel.Name == "MediaOccurrence").ToArray();
                Assert.Equal(4, rows.Length);

                foreach (StackPanel row in rows)
                {
                    SelectableTextBlock where = Assert.IsType<SelectableTextBlock>(
                        Assert.Single(row.Children.OfType<TextBlock>(), text => text.Name == "MediaOccurrenceWhere"));
                    SelectableTextBlock file = Assert.IsType<SelectableTextBlock>(
                        Assert.Single(row.Children.OfType<TextBlock>(), text => text.Name == "MediaOccurrenceFile"));
                    Assert.True(where.Focusable);
                    Assert.False(where.IsTabStop);
                    Assert.True(file.Focusable);
                    Assert.False(file.IsTabStop);
                }

                Button folderShow = RowShow(rows[0]);
                Button booruShow = RowShow(rows[1]);
                Button unassignedShow = RowShow(rows[2]);
                Button assignedShow = RowShow(rows[3]);

                Assert.False(folderShow.IsVisible);
                Assert.False(folderShow.IsEnabled);
                Assert.False(booruShow.IsVisible);
                Assert.False(booruShow.IsEnabled);

                Assert.True(unassignedShow.IsVisible);
                Assert.False(unassignedShow.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(unassignedShow));
                Assert.Equal(Texts.T("media.tile.unassigned"), ToolTip.GetTip(unassignedShow));

                Assert.True(assignedShow.IsVisible);
                Assert.True(assignedShow.IsEnabled);
                Assert.Null(ToolTip.GetTip(assignedShow));
                Assert.Same(assignedShow, window.FocusManager?.GetFocusedElement());

                Texts.SetLanguage("de");
                BooruComponentDispatcher.WaitUntil(() => Equals(ToolTip.GetTip(unassignedShow), Texts.T("media.tile.unassigned")),
                    "unassigned tooltip to relocalize");
                Assert.Equal(Texts.T("media.tile.unassigned"), ToolTip.GetTip(unassignedShow));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void MediaOccurrencesOffersKeyboardReachableCopyPerRowAndPreservesBooruTabOrder() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string sha = new('d', 64);
            MediaLibraryEntry chan = new(new ResourceId("4chan", "g", "200"), "Assigned Thread", 1, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, "201", 1, DateTimeOffset.UnixEpoch, 0, null, null, "asset-chan", sha, 1024, "media-chan",
                "original", "assigned.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: false, Historical: false);
            MediaLibraryEntry folder = new(new ResourceId("folder", "media", "f1"), "Local Folder", 1, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-folder", sha, 1024, "folder-1", "original",
                "folder-image.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false)
            {
                FolderItemId = "0123456789abcdef0123456789abcdef"
            };
            MediaLibraryEntry booruMissing = new(BooruMediaIdentity.Thread(new BooruPostKey("danbooru", "missing", "42")), "Post #42", 1,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-missing", sha, 1024,
                "booru-missing", "original", "missing.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false)
            {
                BooruPostId = "42"
            };
            MediaLibraryEntry booruNorth = new(BooruMediaIdentity.Thread(new BooruPostKey("danbooru", "north", "42")), "Post #42", 1,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-north", sha, 1024,
                "booru-north", "original", "42.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false)
            {
                BooruPostId = "42"
            };

            MediaLibraryTile tile = new(chan, [chan, folder, booruMissing, booruNorth]);
            MediaOccurrencesWindow window = new(tile, _ => string.Empty, entry => entry.PostId != null, _ => { },
                readSourceTags: (_, _) => Task.FromResult<Dictionary<MediaLibraryEntry, IReadOnlyList<BooruPostClaimTag>>?>(
                    new Dictionary<MediaLibraryEntry, IReadOnlyList<BooruPostClaimTag>>
                    {
                        [booruNorth] = [new("north_tag", BooruPostClaimTagCategory.General)]
                    }))
            {
                Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                StackPanel[] rows = window.GetVisualDescendants().OfType<StackPanel>()
                    .Where(panel => panel.Name == "MediaOccurrence").ToArray();
                Assert.Equal(4, rows.Length);

                Button showChan = RowShow(rows[0]);
                Button copyNorthSourceTags = Assert.Single(rows[3].GetVisualDescendants().OfType<Button>(),
                    button => AutomationProperties.GetAutomationId(button) == "MediaOccurrenceCopySourceTags");
                await BooruTestSupport.WaitAsync(() => copyNorthSourceTags.IsEffectivelyVisible && copyNorthSourceTags.IsEffectivelyEnabled,
                    "Booru source tags copy action");

                Button[] copyButtons = rows.Select(RowCopy).ToArray();
                // Direct Button child contract for non-Booru rows stays intact (DialogAutomationNameTests).
                Assert.Same(showChan, Assert.Single(rows[0].Children.OfType<Button>()));
                Assert.Single(rows[1].Children.OfType<Button>());

                for (int index = 0; index < rows.Length; index++)
                {
                    TextBlock where = Assert.Single(rows[index].Children.OfType<TextBlock>(), text => text.Name == "MediaOccurrenceWhere");
                    Button copy = copyButtons[index];
                    Assert.True(copy.IsEffectivelyVisible);
                    Assert.True(copy.IsEffectivelyEnabled);
                    Assert.True(copy.Focusable);
                    Assert.True(copy.IsTabStop);
                    Assert.Equal("copy", IconButtons.KeyOf(copy));
                    Assert.Equal(Texts.T("media.occurrence.copy"), copy.Content);
                    Assert.Equal(MediaOccurrencesWindow.ShowName(Texts.T("media.occurrence.copy"), where.Text),
                        AutomationProperties.GetName(copy));
                }

                // Existing Booru Shift+Tab / Tab order between Show in thread and Copy all source tags is preserved.
                Assert.True(copyNorthSourceTags.Focus());
                PressTab(window, shift: true);
                Assert.Same(showChan, window.FocusManager?.GetFocusedElement());
                PressTab(window, shift: false);
                Assert.Same(copyNorthSourceTags, window.FocusManager?.GetFocusedElement());

                // Continuing Tab reaches every occurrence's copy button in row order and cycles back.
                PressTab(window, shift: false);
                Assert.Same(copyButtons[0], window.FocusManager?.GetFocusedElement());
                PressTab(window, shift: false);
                Assert.Same(copyButtons[1], window.FocusManager?.GetFocusedElement());

                // Activate the keyboard-focused folder copy action via Space and verify clipboard + polite status.
                TextBlock folderWhere = Assert.Single(rows[1].Children.OfType<TextBlock>(), text => text.Name == "MediaOccurrenceWhere");
                TextBlock folderFile = Assert.Single(rows[1].Children.OfType<TextBlock>(), text => text.Name == "MediaOccurrenceFile");
                string expectedFolderCopy = MediaOccurrencesWindow.OccurrenceCopyText(folderWhere.Text, folderFile.Text);
                PressSpace(window);
                TextBlock copyStatus = Find<TextBlock>(window, "MediaOccurrenceCopyStatus");
                await BooruCompositionHostTests.WaitAsync(async () => await window.Clipboard!.TryGetTextAsync() == expectedFolderCopy,
                    "folder occurrence clipboard text");
                await BooruTestSupport.WaitAsync(() => copyStatus.IsVisible && copyStatus.Text == Texts.T("media.occurrence.copied"),
                    "folder occurrence copy status");

                PressTab(window, shift: false);
                Assert.Same(copyButtons[2], window.FocusManager?.GetFocusedElement());
                TextBlock missingWhere = Assert.Single(rows[2].Children.OfType<TextBlock>(), text => text.Name == "MediaOccurrenceWhere");
                TextBlock missingFile = Assert.Single(rows[2].Children.OfType<TextBlock>(), text => text.Name == "MediaOccurrenceFile");
                string expectedMissingCopy = MediaOccurrencesWindow.OccurrenceCopyText(missingWhere.Text, missingFile.Text);
                PressSpace(window);
                await BooruCompositionHostTests.WaitAsync(async () => await window.Clipboard!.TryGetTextAsync() == expectedMissingCopy,
                    "missing Booru occurrence clipboard text");
                await BooruTestSupport.WaitAsync(() => copyStatus.IsVisible && copyStatus.Text == Texts.T("media.occurrence.copied"),
                    "missing Booru occurrence copy status");

                PressTab(window, shift: false);
                Assert.Same(copyButtons[3], window.FocusManager?.GetFocusedElement());
                PressTab(window, shift: false);
                Assert.Same(showChan, window.FocusManager?.GetFocusedElement());

                // Live language change updates copy button label, accessible name and status line.
                Texts.SetLanguage("de");
                await BooruTestSupport.WaitAsync(() => Equals(copyButtons[1].Content, Texts.T("media.occurrence.copy"))
                    && copyStatus.Text == Texts.T("media.occurrence.copied"), "occurrence copy controls to relocalize");
                Assert.Equal(MediaOccurrencesWindow.ShowName(Texts.T("media.occurrence.copy"), folderWhere.Text),
                    AutomationProperties.GetName(copyButtons[1]));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void MediaOccurrencesCopyReportsClipboardFailureAndFocusesFirstCopyWhenNoPrimaryAction() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string sha = new('e', 64);
            MediaLibraryEntry folder = new(new ResourceId("folder", "media", "f2"), "Read-Only Folder", 1, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-folder-2", sha, 1024, "folder-2", "original",
                "folder-only.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false)
            {
                FolderItemId = "fedcba9876543210fedcba9876543210"
            };
            MediaLibraryEntry unassigned = new(new ResourceId("4chan", "g", "105"), "Unassigned Thread", 1, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "asset-unassigned-2", sha, 1024, "media-unassigned-2",
                "original", "unassigned-only.png", SavedMediaKind.Image, MediaLibraryPresence.Present, Unassigned: true, Historical: false);

            MediaLibraryTile tile = new(folder, [folder, unassigned]);
            MediaOccurrencesWindow window = new(tile, _ => string.Empty, _ => false, _ => { }, getClipboard: () => null)
            {
                Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                StackPanel[] rows = window.GetVisualDescendants().OfType<StackPanel>()
                    .Where(panel => panel.Name == "MediaOccurrence").ToArray();
                Assert.Equal(2, rows.Length);
                Button firstCopy = RowCopy(rows[0]);
                Button secondCopy = RowCopy(rows[1]);

                Assert.Same(firstCopy, window.FocusManager?.GetFocusedElement());
                PressTab(window, shift: false);
                Assert.Same(secondCopy, window.FocusManager?.GetFocusedElement());

                PressSpace(window);
                TextBlock copyStatus = Find<TextBlock>(window, "MediaOccurrenceCopyStatus");
                await BooruTestSupport.WaitAsync(() => copyStatus.IsVisible && copyStatus.Text == Texts.T("ctxmenu.copyFailed"),
                    "clipboard failure feedback");
                Assert.Contains("workspace-error", copyStatus.Classes);

                Texts.SetLanguage("de");
                await BooruTestSupport.WaitAsync(() => copyStatus.Text == Texts.T("ctxmenu.copyFailed"),
                    "clipboard failure feedback to relocalize");
            }
            finally { window.Close(); }
        });

    [Fact]
    public void MediaOccurrenceCopyTextsAreTranslatedInEveryBundledPack()
    {
        string englishLabel = Texts.T("media.occurrence.copy");
        string englishCopied = Texts.T("media.occurrence.copied");
        Assert.False(string.IsNullOrWhiteSpace(englishLabel));
        Assert.False(string.IsNullOrWhiteSpace(englishCopied));

        Texts.SetLanguage("de");
        Assert.NotEqual(englishLabel, Texts.T("media.occurrence.copy"));
        Assert.NotEqual(englishCopied, Texts.T("media.occurrence.copied"));

        foreach (string code in Texts.BundledPackCodes())
        {
            Texts.SetLanguage(code);
            string label = Texts.T("media.occurrence.copy");
            string copied = Texts.T("media.occurrence.copied");
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.False(string.IsNullOrWhiteSpace(copied));
            Assert.NotEqual(englishLabel, label);
            Assert.NotEqual(englishCopied, copied);
        }
    }

    [Fact]
    public void MediaSizeOverviewUsesSelectableDetailsEllipsisTooltipAndWorkspaceMetrics() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string sha256 = new('c', 64);
            const string fileName = "very-long-media-filename-for-size-overview-ellipsis-and-tooltip-check.png";
            MediaLibraryEntry entry = new(new ResourceId("4chan", "g", "300"), "Size Overview Thread", 1,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "301", 1, DateTimeOffset.UnixEpoch, 0, null, null,
                "asset-size", sha256, 2048, "media-size", "original", fileName, SavedMediaKind.Image,
                MediaLibraryPresence.Present, Unassigned: false, Historical: false);

            MediaSizeOverviewWindow window = new() { Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.SetMatches([entry], includeMissing: false, note: null);
                await BooruTestSupport.WaitAsync(() => window.Overview?.Totals.Occurrences == 1, "size overview build");

                ScrollViewer bodyHost = Find<ScrollViewer>(window, DialogFrame.BodyName);
                Border inset = Assert.IsType<Border>(bodyHost.Content);
                Assert.Equal(Assert.IsType<Thickness>(inset.FindResource("Workspace.Inset.DialogBody")), inset.Padding);
                Assert.Equal(ScrollBarVisibility.Disabled, bodyHost.VerticalScrollBarVisibility);
                Grid body = Assert.IsType<Grid>(inset.Child);
                Assert.Equal(WorkspaceMetrics.Space8, body.RowSpacing);
                Assert.True(body.RowDefinitions[1].Height.IsStar);

                ListBox largest = Find<ListBox>(window, "MediaSizeLargest");
                Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(largest));
                Assert.Contains(body, largest.GetVisualAncestors());
                string rowText = Assert.IsType<string>(Assert.Single(largest.Items));
                Assert.Contains(fileName, rowText, StringComparison.Ordinal);

                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return largest.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == rowText);
                }, "realized largest file row");
                TextBlock rowBlock = Assert.Single(largest.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == rowText);
                Assert.Equal(TextTrimming.CharacterEllipsis, rowBlock.TextTrimming);
                Assert.Equal(rowText, ToolTip.GetTip(rowBlock));

                largest.SelectedIndex = 0;
                SelectableTextBlock details = Assert.IsType<SelectableTextBlock>(Find<Control>(window, "MediaSizeDetails"));
                Assert.True(details.Focusable);
                Assert.True(details.IsVisible);
                Assert.NotNull(details.Text);
                Assert.Contains(sha256, details.Text, StringComparison.Ordinal);
                string original = details.Text;
                Size normal = window.ClientSize;
                window.PlatformImpl!.Resize(new Size(window.MinWidth, window.MinHeight), WindowResizeReason.User);
                ContextGestures.Settle(window);
                Assert.Equal(ScrollBarVisibility.Auto, bodyHost.VerticalScrollBarVisibility);
                Assert.True(bodyHost.Extent.Height > bodyHost.Viewport.Height);
                Assert.Equal(largest.MinHeight, largest.Bounds.Height, 0.5);
                details.BringIntoView();
                ContextGestures.Settle(window);
                Point point = details.TranslatePoint(default, bodyHost)!.Value;
                Assert.InRange(point.Y, -1, bodyHost.Viewport.Height - details.Bounds.Height + 1);
                Assert.True(bodyHost.Offset.Y > 0);
                window.PlatformImpl!.Resize(normal, WindowResizeReason.User);
                ContextGestures.Settle(window);
                Assert.Equal(ScrollBarVisibility.Disabled, bodyHost.VerticalScrollBarVisibility);
                Assert.True(body.RowDefinitions[1].Height.IsStar);
                Assert.Equal(0, bodyHost.Offset.Y);
                Assert.Equal(0, largest.SelectedIndex);
                Assert.Equal(original, details.Text);
            }
            finally { window.Close(); }
        });

    private static Button RowShow(StackPanel row) =>
        Assert.Single(row.Children.OfType<Button>(), button => button.Name == "MediaOccurrenceShow");

    private static Button RowCopy(StackPanel row) =>
        Assert.Single(row.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaOccurrenceCopy");

    private static void PressTab(Window window, bool shift)
    {
        RawInputModifiers modifiers = shift ? RawInputModifiers.Shift : RawInputModifiers.None;
        window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
    }

    private static void PressSpace(Window window)
    {
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }

    private static LegacyTrashEntry TrashEntry(string name, LegacyTrashPhase phase)
    {
        string root = Path.GetFullPath("fixture-legacy-root");
        var snapshot = new LegacyTrashSnapshot(root, "root-id", new(Path.Combine(root, "existing"), "directory-id", name),
            new(new("vol-1", "file-1", "creation-1"), 15, new string('a', 64), 1));
        return new(Guid.NewGuid(), snapshot, "stage-id", "owner-revision", [], DateTimeOffset.UtcNow, phase);
    }

    private static LegacyTrashWindow.Actions ReadOnly(Func<IReadOnlyList<LegacyTrashEntry>> read) => new(
        _ => Task.FromResult(read()),
        _ => throw new Xunit.Sdk.XunitException("Unexpected recovery."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected restore."),
        (_, _, _) => throw new Xunit.Sdk.XunitException("Unexpected purge."),
        (_, _, _) => throw new Xunit.Sdk.XunitException("Unexpected return preview."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected return."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected original release preview."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected original release."),
        CanPurge: true,
        InspectConflict: (_, _) => Task.FromResult(default(LegacyTrashConflictObservation)));

    private static Window OpenOwner()
    {
        var owner = new Window { Width = 900, Height = 750, Classes = { MotionPolicy.OffClass } };
        owner.Show();
        return owner;
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static T Find<T>(Control parent, string id) where T : Control => Assert.Single(parent.GetVisualDescendants().OfType<T>(),
        control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
}
