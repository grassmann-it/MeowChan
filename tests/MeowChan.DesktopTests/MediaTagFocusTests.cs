using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaTagFocusTests
{
    [Fact]
    public void MediaChipsReturnToTheVisibleFieldOrItsOpener() => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId tag = store.Define("sky").Tag;
        var target = QuickTagTarget.For(QuickTagSurfaceTests.Single(store, QuickTagSurfaceTests.Entry("a", 'a')));
        using QuickTagSession session = new(target);
        using QuickTagSurface surface = new(session, inline: true)
        {
            FocusOnAttach = false,
            Suggestions = new DelegateQuickTagSuggestions(request =>
                [new QuickTagSuggestion(request.Snapshot.Find(tag)!.Name, tag, 9, QuickTagReason.Frequent, 4)])
        };
        HashSet<TagId> seen = [];
        surface.UseMediaSectionLayout(seen);
        var window = new Window { Width = 420, Height = 640, Content = surface };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            var add = Assert.Single(surface.GetVisualDescendants().OfType<Button>(), b => b.Name == "QuickTagAdd");
            Button suggestion = Assert.Single(surface.SuggestionButtons);
            Assert.True(suggestion.Focus(NavigationMethod.Tab));
            add.IsEnabled = false;
            Assert.False(surface.Execute(new(QuickTagKeyAction.FocusField)));
            Assert.True(suggestion.IsFocused);
            add.IsEnabled = true;
            ContextGestures.KeyStroke(suggestion, Key.Up, PhysicalKey.ArrowUp);
            Assert.True(add.IsFocused);
            Assert.Contains(":focus-visible", add.Classes);

            ContextGestures.KeyStroke(suggestion, Key.Enter, PhysicalKey.Enter);
            Assert.True(add.IsFocused);
            Button assigned = Assert.Single(surface.AssignedButtons).Chip;
            ContextGestures.KeyStroke(assigned, Key.Delete, PhysicalKey.Delete);
            Assert.Empty(session.Assignments());
            // The last remembered chip still exists, but its parent row has collapsed.
            Assert.False(Assert.Single(surface.AssignedButtons).Chip.IsEffectivelyVisible);
            Assert.True(add.IsFocused);
            seen.Clear();
            surface.Refresh();
            Assert.Empty(surface.AssignedButtons);
            Assert.True(add.IsFocused);

            ContextGestures.KeyStroke(add, Key.Enter, PhysicalKey.Enter);
            Assert.True(surface.Input.IsKeyboardFocusWithin);
            ContextGestures.KeyStroke(Assert.Single(surface.SuggestionButtons), Key.Up, PhysicalKey.ArrowUp);
            Assert.True(surface.Input.IsKeyboardFocusWithin);
            Assert.Empty(session.Assignments());
        }
        finally { window.Close(); }
    });
}
