using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ReaderGroupsDialogInteractionTests
{
    [Fact]
    public void EmptyEditorAndInlineActionsPreserveReadingOrderAndSearchAcrossLanguageChanges() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        string previous = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            ResourceId[] threads = Enumerable.Range(1, 4).Select(Id).ToArray();
            await SeedArchiveAsync(fixture.Path, threads);
            await using DesktopSessionHost host = new(fixture.Path, Array.Empty<IImageBoard>());
            await host.StartAsync();

            ReaderGroupsDialog dialog = new(host);
            try
            {
                dialog.Show();
                dialog.PlatformImpl?.Activated?.Invoke();
                WorkspaceEmptyState empty = dialog.FindControl<WorkspaceEmptyState>("GroupEmptyState")!;
                ScrollViewer editor = dialog.FindControl<ScrollViewer>("GroupEditorScroll")!;
                await BooruTestSupport.WaitAsync(() => dialog.CanExecute("reader-groups.create") && empty.IsEffectivelyVisible, "empty reader group editor");
                Settle(dialog);
                Button create = Assert.IsType<Button>(empty.Action);
                Assert.Equal("GroupEmptyCreate", create.Name);
                Assert.Same(create, dialog.FocusManager?.GetFocusedElement());
                Assert.Equal(Texts.T("readerGroups.empty.title"), empty.Title);
                Assert.False(editor.IsVisible);

                Texts.SetLanguage("de");
                Settle(dialog);
                Assert.Equal(Texts.T("readerGroups.empty.title"), empty.Title);
                Assert.Equal(Texts.T("readerGroups.empty.text"), empty.Sentence!.Text);
                Assert.Equal(Texts.T("command.reader-groups.create"), AutomationProperties.GetName(create));
                ContextGestures.Click(create);
                TextBox name = dialog.FindControl<TextBox>("GroupName")!;
                Assert.False(empty.IsVisible);
                Assert.True(editor.IsEffectivelyVisible);
                await BooruTestSupport.WaitAsync(() => ReferenceEquals(name, dialog.FocusManager?.GetFocusedElement()), "the new group's name field to receive focus");
                Assert.Equal(Texts.T("readerGroups.nameAccessible"), name.PlaceholderText);
                Assert.Equal(Texts.T("readerGroups.nameRequired"), dialog.FindControl<TextBlock>("GroupNameError")!.Text);
                Assert.Equal(Texts.T("readerGroups.unsaved"), dialog.FindControl<TextBlock>("GroupMessage")!.Text);
                WorkspaceEmptyState membersEmpty = dialog.FindControl<WorkspaceEmptyState>("GroupMembersEmpty")!;
                Assert.True(membersEmpty.IsEffectivelyVisible);

                name.Text = "Fixture group";
                TextBox search = dialog.FindControl<TextBox>("GroupSearch")!;
                ListBox candidates = dialog.FindControl<ListBox>("GroupCandidates")!;
                ListBox members = dialog.FindControl<ListBox>("GroupMembers")!;
                search.Text = "no matching fixture";
                await BooruTestSupport.WaitAsync(() => dialog.FindControl<TextBlock>("GroupSearchStatus")!.Text ==
                    Texts.T("readerGroups.search.none"), "no local thread matches");
                search.Text = "Fixture thread";
                await BooruTestSupport.WaitAsync(() => candidates.ItemCount == 4, "four local threads");
                Settle(dialog);

                Button addOne = RowButton(candidates, 1, "GroupCandidateAdd");
                var searchResults = candidates.ItemsSource;
                Assert.Equal(Texts.T("readerGroups.candidate.add") + ": Fixture thread 2", AutomationProperties.GetName(addOne));
                Control plus = addOne.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "GroupCandidatePlus");
                Control check = addOne.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "GroupCandidateCheck");
                Assert.True(plus.IsEffectivelyVisible);
                Assert.False(check.IsEffectivelyVisible);
                Assert.True(addOne.Focus());
                Click(addOne);
                Settle(dialog);
                Assert.False(membersEmpty.IsVisible);
                Assert.Equal(new[] { threads[1] }, MemberIds(members));
                Assert.Same(searchResults, candidates.ItemsSource);
                Assert.Same(candidates.ContainerFromIndex(1), dialog.FocusManager?.GetFocusedElement());
                Assert.Equal("Fixture thread", search.Text);
                Assert.False(addOne.IsEffectivelyEnabled);
                Assert.False(plus.IsEffectivelyVisible);
                Assert.True(check.IsEffectivelyVisible);
                Assert.Equal(Texts.T("readerGroups.candidate.added") + ": Fixture thread 2", AutomationProperties.GetName(addOne));
                Assert.Equal(Texts.Count("readerGroups.added", 1), dialog.FindControl<TextBlock>("GroupMessage")!.Text);

                Button batch = ButtonIn(dialog, "GroupCommand_add_members");
                Assert.False(batch.IsVisible);
                candidates.SelectedItems!.Add(candidates.Items[3]);
                Assert.False(batch.IsVisible);
                candidates.SelectedItems.Add(candidates.Items[0]);
                Assert.True(batch.IsVisible);

                var groups = dialog.FindControl<ListBox>("Groups")!;
                var groupRows = groups.ItemsSource;
                var memberRows = members.ItemsSource;
                var upText = AutomationProperties.GetName(RowButton(members, 0, "GroupMemberUp"));
                Texts.SetLanguage("en");
                Settle(dialog);
                Assert.Same(groupRows, groups.ItemsSource);
                Assert.Same(memberRows, members.ItemsSource);
                Assert.Same(searchResults, candidates.ItemsSource);
                Assert.Equal(2, candidates.SelectedItems.Count);
                Assert.Equal(Texts.T("readerGroups.members.empty.title"), membersEmpty.Title);
                Assert.Equal(Texts.T("readerGroups.search.placeholder"), search.PlaceholderText);
                Assert.Equal(Texts.T("readerGroups.candidate.added") + ": Fixture thread 2", AutomationProperties.GetName(addOne));
                Assert.Equal(Texts.T("command.reader-groups.move-up") + ": Fixture thread 2",
                    AutomationProperties.GetName(RowButton(members, 0, "GroupMemberUp")));
                Assert.NotEqual(upText, AutomationProperties.GetName(RowButton(members, 0, "GroupMemberUp")));

                ContextGestures.Click(batch);
                Settle(dialog);
                Assert.Equal(new[] { threads[1], threads[3], threads[0] }, MemberIds(members));
                // Each action owns its row even with a different row selected.
                members.SelectedIndex = 0;
                Click(RowButton(members, 1, "GroupMemberUp"));
                Settle(dialog);
                Assert.Equal(new[] { threads[3], threads[1], threads[0] }, MemberIds(members));
                Assert.Equal(threads[3], Assert.IsType<ReaderGroupsDialog.MemberRow>(members.SelectedItem).Item.Id);
                Click(RowButton(members, 1, "GroupMemberRemove"));
                Settle(dialog);
                Assert.Equal(new[] { threads[3], threads[0] }, MemberIds(members));
                Assert.Equal(threads[0], Assert.IsType<ReaderGroupsDialog.MemberRow>(members.SelectedItem).Item.Id);

                Control grip = members.ContainerFromIndex(1)!.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "GroupMemberGrip");
                Point target = members.ContainerFromIndex(0)!.TranslatePoint(new Point(8, 2), dialog)!.Value;
                ContextGestures.Press(grip, MouseButton.Left);
                dialog.MouseMove(target, RawInputModifiers.LeftMouseButton);
                dialog.MouseUp(target, MouseButton.Left);
                Settle(dialog);
                Assert.Equal(new[] { threads[0], threads[3] }, MemberIds(members));
                Assert.Equal(threads[0], Assert.IsType<ReaderGroupsDialog.MemberRow>(members.SelectedItem).Item.Id);
                ContextGestures.KeyStroke(TabToSelectedMember(dialog, name, members), Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
                Assert.Equal(new[] { threads[3], threads[0] }, MemberIds(members));
                Assert.Equal(threads[0], Assert.IsType<ReaderGroupsDialog.MemberRow>(members.SelectedItem).Item.Id);
                ContextGestures.KeyStroke(TabToSelectedMember(dialog, name, members), Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
                Assert.Equal(new[] { threads[0], threads[3] }, MemberIds(members));
                Assert.Equal(threads[0], Assert.IsType<ReaderGroupsDialog.MemberRow>(members.SelectedItem).Item.Id);
                Assert.Equal(Texts.T("readerGroups.unsaved"), dialog.FindControl<TextBlock>("GroupMessage")!.Text);

                await dialog.ExecuteCommandAsync("reader-groups.save");
                Assert.Equal(new[] { threads[0], threads[3] }, (await host.LoadReaderGroupsAsync()).Snapshot!.Groups[0].Members);
            }
            finally { await CloseAsync(dialog); }
        }
        finally { Texts.Initialize(); Texts.SetLanguage(previous); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddCandidateRespectsBothMembershipLimits(bool totalLimit) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        await SeedArchiveAsync(fixture.Path, [Id(1)]);
        await using DesktopSessionHost host = new(fixture.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        int max = ReaderGroupsValidation.MaximumMembers;
        int total = ReaderGroupsValidation.MaximumMemberships;
        ReaderGroup Group(int count) => new(Guid.NewGuid(), "Fixture group", Enumerable.Range(10, count).Select(Id).ToArray());
        List<ReaderGroup> groups = [Group(totalLimit ? 1 : max)];
        if (totalLimit)
            for (int remaining = total - 1; remaining > 0; remaining -= max) groups.Add(Group(Math.Min(remaining, max)));
        await host.SaveReaderGroupsAsync(new(1, 0, groups), 0);

        ReaderGroupsDialog dialog = new(host);
        try
        {
            dialog.Show();
            ListBox candidates = dialog.FindControl<ListBox>("GroupCandidates")!;
            await BooruTestSupport.WaitAsync(() => dialog.CanExecute("reader-groups.read") && candidates.ItemCount == 1, "candidate in full group");
            Settle(dialog);
            Button add = RowButton(candidates, 0, "GroupCandidateAdd");
            Assert.False(add.IsEffectivelyEnabled);
            candidates.SelectedIndex = 0;
            Assert.False(dialog.CanExecute("reader-groups.add-members"));
            Click(add); // A queued click must still recheck both limits.
            ListBox members = dialog.FindControl<ListBox>("GroupMembers")!;
            Assert.Equal(groups[0].Members.ToArray(), MemberIds(members));
            Assert.False(dialog.CanExecute("reader-groups.save"));
        }
        finally { await CloseAsync(dialog); }
    });

    [Fact]
    public void CappedAutoRowGridCapsMembersAtMostHalfOfRemainingHeight()
    {
        Assert.True(double.IsPositiveInfinity(CappedAutoRowGrid.ComputeCap(double.PositiveInfinity, 180, 0.5)));
        Assert.Equal(129, CappedAutoRowGrid.ComputeCap(445, 187, 0.5));
        Assert.Equal(173, CappedAutoRowGrid.ComputeCap(511, 165, 0.5));
        Assert.Equal(0, CappedAutoRowGrid.ComputeCap(150, 200, 0.5));
    }

    [Fact]
    public void EmptyStateHidesSidebarCreateActionAndFitsAtMinimumSizeInGerman() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        string previous = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("de");
        try
        {
            new Config { DownloadPath = Path.Combine(fixture.Path, "downloads"), DownloadsPaused = true, SaveUrlsOnExit = false,
                AutomaticUpdateChecks = false, MinimumFreeSpaceGiB = 0 }.SaveConfig(fixture.Path);
            await using DesktopSessionHost host = new(fixture.Path, Array.Empty<IImageBoard>());
            await host.StartAsync();

            ReaderGroupsDialog dialog = new(host);
            try
            {
                dialog.Show();
                dialog.PlatformImpl?.Activated?.Invoke();
                WorkspaceEmptyState empty = dialog.FindControl<WorkspaceEmptyState>("GroupEmptyState")!;
                Border listCard = dialog.FindControl<Border>("GroupListCard")!;
                Border footer = dialog.FindControl<Border>("DialogFrameFooter")!;
                await BooruTestSupport.WaitAsync(() => dialog.CanExecute("reader-groups.create") && empty.IsEffectivelyVisible, "empty reader groups dialog");
                Resize(dialog, WorkspaceMetrics.DialogPreferredSize(DialogSize.L));

                Button emptyCreate = Assert.IsType<Button>(empty.Action);
                Button sidebarCreate = ButtonIn(dialog, "GroupCommand_create");
                Assert.Equal("GroupEmptyCreate", emptyCreate.Name);
                Assert.Same(emptyCreate, dialog.FocusManager?.GetFocusedElement());
                Assert.False(listCard.IsVisible);
                Assert.False(sidebarCreate.IsVisible);
                Assert.False(sidebarCreate.IsEffectivelyVisible);
                Button[] visibleCreates = dialog.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Name is "GroupCommand_create" or "GroupEmptyCreate").ToArray();
                Assert.Same(emptyCreate, Assert.Single(visibleCreates));

                // At minimum size (480x400), the single empty-state button stays fully above the footer.
                Resize(dialog, WorkspaceMetrics.DialogMinimumSize(DialogSize.L));
                Assert.False(listCard.IsVisible);
                Assert.False(sidebarCreate.IsEffectivelyVisible);
                Point createPos = Assert.IsType<Point>(emptyCreate.TranslatePoint(default, dialog));
                Point footerPos = Assert.IsType<Point>(footer.TranslatePoint(default, dialog));
                Assert.True(createPos.Y >= 0);
                Assert.True(createPos.Y + emptyCreate.Bounds.Height <= footerPos.Y + 0.5,
                    $"Empty-state create button bottom ({createPos.Y + emptyCreate.Bounds.Height:0.##}) clipped at footer ({footerPos.Y:0.##}).");

                // Creating the first group brings back the sidebar card and its create button.
                ContextGestures.Click(emptyCreate);
                Settle(dialog);
                Assert.False(empty.IsVisible);
                Assert.True(listCard.IsVisible);
                Assert.True(sidebarCreate.IsVisible);
                Assert.True(sidebarCreate.IsEffectivelyVisible);
            }
            finally { await CloseAsync(dialog); }
        }
        finally { Texts.Initialize(); Texts.SetLanguage(previous); }
    });

    [Fact]
    public void MembersLayoutCentersSingleLineTitlesFitsStatusBadgesAndKeepsCandidatesVisible() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        string previous = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("de");
        try
        {
            // Reactive HasSubtitle property: false when Title already shows ThreadId, true once a title arrives.
            ReaderGroupsDialog.MemberRow previewRow = new(new ReaderGroupCandidate(Id(1), "", false));
            previewRow.Refresh();
            Assert.False(previewRow.HasSubtitle);
            List<string?> changed = new();
            previewRow.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            previewRow.Refresh(new ReaderGroupCandidate(Id(1), "Fixture thread 1", true));
            Assert.True(previewRow.HasSubtitle);
            Assert.Contains(nameof(ReaderGroupsDialog.MemberRow.HasSubtitle), changed);
            Assert.Equal("local/b/1", previewRow.Subtitle);

            ResourceId[] localThreads = Enumerable.Range(1, 3).Select(Id).ToArray();
            await SeedArchiveAsync(fixture.Path, localThreads);
            await using DesktopSessionHost host = new(fixture.Path, Array.Empty<IImageBoard>());
            await host.StartAsync();

            ReaderGroup small = new(Guid.NewGuid(), "Kleine Gruppe", [Id(91), Id(92)]);
            ReaderGroup large = new(Guid.NewGuid(), "Große Gruppe", Enumerable.Range(81, 10).Select(Id).ToArray());
            await host.SaveReaderGroupsAsync(new(1, 0, [small, large]), 0, BooruComponentDispatcher.Cancellation);

            ReaderGroupsDialog dialog = new(host);
            try
            {
                dialog.Show();
                dialog.PlatformImpl?.Activated?.Invoke();
                ListBox groups = dialog.FindControl<ListBox>("Groups")!;
                ListBox members = dialog.FindControl<ListBox>("GroupMembers")!;
                Grid membersHost = dialog.FindControl<Grid>("GroupMembersHost")!;
                ListBox candidates = dialog.FindControl<ListBox>("GroupCandidates")!;
                ScrollViewer editor = dialog.FindControl<ScrollViewer>("GroupEditorScroll")!;
                Border footer = dialog.FindControl<Border>("DialogFrameFooter")!;

                await BooruTestSupport.WaitAsync(
                    () => dialog.CanExecute("reader-groups.read") && groups.ItemCount == 2 && members.ItemCount == 2 && candidates.ItemCount == 3,
                    "loaded reader groups and candidates");
                Resize(dialog, WorkspaceMetrics.DialogPreferredSize(DialogSize.L));

                // With 2 members, the Auto members host yields space so all 3 candidates fit without clipping.
                Assert.True(membersHost.Bounds.Height < candidates.Bounds.Height,
                    $"Expected 2-member host ({membersHost.Bounds.Height:0.##}) to be shorter than candidates ({candidates.Bounds.Height:0.##}).");
                ListBoxItem thirdCandidate = Assert.IsType<ListBoxItem>(candidates.ContainerFromIndex(2));
                Point thirdPos = Assert.IsType<Point>(thirdCandidate.TranslatePoint(default, candidates));
                Assert.True(thirdPos.Y + thirdCandidate.Bounds.Height <= candidates.Bounds.Height + 1,
                    $"Third candidate bottom ({thirdPos.Y + thirdCandidate.Bounds.Height:0.##}) clipped in candidates ({candidates.Bounds.Height:0.##}).");
                StackPanel thirdThread = thirdCandidate.GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                    panel.Children.Count == 2 && panel.Children[0] is TextBlock && panel.Children[1] is TextBlock);
                ReaderGroupsDialog.MemberRow thirdRow = Assert.IsType<ReaderGroupsDialog.MemberRow>(candidates.Items[2]);
                Assert.True(((TextBlock)thirdThread.Children[1]).IsVisible);
                Assert.Equal(thirdRow.ThreadId, ((TextBlock)thirdThread.Children[1]).Text);

                // Single-line member row centers its title and shows the shorter status in full.
                ListBoxItem firstMember = Assert.IsType<ListBoxItem>(members.ContainerFromIndex(0));
                TextBlock position = firstMember.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("tnum"));
                StackPanel thread = firstMember.GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                    !panel.Classes.Contains("list-row-actions") && panel.Children.Count == 2
                    && panel.Children[0] is TextBlock && panel.Children[1] is TextBlock);
                TextBlock title = (TextBlock)thread.Children[0];
                TextBlock subtitle = (TextBlock)thread.Children[1];
                Border pill = firstMember.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("status-pill"));
                TextBlock badgeText = Assert.IsType<TextBlock>(pill.Child);

                Assert.False(subtitle.IsVisible);
                double titleCenter = Assert.IsType<Point>(title.TranslatePoint(new Point(0, title.Bounds.Height / 2), firstMember)).Y;
                double positionCenter = Assert.IsType<Point>(position.TranslatePoint(new Point(0, position.Bounds.Height / 2), firstMember)).Y;
                Assert.True(Math.Abs(titleCenter - positionCenter) <= 2.5,
                    $"Member title center ({titleCenter:0.##}) misaligned with row index center ({positionCenter:0.##}).");

                foreach (string language in new[] { "de", "ru", "fr" })
                {
                    Texts.SetLanguage(language);
                    Settle(dialog);
                    Assert.Equal(Texts.T("readerGroups.unavailableLocally"), badgeText.Text);
                    Assert.DoesNotContain(badgeText.TextLayout.TextLines, line => line.HasCollapsed);
                    Assert.InRange(badgeText.TextLayout.WidthIncludingTrailingWhitespace, 1, badgeText.Bounds.Width + 1);
                }
                Texts.SetLanguage("de");
                Settle(dialog);

                // The long localized status must yield width to the thread label and row actions in both layouts.
                Texts.SetLanguage("es");
                Settle(dialog);
                ReaderGroupsDialog.MemberRow watched = Assert.IsType<ReaderGroupsDialog.MemberRow>(members.Items[0]);
                watched.Refresh(watched.Item with { Watched = true });
                members.SelectedIndex = 0;
                foreach (Size size in new[] { new Size(680, 640), WorkspaceMetrics.DialogMinimumSize(DialogSize.L) })
                {
                    Resize(dialog, size);
                    ListBoxItem member = Assert.IsType<ListBoxItem>(members.ContainerFromIndex(0));
                    Border status = Assert.Single(member.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("status-pill"));
                    TextBlock statusText = Assert.IsType<TextBlock>(status.Child);
                    Assert.Equal(Texts.T("readerGroups.watchedNoPosts"), statusText.Text);
                    Assert.Equal(statusText.Text, ToolTip.GetTip(status));
                    Assert.InRange(status.Bounds.Width, 1, 180);
                    Assert.Equal(Avalonia.Media.TextWrapping.Wrap, statusText.TextWrapping);
                    Assert.DoesNotContain(statusText.TextLayout.TextLines, line => line.HasCollapsed);
                    Assert.InRange(statusText.TextLayout.TextLines.Count, 1, 2);
                    Assert.True(statusText.TextLayout.Height <= statusText.Bounds.Height);

                    Grid memberLayout = Assert.IsType<Grid>(status.Parent);
                    Assert.True(memberLayout.Children[2].Bounds.Width > 0);
                    Button remove = ButtonIn(member, "GroupMemberRemove");
                    Point removeInList = Assert.IsType<Point>(remove.TranslatePoint(default, members));
                    Assert.True(remove.IsEnabled && remove.Bounds.Width > 0);
                    Assert.InRange(removeInList.X + remove.Bounds.Width, 1, members.Bounds.Width + 1);
                }
                Texts.SetLanguage("de");
                Resize(dialog, WorkspaceMetrics.DialogPreferredSize(DialogSize.L));

                // A 10-member group caps GroupMembersHost at half of the combined list height, keeping candidates usable.
                groups.SelectedIndex = 1;
                await BooruTestSupport.WaitAsync(() => members.ItemCount == 10, "switched to ten-member group");
                Settle(dialog);
                double combined = membersHost.Bounds.Height + candidates.Bounds.Height;
                Assert.True(membersHost.Bounds.Height <= combined * 0.5 + 2,
                    $"Members host ({membersHost.Bounds.Height:0.##}) exceeded half of combined list height ({combined:0.##}).");
                Assert.True(candidates.Bounds.Height >= 96,
                    $"Candidates list ({candidates.Bounds.Height:0.##}) shrank below minimum usable height.");

                // At minimum size (480x400), the editor scrolls cleanly, candidates keep usable height, and Escape still dismisses candidates first.
                Resize(dialog, WorkspaceMetrics.DialogMinimumSize(DialogSize.L));
                Assert.Equal(ScrollBarVisibility.Auto, editor.VerticalScrollBarVisibility);
                Assert.True(candidates.Bounds.Height >= 96);
                Point footerPos = Assert.IsType<Point>(footer.TranslatePoint(default, dialog));
                Assert.True(footerPos.Y + footer.Bounds.Height <= dialog.Bounds.Height + 0.5);

                KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                dialog.RaiseEvent(escape);
                Settle(dialog);
                Assert.True(escape.Handled);
                Assert.False(candidates.IsVisible);
                Assert.True(dialog.IsVisible);
            }
            finally { await CloseAsync(dialog); }
        }
        finally { Texts.Initialize(); Texts.SetLanguage(previous); }
    });

    private static ResourceId Id(int value) => new("local", "b", value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static async Task SeedArchiveAsync(string profile, IEnumerable<ResourceId> threads)
    {
        new Config { DownloadPath = Path.Combine(profile, "downloads"), DownloadsPaused = true, SaveUrlsOnExit = false,
            AutomaticUpdateChecks = false, MinimumFreeSpaceGiB = 0 }.SaveConfig(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        foreach (ResourceId id in threads)
            await catalog.CaptureAsync(new(id, "https://example.test/b/thread/" + id.Thread, "Fixture thread " + id.Thread,
                ThreadSourceState.Archived, DateTimeOffset.UtcNow, profile,
                [new CapturedPost(id.Thread!, 0, PostFieldPresence.Html, Html: "Saved local post")]));
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Resize(Window window, Size size)
    {
        window.PlatformImpl!.Resize(size, WindowResizeReason.User);
        Settle(window);
    }

    private static Button ButtonIn(Control root, string name) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => button.Name == name);

    private static Button RowButton(ListBox list, int index, string name)
    {
        list.ScrollIntoView(index);
        list.UpdateLayout();
        return ButtonIn(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index)), name);
    }

    private static ListBoxItem TabToSelectedMember(Window dialog, TextBox name, ListBox members)
    {
        int index = members.SelectedIndex;
        Assert.True(index >= 0);
        members.ScrollIntoView(index);
        ContextGestures.Settle(dialog);
        ListBoxItem row = Assert.IsType<ListBoxItem>(members.ContainerFromIndex(index));
        Assert.True(row.IsEffectivelyVisible);
        Assert.True(row.Bounds.Width > 0 && row.Bounds.Height > 0);
        if (row.IsFocused) return row;

        Assert.True(name.Focus(NavigationMethod.Tab));
        HashSet<IInputElement?> visited = [];
        while (!row.IsFocused && visited.Add(dialog.FocusManager?.GetFocusedElement()))
        {
            dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            dialog.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            ContextGestures.Settle(dialog);
            row = Assert.IsType<ListBoxItem>(members.ContainerFromIndex(index));
        }
        Assert.Same(row, dialog.FocusManager?.GetFocusedElement());
        return row;
    }

    private static ResourceId[] MemberIds(ListBox list) =>
        list.Items.OfType<ReaderGroupsDialog.MemberRow>().Select(row => row.Item.Id).ToArray();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task CloseAsync(ReaderGroupsDialog dialog)
    {
        if (!dialog.IsVisible) return;
        dialog.Close();
        await BooruTestSupport.WaitAsync(() => !dialog.IsVisible || dialog.OwnedWindows.Any(window => window.IsVisible), "close reader groups");
        foreach (Window prompt in dialog.OwnedWindows.Where(window => window.IsVisible).ToArray()) prompt.Close(true);
        await BooruTestSupport.WaitAsync(() => !dialog.IsVisible, "closed reader groups");
    }
}
