using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
