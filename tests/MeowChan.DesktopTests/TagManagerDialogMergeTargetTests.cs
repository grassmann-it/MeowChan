using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// Merging tags: two targets that share a long prefix can be told apart before the merge is confirmed - in the opened selector (names wrap),
// in the closed field (shortened, the whole name as tooltip) and in the full name line and the screen reader name under it.
[Collection("Localization")]
public sealed class TagManagerDialogMergeTargetTests
{
    private const string Prefix = "a-very-long-shared-tag-prefix-that-goes-on-and-on-and-on-and-on-until-it-cannot-fit-the-field";

    private static TagManagerSession Manager(PrivateTagStore store) => new(
        () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
        (id, name, revision, token) => Task.FromResult(store.Rename(id, name, revision, token)),
        (id, revision, token) => Task.FromResult(store.Delete(id, revision, token)),
        merge: new TagMergeCommands(
            (target, merged, revision, token) => Task.FromResult(store.Merge(target, merged, revision, token)),
            (undo, token) => Task.FromResult(store.UndoMerge(undo, token)),
            (tag, name, revision, token) => Task.FromResult(store.AddAlias(tag, name, revision, token)),
            (name, revision, token) => Task.FromResult(store.RemoveAlias(name, revision, token))));

    [Fact]
    public void TwoTargetsWithTheSamePrefixAreToldApartBeforeConfirming() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize(); Texts.SetLanguage("en");
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId first = store.Define(Prefix + "-one").Tag, second = store.Define(Prefix + "-two").Tag;
        long revision = store.ReadSnapshot().Revision;
        TagManagerDialog dialog = new(Manager(store)) { Width = WorkspaceMetrics.DialogMinimumSize(DialogSize.L).Width };
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();
            foreach (TagManagerRow row in dialog.Session.Rows) dialog.List.SelectedItems!.Add(row);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.MergeButton.IsEnabled);
            Assert.True(dialog.MergeButton.Focus());
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.True(dialog.MergePanel.IsVisible);
            Assert.True(dialog.MergeCancelButton.IsFocused); // the safe answer stays the default

            // The chosen target stands in full, wrapped, before anything is confirmed - and its name is what a screen reader hears on the selector.
            string chosen = Assert.IsType<TagManagerRow>(dialog.MergeTarget.SelectedItem).Name;
            AssertTarget(chosen);

            // The closed field shortens the long name and keeps the whole one as its tooltip.
            TrimTipTextBlock closed = dialog.MergeTarget.GetVisualDescendants().OfType<TrimTipTextBlock>().Single(block => block.Text == chosen);
            Assert.True(closed.IsTrimmed, "the closed selector should shorten a name this long at the dialog minimum");
            Assert.Equal(chosen, ToolTip.GetTip(closed));

            // The opened selector wraps every name over several lines instead of cutting it: both entries show their different ending.
            Assert.True(dialog.MergeTarget.Focus());
            Assert.True(dialog.MergeTarget.IsFocused && dialog.MergeTarget.IsEffectivelyEnabled);
            Press(Key.F4, PhysicalKey.F4);
            Assert.True(dialog.MergeTarget.IsDropDownOpen);
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            foreach (TagManagerRow row in dialog.Session.Rows)
            {
                Control container = Assert.IsAssignableFrom<Control>(dialog.MergeTarget.ContainerFromItem(row));
                TextBlock text = container.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == row.Name);
                Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
                Assert.False(text.TextLayout.TextLines.Any(line => line.HasCollapsed), row.Name + " was cut in the opened selector");
                Assert.True(text.TextLayout.TextLines.Count > 1, row.Name + " should wrap");
            }
            Press(Key.Escape, PhysicalKey.Escape);
            Assert.False(dialog.MergeTarget.IsDropDownOpen);

            // Choosing the other target with the keyboard changes the full name line, the selector's name and the preview together.
            Press(Key.Down, PhysicalKey.ArrowDown);
            string other = Assert.IsType<TagManagerRow>(dialog.MergeTarget.SelectedItem).Name;
            Assert.NotEqual(chosen, other);
            AssertTarget(other);
            Assert.Equal(revision, store.ReadSnapshot().Revision);

            void AssertTarget(string name)
            {
                Assert.Equal(name, dialog.MergeTargetName.Text);
                Assert.True(dialog.MergeTargetName.IsVisible);
                Assert.Equal(TextWrapping.Wrap, dialog.MergeTargetName.TextWrapping);
                Assert.EndsWith(": " + name, AutomationProperties.GetName(dialog.MergeTarget));
                Assert.Contains("“" + name + "”", dialog.MergePreview.Text);
                Assert.True(dialog.MergeTargetName.Bounds.Width <= dialog.Bounds.Width);
            }

            void Press(Key key, PhysicalKey physical)
            {
                dialog.KeyPress(key, RawInputModifiers.None, physical, null);
                dialog.KeyRelease(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
            }
        }
        finally { dialog.Close(); }
        Assert.NotEqual(first, second);
    });
}
