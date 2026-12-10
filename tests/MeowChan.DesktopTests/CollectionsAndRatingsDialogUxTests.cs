using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class CollectionsAndRatingsDialogUxTests
{
    [Fact]
    public void PostBookmarksOverviewShowsEmptyStatePlacesReloadLeadingAndExplainsDisabledActions() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory temp = new();
            string profile = CreateProfile(temp.Path);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);

            using (PostBookmarksDialog dialog = new(host, (_, _) => Task.FromResult(false)))
            {
                // Constructor calls Refresh() before RenderStatus(); StatusText.Text starts null and must not throw.
                Assert.False(dialog.FindControl<ScrollViewer>("StatusHost")!.IsVisible);

                dialog.Show();
                dialog.PlatformImpl?.Activated?.Invoke();
                await dialog.InitializeAsync();
                dialog.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                WorkspaceEmptyState empty = dialog.FindControl<WorkspaceEmptyState>("BookmarksEmpty")!;
                Grid populated = dialog.FindControl<Grid>("BookmarksPopulated")!;
                ScrollViewer statusHost = dialog.FindControl<ScrollViewer>("StatusHost")!;
                TextBlock status = dialog.FindControl<TextBlock>("Status")!;
                Button reload = dialog.FindControl<Button>("Reload")!;
                Button cancel = dialog.FindControl<Button>("Cancel")!;
                Button save = dialog.FindControl<Button>("Save")!;
                Button remove = dialog.FindControl<Button>("Remove")!;
                Button open = dialog.FindControl<Button>("OpenTarget")!;

                // Reload sits in the leading footer slot; Close and Save stay right-most.
                WrapPanel leading = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == DialogFooter.LeadingName);
                WrapPanel actions = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == DialogFooter.ActionsName);
                Assert.Equal(new Control[] { reload }, leading.Children.ToArray());
                Assert.Equal(new Control[] { cancel, save }, actions.Children.ToArray());

                // Overview with 0 bookmarks shows the centered WorkspaceEmptyState and hides the empty form and duplicate status.
                Assert.True(empty.IsVisible);
                Assert.Equal(Texts.T("bookmarks.empty"), empty.Sentence!.Text);
                Assert.False(populated.IsVisible);
                Assert.False(statusHost.IsVisible);

                foreach (Button disabled in new[] { save, remove, open })
                {
                    Assert.False(disabled.IsEnabled);
                    Assert.True(ToolTip.GetShowOnDisabled(disabled));
                    Assert.Contains(Texts.T("bookmarks.select"), ToolTip.GetTip(disabled) as string ?? string.Empty, StringComparison.Ordinal);
                }

                // Adding a bookmark whose local post is absent leaves the empty state and explains why Open is disabled.
                PostBookmarkKey missingKey = new(new ResourceId("4chan", "g", "8100"), "8101");
                await host.SavePostBookmarkAsync(missingKey, "saved note", 0, false, BooruComponentDispatcher.Cancellation);
                reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(
                    () => populated.IsVisible && reload.IsEnabled && status.Text == Texts.T("bookmarks.missing"),
                    "reloaded bookmark with missing local post");
                Dispatcher.UIThread.RunJobs();

                Assert.False(empty.IsVisible);
                Assert.True(populated.IsVisible);
                Assert.False(open.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(open));
                Assert.Contains(Texts.T("bookmarks.missing"), ToolTip.GetTip(open) as string ?? string.Empty, StringComparison.Ordinal);
            }
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void PostBookmarkFlyoutShowsNewAndExistingNotesAtItsTrigger() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        Button trigger = new() { Content = "Post" };
        Window window = new() { Width = 700, Height = 500, Content = trigger };
        try
        {
            using TempDirectory temp = new();
            string profile = CreateProfile(temp.Path);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);

            PostBookmarkKey key = new(new ResourceId("4chan", "g", "8200"), "8201");
            window.Show();
            window.PlatformImpl?.Activated?.Invoke();
            using (PostBookmarkPopover editor = new(host, key, trigger, trigger))
            {
                await editor.ShowAsync();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Same(trigger, editor.Flyout.Target);
                Assert.Contains("quick-tag-popover", editor.Flyout.FlyoutPresenterClasses);
                Assert.True(editor.Flyout.Popup.ShouldUseOverlayLayer);
                Assert.Empty(window.OwnedWindows);
                Assert.Contains(editor.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == Texts.T("bookmarks.flyout.title", Texts.T("reader.postNumber", key.Post)));
                Assert.True(editor.Note.AcceptsReturn);
                Assert.True(editor.Note.IsEnabled);
                Assert.Equal(string.Empty, editor.Note.Text);
                Assert.True(BookmarkButton(editor, "PostBookmarkSave").IsEnabled);
                Assert.False(BookmarkButton(editor, "PostBookmarkRemove").IsVisible);
                Assert.False(BookmarkButton(editor, "PostBookmarkRetry").IsVisible);
            }

            await host.SavePostBookmarkAsync(key, "editor note", 0, false, BooruComponentDispatcher.Cancellation);
            using PostBookmarkPopover existingEditor = new(host, key, trigger, trigger);
            await existingEditor.ShowAsync();
            Assert.Equal("editor note", existingEditor.Note.Text);
            Assert.True(BookmarkButton(existingEditor, "PostBookmarkSave").IsEnabled);
            Assert.True(BookmarkButton(existingEditor, "PostBookmarkRemove").IsVisible);
            Assert.True(BookmarkButton(existingEditor, "PostBookmarkRemove").IsEnabled);
            Assert.False(BookmarkButton(existingEditor, "PostBookmarkRetry").IsVisible);
        }
        finally
        {
            window.Close();
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    private static Button BookmarkButton(PostBookmarkPopover editor, string name) =>
        editor.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    [Fact]
    public void ReaderGroupsDialogPreselectsFirstGroupPlacesActionsAndExplainsDisabledCommands() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory temp = new();
            string profile = CreateProfile(temp.Path);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);

            ReaderGroup first = new(Guid.NewGuid(), "First group", Array.Empty<ResourceId>());
            ReaderGroup second = new(Guid.NewGuid(), "Second group", Array.Empty<ResourceId>());
            await host.SaveReaderGroupsAsync(new ReaderGroupsSnapshot(1, 0, [first, second]), 0, BooruComponentDispatcher.Cancellation);

            ReaderGroupsDialog dialog = new(host);
            try
            {
                dialog.Show();
                dialog.PlatformImpl?.Activated?.Invoke();
                ListBox groups = dialog.FindControl<ListBox>("Groups")!;
                await BooruTestSupport.WaitAsync(
                    () => dialog.CanExecute("reader-groups.create") && groups.ItemCount == 2,
                    "reader groups loaded");
                BooruReviewTestPlatform.Resize(dialog, 760);

                TextBox name = dialog.FindControl<TextBox>("GroupName")!;
                Grid workspace = dialog.FindControl<Grid>("GroupWorkspace")!;
                Grid groupPane = dialog.FindControl<Grid>("GroupListPane")!;
                Button create = Assert.Single(groupPane.Children.OfType<Button>());
                WrapPanel detailActions = dialog.FindControl<WrapPanel>("GroupDetailActions")!;
                Button delete = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GroupCommand_delete");
                Button save = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GroupCommand_save");
                Button read = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GroupCommand_read");


                // First existing group is preselected immediately so the right-hand editor is live.
                Assert.Equal(0, groups.SelectedIndex);
                Assert.Equal("First group", name.Text);
                Assert.True(name.IsEnabled);
                Assert.True(dialog.CanExecute("reader-groups.rename"));
                Assert.True(delete.IsEnabled);

                Assert.Equal("GroupCommand_create", create.Name);
                Assert.Equal(Avalonia.Layout.HorizontalAlignment.Stretch, create.HorizontalAlignment);
                Assert.Equal(0, Grid.GetRow(create));
                Assert.Equal(1, Grid.GetRow(groups));
                Assert.Contains(delete, detailActions.Children);
                Assert.Contains(read, detailActions.Children);
                Assert.Contains("danger", delete.Classes);
                Assert.Contains("subtle", delete.Classes);
                Assert.Null(dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "GroupCommand_rename"));
                Assert.Equal(GridLength.Auto, workspace.ColumnDefinitions[0].Width);
                Assert.Equal(220, workspace.ColumnDefinitions[0].MinWidth);
                Assert.Equal(280, workspace.ColumnDefinitions[0].MaxWidth);

                // Disabled commands show localized reasons while disabled.
                Assert.False(save.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(save));
                Assert.Contains(Texts.T("shortcuts.window.noChanges"), ToolTip.GetTip(save) as string ?? string.Empty, StringComparison.Ordinal);

                Assert.False(read.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(read));
                Assert.Contains(Texts.T("menu.unavailable.target"), ToolTip.GetTip(read) as string ?? string.Empty, StringComparison.Ordinal);

                Assert.False(dialog.CanExecute("reader-groups.remove-member"));
                Assert.True(dialog.FindControl<WorkspaceEmptyState>("GroupMembersEmpty")!.IsEffectivelyVisible);
                Assert.False(dialog.FindControl<ListBox>("GroupMembers")!.IsVisible);
            }
            finally
            {
                if (dialog.IsVisible)
                {
                    dialog.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void MediaRatingsManagerShowsEmptyStatesHidesFooterClutterDuringConfirmAndKeepsListFocusAfterRemove() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory temp = new();
            string profile = CreateProfile(temp.Path);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);

            // Part 1: empty store shows WorkspaceEmptyState, hides identity, and places Remove in the leading footer slot.
            using (MediaRatingsManagerDialog emptyDialog = new(host))
            {
                try
                {
                    emptyDialog.Show();
                    emptyDialog.PlatformImpl?.Activated?.Invoke();
                    emptyDialog.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();

                    WorkspaceEmptyState empty = emptyDialog.GetVisualDescendants().OfType<WorkspaceEmptyState>().Single(control => control.Name == "MediaRatingsEmpty");
                    ListBox list = emptyDialog.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "MediaRatingsList");
                    Border identityCard = emptyDialog.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "MediaRatingsIdentityCard");
                    TextBlock identitySummary = emptyDialog.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaRatingsIdentitySummary");
                    DisclosureButton detailsToggle = emptyDialog.GetVisualDescendants().OfType<DisclosureButton>().Single(control => control.Name == "MediaRatingsIdentityDetailsToggle");
                    TextBox identity = emptyDialog.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "MediaRatingsIdentity");
                    Button remove = emptyDialog.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MediaRatingsRemove");
                    Button confirm = emptyDialog.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MediaRatingsConfirmRemove");
                    WrapPanel leading = emptyDialog.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == DialogFooter.LeadingName);
                    WrapPanel actions = emptyDialog.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == DialogFooter.ActionsName);
                    Button close = actions.Children.OfType<Button>().Single(button => Equals(button.Content, Texts.T("action.close")));
                    Button cancel = actions.Children.OfType<Button>().Single(button => Equals(button.Content, MediaRatingText.Catalog("media.rating.cancel")));

                    await BooruTestSupport.WaitAsync(() => empty.IsVisible, "ratings empty state");
                    Assert.Equal(MediaRatingText.Catalog("media.rating.noSaved"), empty.Sentence!.Text);
                    Assert.Null(empty.Action);
                    Assert.False(list.IsVisible);
                    Assert.False(identityCard.IsVisible);
                    Assert.False(identity.IsVisible);
                    Assert.Equal(MediaRatingText.LocalizedLabel, AutomationProperties.GetName(identitySummary));
                    Assert.Equal(Texts.T("action.details"), AutomationProperties.GetName(detailsToggle));
                    Assert.Equal(Texts.T("action.details"), AutomationProperties.GetName(identity));
                    Assert.Equal(new Control[] { remove }, leading.Children.ToArray());
                    Assert.Equal(new Control[] { close, cancel, confirm }, actions.Children.ToArray());
                    Assert.True(remove.IsVisible);
                    Assert.False(remove.IsEnabled);
                    Assert.True(ToolTip.GetShowOnDisabled(remove));
                    Assert.Contains(Texts.T("menu.unavailable.selection"), ToolTip.GetTip(remove) as string ?? string.Empty, StringComparison.Ordinal);
                    Assert.True(close.IsVisible);
                    Assert.False(cancel.IsVisible);
                    Assert.False(confirm.IsVisible);
                }
                finally { if (emptyDialog.IsVisible) emptyDialog.Close(); }
            }
            Dispatcher.UIThread.RunJobs();

            // Part 2: 2 saved ratings -> filtered empty state, confirmation hides Remove/Close, removing row 0 focuses new row 0 in the list.
            FavoriteAssetKey first = new(new ResourceId("4chan", "g", "101"), "alpha-media", "original", new string('a', 64));
            FavoriteAssetKey second = new(new ResourceId("4chan", "g", "102"), "beta-media", "original", new string('b', 64));
            await host.SetMediaRatingAsync(first, 5, BooruComponentDispatcher.Cancellation);
            await host.SetMediaRatingAsync(second, 4, BooruComponentDispatcher.Cancellation);

            using (MediaRatingsManagerDialog dialog = new(host))
            {
                try
                {
                    dialog.Show();
                    dialog.PlatformImpl?.Activated?.Invoke();
                    ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "MediaRatingsList");
                    await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "two saved ratings loaded");
                    dialog.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();

                    WorkspaceEmptyState empty = dialog.GetVisualDescendants().OfType<WorkspaceEmptyState>().Single(control => control.Name == "MediaRatingsEmpty");
                    SearchBox search = dialog.GetVisualDescendants().OfType<SearchBox>().Single(control => control.Name == "MediaRatingsSearch");
                    Border identityCard = dialog.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "MediaRatingsIdentityCard");
                    TextBlock identitySummary = dialog.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaRatingsIdentitySummary");
                    DisclosureButton detailsToggle = dialog.GetVisualDescendants().OfType<DisclosureButton>().Single(control => control.Name == "MediaRatingsIdentityDetailsToggle");
                    TextBox identity = dialog.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "MediaRatingsIdentity");
                    Button remove = dialog.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MediaRatingsRemove");
                    Button confirm = dialog.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MediaRatingsConfirmRemove");
                    WrapPanel actions = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == DialogFooter.ActionsName);
                    Button close = actions.Children.OfType<Button>().Single(button => Equals(button.Content, Texts.T("action.close")));
                    Button cancel = actions.Children.OfType<Button>().Single(button => Equals(button.Content, MediaRatingText.Catalog("media.rating.cancel")));

                    Assert.False(empty.IsVisible);
                    Assert.True(list.IsVisible);
                    Assert.False(identityCard.IsVisible);
                    Assert.False(identity.IsVisible);

                    // Filtered empty state offers a clear button that restores the list.
                    search.Text = "no-such-rating-zzz";
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(empty.IsVisible);
                    Assert.Equal(MediaRatingText.Catalog("media.rating.noMatching"), empty.Sentence!.Text);
                    Button clearSearch = Assert.IsType<Button>(empty.Action);
                    Assert.Equal("MediaRatingsClearSearch", clearSearch.Name);
                    Assert.False(list.IsVisible);
                    clearSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(2, list.ItemCount);
                    Assert.False(empty.IsVisible);
                    Assert.True(list.IsVisible);

                    // Selecting row 0 shows the compact summary (checksum stays under Details) and enables Remove; confirmation hides Remove and Close.
                    list.SelectedIndex = 0;
                    Dispatcher.UIThread.RunJobs();
                    string removedText = list.SelectedItem!.ToString()!;
                    Assert.True(identityCard.IsVisible);
                    Assert.True(identitySummary.IsEffectivelyVisible);
                    Assert.DoesNotContain(first.Sha256, identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                    Assert.False(identity.IsVisible);
                    detailsToggle.IsChecked = true;
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(identity.IsVisible);
                    Assert.Equal(MediaRatingText.Checksum(first), identity.Text);
                    detailsToggle.IsChecked = false;
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(identity.IsVisible);
                    Assert.True(remove.IsEnabled);

                    remove.Command!.Execute(remove.CommandParameter);
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(remove.IsVisible);
                    Assert.False(close.IsVisible);
                    Assert.True(cancel.IsVisible);
                    Assert.True(confirm.IsVisible);
                    Assert.True(identityCard.IsVisible);
                    Assert.Contains(MediaRatingText.Catalog("media.rating.confirmRemove"), identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                    Assert.False(identity.IsVisible);

                    // Confirming removes row 0, selects the neighboring row at index 0, and keeps keyboard focus in the list.
                    confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await BooruTestSupport.WaitAsync(() => list.ItemCount == 1 && !confirm.IsVisible, "rating removed");
                    dialog.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    dialog.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();

                    Assert.True(remove.IsVisible);
                    Assert.True(close.IsVisible);
                    Assert.False(cancel.IsVisible);
                    Assert.Equal(0, list.SelectedIndex);
                    Assert.NotEqual(removedText, list.SelectedItem!.ToString());
                    Assert.True(identityCard.IsVisible);
                    Assert.Contains("beta-media", identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                    Assert.Equal(MediaRatingText.Checksum(second), identity.Text);
                    Assert.True(list.IsKeyboardFocusWithin);
                    Assert.False(search.IsKeyboardFocusWithin);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void MediaRatingsManagerClearsBooruListIdentityAndConfirmationWhenBoundaryRefreshFails() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory temp = new();
            string profile = CreateProfile(temp.Path);
            string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
            WriteContentCeiling(rulesPath, "explicit", 1);

            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);

            BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "41", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
                Rating: BooruPostClaimRating.General, Tags: []), DateTimeOffset.UnixEpoch);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "42", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
                Rating: BooruPostClaimRating.Explicit, Tags: []), DateTimeOffset.UnixEpoch);

            FavoriteAssetKey generalBooru = new(BooruMediaIdentity.Thread("41"), BooruMediaIdentity.MediaIdentifier("41"), "original", new string('a', 64));
            FavoriteAssetKey explicitBooru = new(BooruMediaIdentity.Thread("42"), BooruMediaIdentity.MediaIdentifier("42"), "original", new string('b', 64));
            await host.SetMediaRatingAsync(generalBooru, 5, BooruComponentDispatcher.Cancellation);
            await host.SetMediaRatingAsync(explicitBooru, 4, BooruComponentDispatcher.Cancellation);

            bool failBoundary = false;
            using (MediaRatingsManagerDialog dialog = new(host, () => failBoundary
                ? throw new IOException("Injected Booru boundary read failure")
                : host.ReadLocalMediaBoundary()))
            {
                try
                {
                    dialog.Show();
                    dialog.PlatformImpl?.Activated?.Invoke();
                    ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "MediaRatingsList");
                    await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "two visible Booru ratings loaded");
                    dialog.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();

                    WorkspaceEmptyState empty = dialog.GetVisualDescendants().OfType<WorkspaceEmptyState>().Single(control => control.Name == "MediaRatingsEmpty");
                    SearchBox search = dialog.GetVisualDescendants().OfType<SearchBox>().Single(control => control.Name == "MediaRatingsSearch");
                    Border identityCard = dialog.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "MediaRatingsIdentityCard");
                    TextBlock identitySummary = dialog.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaRatingsIdentitySummary");
                    TextBox identity = dialog.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "MediaRatingsIdentity");
                    TextBlock summary = dialog.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaRatingsSummary");
                    Button remove = dialog.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MediaRatingsRemove");
                    Button confirm = dialog.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MediaRatingsConfirmRemove");
                    WrapPanel actions = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == DialogFooter.ActionsName);
                    Button close = actions.Children.OfType<Button>().Single(button => Equals(button.Content, Texts.T("action.close")));
                    Button cancel = actions.Children.OfType<Button>().Single(button => Equals(button.Content, MediaRatingText.Catalog("media.rating.cancel")));

                    // Start with a visible, selected Booru entry showing its identity summary and an active Remove action.
                    object explicitRow = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("booru-danbooru-42", StringComparison.Ordinal));
                    list.SelectedItem = explicitRow;
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(identityCard.IsVisible);
                    Assert.Contains("booru-danbooru-42", identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                    Assert.False(identity.IsVisible);
                    Assert.Equal(MediaRatingText.Checksum(explicitBooru), identity.Text);
                    Assert.True(remove.IsEnabled);
                    Assert.NotNull(remove.Command);
                    Assert.True(remove.Command.CanExecute(remove.CommandParameter));

                    // Failing the boundary re-read in normal mode must fail closed: clear list and identity and lock row actions.
                    failBoundary = true;
                    dialog.RefreshContentBoundary();
                    (Border errorStrip, TextBlock error) = RenderedError();

                    Assert.Equal(0, list.ItemCount);
                    Assert.Null(list.SelectedItem);
                    Assert.False(list.IsEnabled);
                    Assert.False(search.IsEnabled);
                    Assert.False(identityCard.IsVisible);
                    Assert.Equal(string.Empty, identitySummary.Text);
                    Assert.False(identity.IsVisible);
                    Assert.Equal(string.Empty, identity.Text);
                    Assert.False(empty.IsVisible);
                    Assert.False(summary.IsVisible);
                    VerifyDiagnostic(errorStrip, error);
                    Assert.True(remove.IsVisible);
                    Assert.False(remove.IsEnabled);
                    Assert.False(remove.Command.CanExecute(remove.CommandParameter));
                    Assert.True(ToolTip.GetShowOnDisabled(remove));
                    Assert.Contains(MediaRatingText.Catalog("media.rating.error.load"), ToolTip.GetTip(remove) as string ?? string.Empty, StringComparison.Ordinal);
                    Assert.False(confirm.IsVisible);
                    Assert.False(confirm.IsEnabled);
                    Assert.False(cancel.IsVisible);
                    Assert.True(close.IsVisible);

                    // Searching or invoking Remove while unloaded must not restore stale entries or reopen confirmation.
                    search.Text = "booru";
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(0, list.ItemCount);
                    Assert.False(empty.IsVisible);
                    search.Text = string.Empty;
                    Dispatcher.UIThread.RunJobs();
                    remove.Command.Execute(remove.CommandParameter);
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(confirm.IsVisible);
                    Assert.False(identityCard.IsVisible);
                    Assert.False(identity.IsVisible);

                    // A successful reload unlocks the list and actions again, then open confirmation for the Booru entry.
                    failBoundary = false;
                    Button retry = Assert.Single(errorStrip.GetVisualDescendants().OfType<Button>(), control => control.Name == "MediaRatingsReload");
                    ContextGestures.KeyStroke(retry, Key.Space, PhysicalKey.Space);
                    ContextGestures.Settle(dialog);

                    Assert.Equal(string.Empty, error.Text);
                    Assert.False(errorStrip.IsEffectivelyVisible);
                    Assert.True(list.IsEnabled);
                    Assert.True(search.IsEnabled);
                    Assert.Equal(2, list.ItemCount);
                    Assert.Same(search, dialog.FocusManager?.GetFocusedElement());

                    explicitRow = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("booru-danbooru-42", StringComparison.Ordinal));
                    list.SelectedItem = explicitRow;
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(remove.IsEnabled);
                    remove.Command.Execute(remove.CommandParameter);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(confirm.IsVisible);
                    Assert.True(confirm.IsEnabled);
                    Assert.True(cancel.IsVisible);
                    Assert.False(remove.IsVisible);
                    Assert.False(close.IsVisible);
                    Assert.True(identityCard.IsVisible);
                    Assert.Contains("booru-danbooru-42", identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                    Assert.Equal(MediaRatingText.Checksum(explicitBooru), identity.Text);

                    // Failing the boundary re-read during an open deletion confirmation must dismiss it, clear list/identity, and lock actions.
                    failBoundary = true;
                    dialog.RefreshContentBoundary();
                    (errorStrip, error) = RenderedError();

                    Assert.False(confirm.IsVisible);
                    Assert.False(confirm.IsEnabled);
                    Assert.False(cancel.IsVisible);
                    Assert.True(remove.IsVisible);
                    Assert.False(remove.IsEnabled);
                    Assert.False(remove.Command.CanExecute(remove.CommandParameter));
                    Assert.True(close.IsVisible);
                    Assert.Equal(0, list.ItemCount);
                    Assert.Null(list.SelectedItem);
                    Assert.False(list.IsEnabled);
                    Assert.False(search.IsEnabled);
                    Assert.False(identityCard.IsVisible);
                    Assert.Equal(string.Empty, identitySummary.Text);
                    Assert.False(identity.IsVisible);
                    Assert.Equal(string.Empty, identity.Text);
                    Assert.False(empty.IsVisible);
                    Assert.False(summary.IsVisible);
                    VerifyDiagnostic(errorStrip, error);

                    // Raising Click on the dismissed confirmation button must not remove any saved rating.
                    confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(2, host.GetMediaRatings().Count);

                    // Recovering after the boundary drops to general clears the error and lists only the allowed Booru entry.
                    WriteContentCeiling(rulesPath, "general", 2);
                    failBoundary = false;
                    dialog.RefreshContentBoundary();
                    ContextGestures.Settle(dialog);

                    Assert.Equal(string.Empty, error.Text);
                    Assert.False(errorStrip.IsEffectivelyVisible);
                    Assert.True(list.IsEnabled);
                    Assert.True(search.IsEnabled);
                    Assert.Equal(1, list.ItemCount);
                    Assert.Contains("booru-danbooru-41", list.Items.Cast<object>().Single().ToString()!, StringComparison.Ordinal);
                    list.SelectedIndex = 0;
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(identityCard.IsVisible);
                    Assert.Contains("booru-danbooru-41", identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                    Assert.True(remove.IsEnabled);
                    Assert.True(remove.Command.CanExecute(remove.CommandParameter));

                    (Border Strip, TextBlock Message) RenderedError()
                    {
                        ContextGestures.Settle(dialog);
                        Border strip = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(),
                            control => control.Name == DialogFrame.ErrorStripName);
                        TextBlock message = Assert.Single(strip.GetVisualDescendants().OfType<TextBlock>(),
                            control => control.Name == "MediaRatingsError");
                        Assert.True(message.IsEffectivelyVisible);
                        Assert.True(message.Bounds.Width > 0 && message.Bounds.Height > 0);
                        return (strip, message);
                    }

                    void VerifyDiagnostic(Border strip, TextBlock message)
                    {
                        const string raw = "IOException: Injected Booru boundary read failure";
                        Assert.Equal(Texts.T("media.rating.error.load") + " " + Texts.T("dialog.error.fileAccess"), message.Text);
                        ToggleButton disclosure = Assert.Single(strip.GetVisualDescendants().OfType<ToggleButton>(),
                            toggle => toggle.Name == "DialogErrorDetails");
                        Assert.False(disclosure.IsChecked ?? false);
                        ContextGestures.KeyStroke(disclosure, Key.Space, PhysicalKey.Space);
                        Assert.True(disclosure.IsChecked ?? false);
                        TextBlock diagnostic = Assert.Single(strip.GetVisualDescendants().OfType<TextBlock>(),
                            control => control.Name == "DialogErrorDiagnostic");
                        Assert.True(diagnostic.IsEffectivelyVisible);
                        Assert.Equal(raw, diagnostic.Text);
                        string previous = Texts.Language;
                        Texts.SetLanguage(previous == "de" ? "en" : "de");
                        ContextGestures.Settle(dialog);
                        Assert.True(disclosure.IsChecked ?? false);
                        Assert.Same(disclosure, dialog.FocusManager?.GetFocusedElement());
                        Assert.Equal(Texts.T("action.details"), AutomationProperties.GetName(disclosure));
                        Assert.Equal(Texts.T("media.rating.error.load") + " " + Texts.T("dialog.error.fileAccess"), message.Text);
                        Assert.Equal(raw, diagnostic.Text);
                        Texts.SetLanguage(previous);
                        ContextGestures.KeyStroke(disclosure, Key.Space, PhysicalKey.Space);
                        Assert.False(disclosure.IsChecked ?? false);
                        Assert.Null(diagnostic.Text);
                    }
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    private static void WriteContentCeiling(string rulesPath, string maximum, long revision) =>
        File.WriteAllText(rulesPath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision,
            settings = new { maximumRating = maximum, globalBlacklist = "", sourceBlacklists = Array.Empty<string>() }
        }));

    private static string CreateProfile(string root)
    {
        string profile = Path.Combine(root, "profile");
        Directory.CreateDirectory(profile);
        new Config
        {
            DownloadPath = Path.Combine(root, "downloads"),
            DownloadsPaused = true,
            SaveUrlsOnExit = false,
            AutomaticUpdateChecks = false,
            MinimumFreeSpaceGiB = 0
        }.SaveConfig(profile);
        return profile;
    }
}
