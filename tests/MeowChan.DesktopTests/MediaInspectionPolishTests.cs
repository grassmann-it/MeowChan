using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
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
                using (var populatedDialog = new LegacyTrashWindow(ReadOnly(() => [parked])) { Classes = { MotionPolicy.OffClass } })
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
                    Assert.Equal(TextTrimming.CharacterEllipsis, nameBlock.TextTrimming);
                    Assert.Equal(longName, ToolTip.GetTip(nameBlock));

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
                StackPanel body = Assert.IsType<StackPanel>(bodyHost.Content);
                Assert.Equal(new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset, WorkspaceMetrics.SectionInset), body.Margin);
                Assert.Equal(WorkspaceMetrics.Space8, body.Spacing);

                ListBox largest = Find<ListBox>(window, "MediaSizeLargest");
                Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(largest));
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
            }
            finally { window.Close(); }
        });

    private static Button RowShow(StackPanel row) =>
        Assert.Single(row.Children.OfType<Button>(), button => button.Name == "MediaOccurrenceShow");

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
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected purge."),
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
