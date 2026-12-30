using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaSingleFileTagScopeTests
{
    [Theory]
    [InlineData("selection", true)]
    [InlineData("selection-overflow", true)]
    [InlineData("menu", true)]
    [InlineData("shortcut", true)]
    [InlineData("inspector", true)]
    [InlineData("inspector-shortcut", true)]
    [InlineData("advanced", true)]
    [InlineData("shortcut", false)]
    public void OneGroupedFileWritesExactlyThePassingOccurrences(string action, bool filtered) =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, host) =>
        {
            await page.PresentTask;
            await BooruTestSupport.WaitAsync(() => page.PublishedFilterRevision == page.FilterRevision
                && page.Tiles is [{ Occurrences.Count: 2 }], "the published group with both saved occurrences");
            MediaLibraryTile original = Assert.Single(page.Tiles);
            Assert.Equal(2, original.Occurrences.Count);
            MediaLibraryEntry a = Assert.Single(original.Occurrences, entry => entry.Thread.Thread == "42");
            MediaLibraryEntry b = Assert.Single(original.Occurrences, entry => entry.Thread.Thread == "41");
            Assert.NotNull(a.Sha256);
            Assert.Equal(a.Sha256, b.Sha256);
            MediaTagSubject subjectA = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(a));
            MediaTagSubject subjectB = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(b));
            Assert.NotEqual(subjectA, subjectB);

            bool inspector = action is "inspector" or "inspector-shortcut";
            page.ApplyLayout(page.PageLayout with { Panel = inspector }, save: false);
            if (filtered)
            {
                Assert.Null(page.AddFilterTerm(MediaFilterTerm.InThread(a.Thread)));
                await page.PresentTask;
            }
            Assert.Equal(page.FilterRevision, page.PublishedFilterRevision);
            MediaLibraryTile tile = Assert.Single(page.Tiles);
            Assert.Equal(2, tile.Occurrences.Count); // The display group (and multi-selection contract) is untouched.
            if (filtered) Assert.Equal(a.Thread, tile.Entry.Thread);
            page.Grid.SelectedIndex = 0;
            window.UpdateLayout();
            Control gridItem = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));

            static void Click(Button button)
            {
                Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                ContextGestures.Click(button);
            }
            static void TagShortcut(Control origin)
            {
                Assert.True(origin.Focus());
                KeyGesture key = Assert.IsType<KeyGesture>(CommandBindings.Gesture("media.tags.edit"));
                origin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key.Key, KeyModifiers = key.KeyModifiers });
            }

            if (inspector)
            {
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return page.IsPanelShown && page.PanelRow?.Entry.Thread == a.Thread && page.Panel?.CanUseMediaActions == true;
                }, "the filtered occurrence and its verified image in the inspector");
                ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                if (action == "inspector-shortcut") TagShortcut(panel.Frame);
                else
                {
                    Button? tagAction = null;
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        window.UpdateLayout();
                        tagAction = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                            button.Name == "ReaderMediaSidebarRateAndTag"
                            && button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0);
                        return tagAction != null;
                    }, "the enabled tag action in the current inspector dock");
                    Click(Assert.IsType<Button>(tagAction));
                }
            }
            else if (action == "menu")
            {
                ContextGestures.MenuKey(gridItem);
                ContextMenu menu = Assert.IsType<ContextMenu>(page.MediaMenu);
                MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.rating.edit"));
                Assert.True(item.IsEnabled);
                item.Command!.Execute(item.CommandParameter);
                menu.Close();
            }
            else if (action == "shortcut") TagShortcut(gridItem);
            else
            {
                const string selectionTagId = "media.selection.tag";
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return page.GetVisualDescendants().OfType<Button>().Any(button => WorkViewElement.GetId(button) == selectionTagId);
                }, "the selection toolbar with its tag action");
                Button toolbarTag = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                    button => WorkViewElement.GetId(button) == selectionTagId);
                if (action == "selection-overflow")
                {
                    Assert.Equal(WorkView.Barebones, page.CurrentWorkView);
                    // The view can show all actions on a wide row. Leave only the narrow center by using both sidebars in focus mode.
                    page.SetFocusMode(true);
                    page.ApplyLayout(page.PageLayout with
                    {
                        TagList = true, Panel = true, TagListWidth = Config.MediaTagListWidthMaximum, PanelWidth = Config.MediaPanelWidthMaximum
                    }, save: false);
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        window.UpdateLayout();
                        return !toolbarTag.IsEffectivelyVisible && page.SelectionMoreIds.Contains(selectionTagId);
                    }, "the narrow media center to move Edit tags under More");
                    Button more = SidePanelDesignTests.ById<Button>(page, "MediaSelectionMore");
                    Assert.True(more.IsEffectivelyVisible && more.Focus());
                    MenuFlyout flyout = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
                    Click(more);
                    Assert.True(flyout.IsOpen);
                    PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, more);
                    MenuItem item = Assert.Single(flyout.Items.OfType<MenuItem>(),
                        item => AutomationProperties.GetAutomationId(item) == toolbarTag.Name);
                    Assert.True(item.IsEnabled && item.Command!.CanExecute(item.CommandParameter));
                    ContextGestures.Click(item);
                }
                else
                {
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        window.UpdateLayout();
                        return toolbarTag.IsEffectivelyVisible && toolbarTag.IsEffectivelyEnabled;
                    }, "the inline selection tag action");
                    Click(toolbarTag);
                }
            }

            QuickTagSurface? shownEditor = null;
            if (inspector)
            {
                ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                await BooruTestSupport.WaitAsync(() =>
                {
                    shownEditor = panel.GetVisualDescendants().OfType<MediaInfoSection>()
                        .Where(section => section.Kind == MediaInfoSectionKind.Tags && section.Expanded)
                        .SelectMany(section => section.GetVisualDescendants().OfType<QuickTagSurface>()).SingleOrDefault(editor =>
                        editor is { IsEffectivelyVisible: true, Bounds.Width: > 0, Session.Ready: true, Input.IsKeyboardFocusWithin: true });
                    return shownEditor != null;
                }, "the focused inline tag editor with its loaded occurrence");
            }
            else
            {
                await BooruTestSupport.WaitAsync(() => QuickTagPopover.Current is
                    { IsOpen: true, Surface: { IsEffectivelyVisible: true, Bounds.Width: > 0, Session.Ready: true } },
                    "the tag editor with its loaded write target");
                shownEditor = QuickTagPopover.Current!.Surface;
            }
            QuickTagSurface surface = Assert.IsType<QuickTagSurface>(shownEditor);
            Assert.Equal(filtered ? 1 : 2, surface.Session.Target.Coverage().Total);

            const string tag = "scope-regression";
            PrivateTagStoreSnapshot Snapshot() => Assert.IsType<PrivateTagStoreSnapshot>(host.GetPrivateTagSnapshot().Snapshot);
            long revision = Snapshot().Revision;
            if (action == "advanced")
            {
                Click(surface.AdvancedButton);
                await BooruTestSupport.WaitAsync(() => page.SelectionTagWindow is { IsVisible: true }, "the advanced tag editor");
                MediaSelectionTagDialog dialog = Assert.IsType<MediaSelectionTagDialog>(page.SelectionTagWindow);
                try
                {
                    Assert.Equal(subjectA, Assert.Single(dialog.Session.Chosen).Subject);
                    dialog.Input.Text = tag;
                    Click(dialog.AddButton);
                    await BooruTestSupport.WaitAsync(() => Snapshot().Revision > revision, "the advanced tag write");
                }
                finally { dialog.Close(); }
            }
            else
            {
                surface.Input.Text = tag;
                Assert.True(await surface.CommitTypedAsync());
            }

            PrivateTagStoreSnapshot after = Snapshot();
            Assert.Equal(revision + 1, after.Revision);
            Assert.Equal(tag, Assert.Single(after.TagsOf(subjectA)).Name.Display);
            if (filtered) Assert.Empty(after.TagsOf(subjectB));
            else Assert.Equal(tag, Assert.Single(after.TagsOf(subjectB)).Name.Display);
            Assert.Equal(filtered ? 1 : 2, after.MediaAssignments.Count);
            Assert.Empty(after.ThreadAssignments);
            Assert.Empty(after.LocalAssignments);
        }, duplicateBytes: true, workView: action == "selection-overflow" ? WorkView.Barebones : WorkView.Advanced,
            width: action is "advanced" or "selection" ? 1920 : 1440);
}
