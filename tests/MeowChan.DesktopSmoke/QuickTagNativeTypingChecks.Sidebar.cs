using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Tags;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

internal static partial class QuickTagNativeTypingChecks
{
    private static async Task RecordSidebarCheckAsync(List<Case> cases, string surface, Func<Task> check)
    {
        try { await check(); }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException)
        {
            Console.WriteLine("SMOKE sidebar failure: " + error);
            cases.Add(Fail(surface, "sidebar", "picture", error.Message));
        }
    }

    private static async Task GallerySidebarSegmentsAsync(MainWindow window, GalleryViewer viewer, MediaNativeInput input)
    {
        await input.ChordAsync('p', MediaNativeInput.ShiftLeft);
        GallerySidePanel panel = viewer.SidePanel;
        await Program.WaitUntilAsync(() => panel.IsEffectivelyVisible && panel.Segment == GallerySidePanelSegment.Post);
        panel.PostButton.Focus();
        await input.KeyAsync(MediaNativeInput.Right);
        Check(panel.Segment == GallerySidePanelSegment.Tags && viewer.IsTagPanelOpen && panel.TagsButton.IsFocused,
            "Right on the Post segment did not focus and select Tags.");
        GalleryEntry entry = viewer.CurrentEntry!;
        MediaTagSubject subject = MediaTagSubjects.Of(entry)!;
        viewer.Marks!.Mark(subject, entry);
        string language = Texts.Language;
        try
        {
            Texts.SetLanguage(language == "de" ? "en" : "de");
            await Settle(window);
            string marked = (string)ToolTip.GetTip(panel.Position)!;
            Check(panel.Position.Classes.Contains("marked"), "The Tags pill lost the mark after a language change.");
            await input.KeyAsync(MediaNativeInput.Left);
            Check(panel.Segment == GallerySidePanelSegment.Post && !viewer.IsTagPanelOpen && panel.PostButton.IsFocused,
                "Left on the Tags segment did not focus and select Post.");
            Check(Equals(marked, ToolTip.GetTip(panel.Position)) && Avalonia.Automation.AutomationProperties.GetName(panel.Position) == marked,
                "Switching to Post changed the marked position or its accessible name.");
            await input.KeyAsync(MediaNativeInput.Escape);
            await Program.WaitUntilAsync(() => !panel.IsEffectivelyVisible);
            Check(viewer.IsKeyboardFocusWithin && !panel.IsKeyboardFocusWithin, "Escape did not return focus to the gallery.");
            Console.WriteLine("SMOKE gallery sidebar: real Left/Right/Escape, marked position across segments and language refresh.");
        }
        finally
        {
            viewer.Marks.Unmark(subject);
            Texts.SetLanguage(language);
        }
    }

    private static Button EditTags(ReaderMediaSidebar sidebar)
    {
        if (sidebar.InfoToggle.IsChecked != true) sidebar.InfoToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        sidebar.UpdateLayout();
        return sidebar.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "ReaderMediaSidebarEditTags");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static async Task WriteSidebarTagAsync(MainWindow window, MediaNativeInput input, Button origin, Control focusReturn,
        MediaTagSubject prior, MediaTagSubject visible, string tag)
    {
        await Program.WaitUntilAsync(() => QuickTagPopover.Current is { IsOpen: true, Surface.Input.IsKeyboardFocusWithin: true });
        QuickTagPopover popover = QuickTagPopover.Current!;
        QuickTagSurface editor = popover.Surface!;
        Check(ReferenceEquals(popover.Anchor, origin), "The sidebar shortcut did not use the Edit tags anchor.");
        editor.Input.Text = tag;
        editor.Input.Dismiss();
        await input.KeyAsync(MediaNativeInput.Enter);
        await Program.WaitUntilAsync(() => window.SessionHost.GetPublishedPrivateTagSnapshot().Snapshot!
            .TagsOf(visible).Any(definition => definition.Name.Display == tag),
            () => $"Enter did not tag the visible medium (draft '{editor.Input.Text}', status {editor.Session.Status}).");
        var snapshot = window.SessionHost.GetPublishedPrivateTagSnapshot().Snapshot!;
        TagId tagId = snapshot.Tags.Single(definition => definition.Name.Display == tag).Id;
        PrivateMediaTagTarget target = ((MediaTagSubject.Bound)visible).Target;
        Check(snapshot.MediaAssignments.Where(assignment => assignment.TagId.Value == tagId.Value).Select(assignment => assignment.Target).SequenceEqual([target])
            && snapshot.TagsOf(prior).All(definition => definition.Name.Display != tag), "The tag was written to an unexpected attachment revision.");
        await Program.WaitUntilAsync(() => editor.Session.Ready && string.IsNullOrEmpty(editor.Input.Text));
        editor.Input.Dismiss();
        await input.KeyAsync(MediaNativeInput.Escape);
        if (popover.IsOpen) await input.KeyAsync(MediaNativeInput.Escape);
        await Program.WaitUntilAsync(() => QuickTagPopover.Current == null && focusReturn.IsFocused,
            () => $"After Escape: editor open={popover.IsOpen}, reason={popover.Reason}, focus={Describe(window.FocusManager?.GetFocusedElement())}.");
    }

    private static async Task ReaderSidebarTagRaceAsync(MainWindow window, ArchivePage page, MediaNativeInput input)
    {
        ListBox posts = Named<ListBox>(window, "ArchivePosts");
        ArchivePostRow a = posts.Items.OfType<ArchivePostRow>().Single(row => row.Id == "482");
        ArchivePostRow b = posts.Items.OfType<ArchivePostRow>().Single(row => row.Id == PicturePost);
        GalleryEntry file = (await a.Attachments[1].ResolveEntry!(CancellationToken.None))!;
        GalleryEntry[] bindings = GallerySelection.Build(page.CurrentThread!, [file.Manifest], allSavedVersions: true, includeOtherMedia: true)
            .Entries.ToArray();
        GalleryEntry savedA = bindings.Single(entry => entry.EntryKey.PostId == a.Id && entry.EntryKey.AttachmentPosition == 1);
        GalleryEntry savedB = bindings.Single(entry => entry.EntryKey.PostId == b.Id && entry.EntryKey.AttachmentPosition == 0);
        MediaTagSubject subjectA = MediaTagSubjects.Of(savedA)!;
        MediaTagSubject subjectB = MediaTagSubjects.Of(savedB)!;
        var open = page.TagPopoverAsync!;
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource retired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<GalleryEntry> captured = [];
        page.TagPopoverAsync = async (entry, anchor, context, current, request) =>
        {
            captured.Add(entry);
            request.SidebarToken.Register(() => retired.TrySetResult());
            await release.Task;
            try { await open(entry, anchor, context, current, request); }
            finally { returned.TrySetResult(); }
        };
        try
        {
            posts.SelectedItem = b;
            page.ToggleMediaSidebar();
            page.ToggleMediaSidebar();
            await Settle(window);
            Button edit = EditTags(page.MediaSidebar!);
            posts.SelectedItem = a;
            page.SelectMediaSidebarIndex(1);
            await Program.WaitUntilAsync(() => page.MediaSidebar is { CanUseMediaActions: true } sidebar
                && sidebar.HeaderLine.Contains("picture-482-second.jpg", StringComparison.Ordinal));
            edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.WaitUntilAsync(() => captured.Count > 0);
            Check(captured.Count == 1 && Equals(MediaTagSubjects.Of(captured[0]), subjectA),
                $"Opening tags on selected post {a.Id} did not capture {savedA.EntryKey}.");
            posts.SelectedItem = b;
            Check(retired.Task.IsCompletedSuccessfully, "Changing the Reader selection did not retire the previous attachment request.");
            edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(captured.Count == 1, $"A fresh click while following selected post {b.Id} opened {captured.Last().EntryKey}.");
            await Program.WaitUntilAsync(() => page.MediaSidebar is { CanUseMediaActions: true } sidebar
                && sidebar.HeaderLine.Contains("picture-481.jpg", StringComparison.Ordinal));
            page.TagPopoverAsync = open;
            await Settle(window);
            Control frame = page.MediaSidebar.FrameArea;
            Check(frame.Focus(), "The selected Reader sidebar frame could not take focus.");
            await input.ClickButtonAsync(edit);
            await Program.WaitUntilAsync(() => QuickTagPopover.Current is { IsOpen: true, Surface: not null });
            QuickTagPopover shown = QuickTagPopover.Current!;
            release.SetResult();
            await returned.Task;
            Check(ReferenceEquals(shown, QuickTagPopover.Current), "Reader resolution replaced the new editor with the retired attachment.");
            await WriteSidebarTagAsync(window, input, edit, frame, subjectA, subjectB, "readersidebarrace");
            Console.WriteLine("SMOKE Reader sidebar tags: delayed 482 attachment 2, visible 481 attachment 1, Enter, exact write, Escape focus.");
        }
        finally
        {
            page.TagPopoverAsync = open;
            release.TrySetResult();
            QuickTagPopover.Current?.Close();
        }
    }

    private static async Task MediaSidebarTagRaceAsync(MainWindow window, MediaNativeInput input)
    {
        MediaPage page = window.MediaPageForTests!;
        MediaLibraryTileRow[] tiles = (MediaLibraryTileRow[])page.Grid.ItemsSource!;
        MediaLibraryTileRow a = tiles.Single(row => row.Entry.Name == "picture-481.jpg");
        MediaLibraryTileRow b = tiles.Single(row => row.Entry.Name == "picture-482-second.jpg");
        MediaTagSubject subjectA = MediaTagSubjects.Of(a.Entry)!;
        MediaTagSubject subjectB = MediaTagSubjects.Of(b.Entry)!;
        TaskCompletionSource resolved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.AfterMediaTagResolutionForTests = entry =>
        {
            if (entry?.Asset.OriginalFileName != a.Entry.Name) return Task.CompletedTask;
            resolved.TrySetResult();
            return release.Task;
        };
        try
        {
            page.Grid.SelectedItem = a;
            await Program.WaitUntilAsync(() => page.PanelRow?.Entry == a.Entry && page.Panel?.CanUseMediaActions == true);
            Button edit = EditTags(page.Panel!);
            Control frame = page.Panel!.FrameArea;
            Check(frame.Focus(), "The selected Media sidebar frame could not take focus.");
            await input.ClickButtonAsync(edit);
            await resolved.Task.WaitAsync(TimeSpan.FromSeconds(10));
            page.Grid.SelectedItem = b;
            await Program.WaitUntilAsync(() => page.PanelRow?.Entry == b.Entry && page.Panel?.CanUseMediaActions == true);
            Check(frame.Focus(), "The new Media sidebar frame could not take focus.");
            await input.KeyAsync('t', modified: true);
            await Program.WaitUntilAsync(() => QuickTagPopover.Current is { IsOpen: true, Surface: not null });
            QuickTagPopover shown = QuickTagPopover.Current!;
            release.SetResult();
            await Settle(window);
            Check(ReferenceEquals(shown, QuickTagPopover.Current), "Media resolution replaced the new editor with the retired medium.");
            await WriteSidebarTagAsync(window, input, edit, frame, subjectA, subjectB, "mediasidebarrace");

            resolved = new(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            page.Grid.SelectedItem = page.Grid.Items.OfType<MediaLibraryTileRow>().Single(row => row.Entry.Name == a.Entry.Name);
            await Program.WaitUntilAsync(() => page.PanelRow?.Entry.Name == a.Entry.Name && page.Panel?.CanUseMediaActions == true);
            Check(frame.Focus(), "The Media sidebar frame could not take focus before the pending request.");
            await input.ClickButtonAsync(edit);
            await resolved.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await input.KeyAsync(MediaNativeInput.Escape);
            release.SetResult();
            await Settle(window);
            Check(QuickTagPopover.Current == null && frame.IsFocused, "Escape let the outstanding Media request take focus later.");
            Console.WriteLine("SMOKE Media sidebar tags: delayed 481, visible 482 attachment 2, exact write, Enter, shortcut, pending and open Escape.");
        }
        finally
        {
            window.AfterMediaTagResolutionForTests = null;
            release.TrySetResult();
            QuickTagPopover.Current?.Close();
        }
    }
}
