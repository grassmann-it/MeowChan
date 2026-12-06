using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TagManagerDialogSearchAndActionsTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public TagManagerDialogSearchAndActionsTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    private static TagManagerSession Manager(PrivateTagStore store, ResourceId? scope = null) => new(
        () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
        (id, name, revision, token) => Task.FromResult(store.Rename(id, name, revision, token)),
        (id, revision, token) => Task.FromResult(store.Delete(id, revision, token)),
        merge: new TagMergeCommands(
            (target, merged, revision, token) => Task.FromResult(store.Merge(target, merged, revision, token)),
            (undo, token) => Task.FromResult(store.UndoMerge(undo, token)),
            (tag, name, revision, token) => Task.FromResult(store.AddAlias(tag, name, revision, token)),
            (name, revision, token) => Task.FromResult(store.RemoveAlias(name, revision, token))), scopeThread: scope);

    [Fact]
    public void SearchFiltersByNameAndAliasShowsFilteredEmptyStateAndPreservesMergeSelection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId cat = store.Define("cat").Tag;
        TagId dog = store.Define("dog").Tag;
        store.Define("bird");
        store.AddAlias(cat, "kitten");

        TagManagerDialog dialog = new(Manager(store));
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();

            Assert.Equal(Texts.T("tags.filter.add.search"), dialog.SearchInput.PlaceholderText);
            Assert.Equal(3, dialog.List.ItemCount);
            Assert.True(dialog.List.IsVisible);
            Assert.False(dialog.FilteredEmptyState.IsVisible);

            TagManagerRow catRow = dialog.Session.Rows.Single(row => row.Id == cat);
            TagManagerRow dogRow = dialog.Session.Rows.Single(row => row.Id == dog);
            dialog.List.SelectedItems!.Add(catRow);
            dialog.List.SelectedItems!.Add(dogRow);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.MergeButton.IsEnabled);

            // Filtering by tag name keeps only matching rows while preserving the multi-tag merge selection.
            dialog.SearchInput.Text = "cat";
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(new[] { "cat" }, dialog.List.ItemsSource!.Cast<TagManagerRow>().Select(row => row.Name).ToArray());
            Assert.True(dialog.List.IsVisible);
            Assert.False(dialog.FilteredEmptyState.IsVisible);
            Assert.True(dialog.MergeButton.IsEnabled);

            // Filtering also matches aliases (case-insensitively).
            dialog.SearchInput.Text = "KITT";
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(new[] { "cat" }, dialog.List.ItemsSource!.Cast<TagManagerRow>().Select(row => row.Name).ToArray());
            Assert.True(dialog.MergeButton.IsEnabled);

            // Zero matches show the filtered empty state with a reset button; the merge selection survives.
            dialog.SearchInput.Text = "zzz";
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(0, dialog.List.ItemCount);
            Assert.False(dialog.List.IsVisible);
            Assert.True(dialog.FilteredEmptyState.IsVisible);
            Assert.Equal(Texts.T("tags.filter.add.noMatch", "zzz"), dialog.FilteredEmptyState.Sentence!.Text);
            Assert.Equal(Texts.T("search.clear"), dialog.ClearSearchButton.Content);
            Assert.True(dialog.MergeButton.IsEnabled);

            // Clearing restores the full list, focuses the search box and keeps both tags selected for Merge.
            dialog.ClearSearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.True(string.IsNullOrEmpty(dialog.SearchInput.Text));
            Assert.True(dialog.SearchInput.IsFocused);
            Assert.False(dialog.FilteredEmptyState.IsVisible);
            Assert.True(dialog.List.IsVisible);
            Assert.Equal(3, dialog.List.ItemCount);
            Assert.Equal(new[] { cat, dog }.OrderBy(id => id.Value).ToArray(),
                dialog.List.SelectedItems!.OfType<TagManagerRow>().Select(row => row.Id).OrderBy(id => id.Value).ToArray());
            Assert.True(dialog.MergeButton.IsEnabled);

            dialog.MergeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.MergePanel.IsVisible);
            Assert.Equal(2, dialog.MergeTarget.ItemCount);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void ActionButtonsTrackDraftChangesAndExplainDisabledReasons() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId cat = store.Define("cat").Tag;
        store.Define("/cat/");
        store.AddAlias(cat, "kitten");

        TagManagerDialog dialog = new(Manager(store));
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();

            foreach (Button button in new[]
            {
                dialog.RenameButton, dialog.DeleteButton, dialog.MergeButton,
                dialog.AliasAddButton, dialog.AliasRemoveButton, dialog.DuplicateMergeButton
            })
                Assert.True(ToolTip.GetShowOnDisabled(button));

            Assert.False(dialog.RenameButton.IsEnabled);
            Assert.Equal(Texts.T("menu.unavailable.selection"), ToolTip.GetTip(dialog.RenameButton));
            Assert.False(dialog.DeleteButton.IsEnabled);
            Assert.Equal(Texts.T("menu.unavailable.selection"), ToolTip.GetTip(dialog.DeleteButton));
            Assert.False(dialog.MergeButton.IsEnabled);
            Assert.Equal(Texts.T("tags.merge.error.invalid"), ToolTip.GetTip(dialog.MergeButton));
            Assert.False(dialog.DuplicateMergeButton.IsEnabled);
            Assert.Equal(Texts.T("menu.unavailable.selection"), ToolTip.GetTip(dialog.DuplicateMergeButton));

            // Selecting one tag leaves Rename disabled while unchanged and AliasAdd disabled while empty.
            dialog.List.SelectedItem = dialog.Session.Rows.Single(row => row.Id == cat);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("cat", dialog.NameInput.Text);
            Assert.False(dialog.RenameButton.IsEnabled);
            Assert.Equal(Texts.T("tags.manage.name"), ToolTip.GetTip(dialog.RenameButton));
            Assert.True(dialog.DeleteButton.IsEnabled);
            Assert.Null(ToolTip.GetTip(dialog.DeleteButton));
            Assert.False(dialog.AliasAddButton.IsEnabled);
            Assert.Equal(Texts.T("tags.alias.name"), ToolTip.GetTip(dialog.AliasAddButton));
            Assert.False(dialog.AliasRemoveButton.IsEnabled);
            Assert.Equal(Texts.T("menu.unavailable.selection"), ToolTip.GetTip(dialog.AliasRemoveButton));

            dialog.NameInput.Text = "   ";
            Assert.False(dialog.RenameButton.IsEnabled);
            Assert.Equal(Texts.T("tags.manage.name"), ToolTip.GetTip(dialog.RenameButton));

            // Draft edits update Rename and AliasAdd synchronously via TextProperty (before any deferred TextChanged runs).
            dialog.NameInput.Text = "feline";
            Assert.True(dialog.RenameButton.IsEnabled);
            Assert.True(dialog.RenameButton.IsEffectivelyEnabled);
            Assert.Null(ToolTip.GetTip(dialog.RenameButton));

            dialog.NameInput.Text = "cat";
            Assert.False(dialog.RenameButton.IsEnabled);
            Assert.Equal(Texts.T("tags.manage.name"), ToolTip.GetTip(dialog.RenameButton));

            dialog.AliasName.Text = "   ";
            Assert.False(dialog.AliasAddButton.IsEnabled);
            Assert.Equal(Texts.T("tags.alias.name"), ToolTip.GetTip(dialog.AliasAddButton));

            dialog.AliasName.Text = "kitty";
            Assert.True(dialog.AliasAddButton.IsEnabled);
            Assert.True(dialog.AliasAddButton.IsEffectivelyEnabled);
            Assert.Null(ToolTip.GetTip(dialog.AliasAddButton));

            dialog.AliasName.Text = string.Empty;
            Assert.False(dialog.AliasAddButton.IsEnabled);
            Assert.Equal(Texts.T("tags.alias.name"), ToolTip.GetTip(dialog.AliasAddButton));

            dialog.AliasList.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.AliasRemoveButton.IsEnabled);
            Assert.Null(ToolTip.GetTip(dialog.AliasRemoveButton));

            // Pressing Enter immediately after editing the name works without waiting for a deferred TextChanged event.
            dialog.NameInput.Text = "feline";
            KeyEventArgs renameEnter = new()
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
                KeyModifiers = KeyModifiers.None,
                Source = dialog.NameInput
            };
            dialog.NameInput.RaiseEvent(renameEnter);
            Assert.True(renameEnter.Handled);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("feline", store.ReadSnapshot().Find(cat)!.Name.Display);
            Assert.False(dialog.RenameButton.IsEnabled);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void EnterOnDuplicateSuggestionOpensMergeQuestionEvenWhenFilteredOut() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        store.Define("abdl");
        store.Define("/abdl/");
        store.Define("other");

        TagManagerDialog dialog = new(Manager(store));
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();

            dialog.SearchInput.Text = "other";
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Equal(new[] { "other" }, dialog.List.ItemsSource!.Cast<TagManagerRow>().Select(row => row.Name).ToArray());
            Assert.True(dialog.DuplicatePanel.IsVisible);
            Assert.Equal(1, dialog.DuplicateList.ItemCount);

            dialog.DuplicateList.ScrollIntoView(0);
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Control container = Assert.IsAssignableFrom<Control>(dialog.DuplicateList.ContainerFromIndex(0));
            KeyEventArgs enter = new()
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
                KeyModifiers = KeyModifiers.None,
                Source = container
            };
            container.RaiseEvent(enter);
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();

            Assert.True(enter.Handled);
            Assert.True(dialog.MergePanel.IsVisible);
            Assert.True(dialog.MergeCancelButton.IsFocused);
            Assert.Equal(2, dialog.MergeTarget.ItemCount);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void DuplicateSuggestionsAndMergeTargetsFollowTheThreadScope() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        ResourceId thread = new("source", "board", "1"), other = new("source", "board", "2");
        TagId shared = store.Define("cat").Tag, localVariant = store.Define("#cat").Tag;
        TagId foreignVariant = store.Define("/cat/").Tag;
        TagId fox = store.Define("fox").Tag, foxVariant = store.Define("/fox/").Tag;
        foreach (TagId tag in new[] { shared, foreignVariant, fox, foxVariant }) store.SetThread(tag, other, true);

        TagManagerDialog dialog = new(Manager(store, thread));
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();

            Assert.True(dialog.ScopeOnlyCheck.IsChecked == true);
            Assert.Equal(0, dialog.List.ItemCount);
            Assert.Equal(0, dialog.DuplicateList.ItemCount);
            Assert.False(dialog.DuplicatePanel.IsVisible);

            dialog.ScopeOnlyCheck.IsChecked = false;
            Assert.Equal(2, dialog.DuplicateList.ItemCount);
            dialog.DuplicateList.SelectedItem = dialog.DuplicateList.ItemsSource!.Cast<TagDuplicateGroup>()
                .Single(group => group.Tags.Any(tag => tag.Id == fox));
            dialog.DuplicateMergeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialog.MergePanel.IsVisible);
            Assert.Equal(2, dialog.MergeTarget.ItemCount);

            dialog.ScopeOnlyCheck.IsChecked = true;
            Assert.False(dialog.MergePanel.IsVisible);
            Assert.Null(dialog.DuplicateList.SelectedItem);
            Assert.Equal(0, dialog.DuplicateList.ItemCount);

            store.SetThread(shared, thread, true);
            store.SetThread(localVariant, thread, true);
            dialog.Session.Reload();
            dialog.SearchInput.Text = "cat";
            Dispatcher.UIThread.RunJobs();

            TagDuplicateGroup scoped = Assert.Single(dialog.DuplicateList.ItemsSource!.Cast<TagDuplicateGroup>());
            TagId[] expected = new[] { shared, localVariant }.OrderBy(id => id.Value).ToArray();
            Assert.Equal(expected, scoped.Tags.Select(tag => tag.Id).OrderBy(id => id.Value).ToArray());
            dialog.DuplicateList.SelectedItem = scoped;
            dialog.DuplicateMergeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialog.MergePanel.IsVisible);
            Assert.Equal(expected, dialog.MergeTarget.ItemsSource!.Cast<TagManagerRow>()
                .Select(row => row.Id).OrderBy(id => id.Value).ToArray());

            long revision = store.SetThread(shared, thread, false).Snapshot.Revision;
            dialog.Session.Reload();
            // Confirm the question from before the refresh, after the shared tag lost its last use in this thread.
            dialog.MergeConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(dialog.MergePanel.IsVisible);
            Assert.Equal(revision, store.ReadSnapshot().Revision);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void DuplicateGroupsAreReusedAcrossSearchesAndRefreshedOnDataChanges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId abdl = store.Define("abdl").Tag;
        store.Define("/abdl/");
        store.Define("other");

        TagManagerDialog dialog = new(Manager(store));
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();

            IReadOnlyList<TagDuplicateGroup> initial = dialog.Session.Duplicates();
            Assert.Single(initial);
            Assert.Same(initial, dialog.DuplicateList.ItemsSource);

            // Search queries and sort changes on an unchanged catalog reuse the cached duplicate groups without recomputing them.
            dialog.SearchInput.Text = "other";
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Same(initial, dialog.Session.Duplicates());
            Assert.Same(initial, dialog.DuplicateList.ItemsSource);

            dialog.SearchInput.Text = "zzz";
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Same(initial, dialog.Session.Duplicates());
            Assert.Same(initial, dialog.DuplicateList.ItemsSource);

            dialog.SortChoice.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.Same(initial, dialog.Session.Duplicates());
            Assert.Same(initial, dialog.DuplicateList.ItemsSource);

            dialog.SearchInput.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Same(initial, dialog.Session.Duplicates());
            Assert.Same(initial, dialog.DuplicateList.ItemsSource);

            // Language switches still reuse the cached duplicate groups while re-localizing the displayed rows and keeping selection.
            dialog.DuplicateList.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.DuplicateMergeButton.IsEnabled);

            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Same(initial, dialog.Session.Duplicates());
            Assert.Same(initial, dialog.DuplicateList.ItemsSource);
            Assert.Same(initial[0], dialog.DuplicateList.SelectedItem);
            Assert.True(dialog.DuplicateMergeButton.IsEnabled);
            dialog.DuplicateList.ScrollIntoView(0);
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Control container = Assert.IsAssignableFrom<Control>(dialog.DuplicateList.ContainerFromIndex(0));
            string expectedNames = string.Join(", ", initial[0].Tags.Select(tag => tag.Name.Display));
            string expectedGerman = Texts.T("tags.duplicates.spelling", expectedNames);
            Assert.Contains("gleicher Name", expectedGerman);
            TextBlock rowText = Assert.Single(container.GetVisualDescendants().OfType<TextBlock>());
            Assert.Equal(expectedGerman, rowText.Text);

            // Data changes invalidate the cache so resolved or newly introduced duplicates show up.
            BooruComponentDispatcher.Wait(dialog.Session.RenameAsync(abdl, "unique"));
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            IReadOnlyList<TagDuplicateGroup> afterRename = dialog.Session.Duplicates();
            Assert.NotSame(initial, afterRename);
            Assert.Empty(afterRename);
            Assert.Same(afterRename, dialog.DuplicateList.ItemsSource);
            Assert.False(dialog.DuplicatePanel.IsVisible);

            // Searching an unchanged catalog with zero duplicates also reuses the cached empty result.
            dialog.SearchInput.Text = "other";
            Dispatcher.UIThread.RunJobs();
            Assert.Same(afterRename, dialog.Session.Duplicates());
            Assert.Same(afterRename, dialog.DuplicateList.ItemsSource);

            store.Define("/other/");
            dialog.Session.Reload();
            dialog.SearchInput.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            IReadOnlyList<TagDuplicateGroup> afterReload = dialog.Session.Duplicates();
            Assert.NotSame(afterRename, afterReload);
            Assert.Single(afterReload);
            Assert.Same(afterReload, dialog.DuplicateList.ItemsSource);
            Assert.True(dialog.DuplicatePanel.IsVisible);
        }
        finally { dialog.Close(); }
    });
}
