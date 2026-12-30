using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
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
    public void TwoTargetsWithTheSamePrefixAreToldApartBeforeConfirming() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        // As in the app: without it this test passed alone and failed in a full run, where an earlier test had installed the policy.
        TransientPopupPolicy.Install();
        Texts.Initialize(); Texts.SetLanguage("en");
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId first = store.Define(Prefix + "-one").Tag, second = store.Define(Prefix + "-two").Tag;
        long revision = store.ReadSnapshot().Revision;
        Window owner = new() { Width = 1200, Height = 800 };
        TagManagerDialog dialog = new(Manager(store))
        {
            Width = WorkspaceMetrics.DialogMinimumSize(DialogSize.L).Width,
            Classes = { MotionPolicy.OffClass }
        };
        owner.Show();
        Task shown = dialog.ShowDialog(owner);
        try
        {
            dialog.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(dialog);
            foreach (TagManagerRow row in dialog.Session.Rows) dialog.List.SelectedItems!.Add(row);
            ContextGestures.Settle(dialog);
            Assert.True(dialog.MergeButton.IsEnabled);
            ContextGestures.KeyStroke(dialog.MergeButton, Key.Enter, PhysicalKey.Enter);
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
            dialog.MergeTarget.BringIntoView();
            Assert.True(dialog.MergeTarget.IsEffectivelyEnabled);
            ContextGestures.Settle(dialog);
            ContextGestures.CommitRender(dialog);
            Assert.True(dialog.MergeTarget.Focus(NavigationMethod.Tab));
            await BooruTestSupport.WaitAsync(() => dialog.IsActive && dialog.MergeTarget.IsFocused,
                "keyboard focus on the active merge target picker");
            // Tab focus can scroll the picker into view. Finish that layout before anchoring the popup.
            ContextGestures.Settle(dialog);
            ContextGestures.CommitRender(dialog);
            Assert.True(dialog.IsActive && dialog.MergeTarget.IsFocused);
            Assert.False(dialog.MergeTarget.IsDropDownOpen);
            int opened = 0, closedCount = 0;
            string closedAt = "";
            dialog.MergeTarget.DropDownOpened += (_, _) => opened++;
            // Record who closed the picker: the stack shows whether the popup policy, a scroll or Avalonia's own light dismiss did it.
            dialog.MergeTarget.DropDownClosed += (_, _) =>
            {
                closedCount++;
                closedAt += $"\n[close {closedCount}: active={dialog.IsActive}, focused={dialog.MergeTarget.IsFocused}]\n{Environment.StackTrace}";
            };
            dialog.KeyPressQwerty(PhysicalKey.F4, RawInputModifiers.None);
            dialog.KeyReleaseQwerty(PhysicalKey.F4, RawInputModifiers.None);
            ContextGestures.Settle(dialog);
            Assert.True(dialog.MergeTarget.IsDropDownOpen, $"F4 opened the picker {opened} times and closed it {closedCount} times.{closedAt}");
            await BooruTestSupport.WaitAsync(() => dialog.MergeTarget.IsDropDownOpen
                && dialog.Session.Rows.All(row => dialog.MergeTarget.ContainerFromItem(row) is { IsEffectivelyVisible: true }),
                "the open F4 picker to realize both merge targets");
            ContextGestures.Settle(dialog);
            Assert.True(dialog.MergeTarget.IsDropDownOpen);
            Assert.Equal(1, opened);
            Assert.Equal(0, closedCount);
            foreach (TagManagerRow row in dialog.Session.Rows)
            {
                Control container = Assert.IsAssignableFrom<Control>(dialog.MergeTarget.ContainerFromItem(row));
                TextBlock text = container.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == row.Name);
                Assert.True(text.IsEffectivelyVisible && text.Bounds.Width > 0);
                Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
                Assert.False(text.TextLayout.TextLines.Any(line => line.HasCollapsed), row.Name + " was cut in the opened selector");
                Assert.True(text.TextLayout.TextLines.Count > 1, row.Name + " should wrap");
            }
            Control focused = Assert.IsAssignableFrom<Control>(dialog.FocusManager?.GetFocusedElement());
            TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(focused));
            root.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            root.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            ContextGestures.Settle(dialog);
            Assert.False(dialog.MergeTarget.IsDropDownOpen);
            Assert.Equal(1, closedCount);

            // Choosing the other target with the keyboard changes the full name line, the selector's name and the preview together.
            if (dialog.MergeTarget.SelectedIndex == 0) ContextGestures.KeyStroke(dialog.MergeTarget, Key.Down, PhysicalKey.ArrowDown);
            else ContextGestures.KeyStroke(dialog.MergeTarget, Key.Up, PhysicalKey.ArrowUp);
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
        }
        finally
        {
            dialog.Close();
            owner.Close();
            await shown;
        }
        Assert.NotEqual(first, second);
    });
}
