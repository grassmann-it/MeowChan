using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Archive;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    private const string PerformerAlias = "Shared Alias";
    private const string PerformerImage = "sel-a.png";
    private const string PerformerDuplicate = "dup-800.png";
    private const string PerformerSibling = "dup-700.png";
    private const string PerformerClip = "mute-performer.mp4";
    private const string PerformerLoose = "performer-loose.png";

    internal static async Task PerformersAsync(MainWindow owner)
    {
        string language = Texts.Language;
        string profile = Path.Combine(owner.SessionHost.ProfileDirectory, "performers-smoke");
        string catalogFile = Path.Combine(profile, "media-persons.json");
        try
        {
            Texts.SetLanguage("en");
            new Config { WorkspaceMode = "Simple", Language = "en", DownloadsPaused = true, SaveUrlsOnExit = false, CloseToTray = false, MinimizeToTray = false }
                .SaveConfig(profile);
            await SeedSelectionAsync(profile);
            await SeedPerformerQueueMediaAsync(profile);
            await InIsolatedMediaShellAsync(owner, profile, async (shell, page) =>
            {
                await AssignMediaPerformerAsync(shell, page, profile, catalogFile);
                await AssignTaggingPerformerAsync(shell, page, catalogFile);
                RequirePerformerFile(catalogFile);

                await OpenIsolatedMediaAsync(shell);
                await CheckDirectPerformerUndoAfterProjectionAsync(shell, page, catalogFile);
                await FilterPerformersByAliasAsync(page, catalogFile);
                page.ResetFilters();
                Guid personId = ReadPerformerId(catalogFile, "Photo");
                EnterPerformerQuery(page, $"person:{personId:D}");
                await UntilAsync(() => PerformerResultsAre(page, PerformerImage, PerformerDuplicate));
                await CheckSingleMediaPerformerAsync(shell, page, rename: true);
                await UntilAsync(() => ChipShowsRenamedPerformer(page));
                Require(PerformerResultsAre(page, PerformerImage, PerformerDuplicate), "Renaming must preserve the active ID filter and its exact matches.");
                Require(ReadPerformerId(catalogFile, "Photo") == personId, "Renaming must keep the original ID.");
                EnterPerformerQuery(page, "tag:portrait_smoke");
                await UntilAsync(() => PerformerResultsAre(page, PerformerImage) && page.ActiveFilterCount == 2);
            });

            byte[] written = await File.ReadAllBytesAsync(catalogFile);
            await InIsolatedMediaShellAsync(owner, profile, async (shell, page) =>
            {
                Guid personId = ReadPerformerId(catalogFile, "Photo");
                EnterPerformerQuery(page, $"person:{personId:D}");
                await UntilAsync(() => PerformerResultsAre(page, PerformerImage, PerformerDuplicate));
                Require(page.ActiveFilterCount == 1, "The reopened query did not retain the person ID as a filter chip.");
                Require(ChipShowsRenamedPerformer(page), "The reopened ID query must display the new person name.");
                await CheckSingleMediaPerformerAsync(shell, page);
                RequirePerformerFile(catalogFile);
            });
            byte[] reopenedCatalog = await File.ReadAllBytesAsync(catalogFile);
            Require(written.SequenceEqual(reopenedCatalog), "Read-only reopen changed the performer catalog.");
            Console.WriteLine("SMOKE performer tags: Media selection, single-file dialog and direct context action after re-projection, Tagging batch, partial coverage and undo, alias collision, exact occurrence filtering, and ID query after reopen.");
        }
        finally { Texts.SetLanguage(language); }
    }

    private static async Task SeedPerformerQueueMediaAsync(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        ResourceId thread = new("media-fixture", "g", "960");
        string directory = Path.Combine(profile, "media", "960");
        CapturedAttachment clip = await WriteAsync(directory, thread, (PerformerClip, "clip", "960"), (PerformerLoose, "loose", null));
        await catalog.CaptureAsync(new CapturedThreadSnapshot(thread, "https://offline.invalid/960", "Performer clip",
            ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory,
            [new CapturedPost("960", 0, PostFieldPresence.All, Html: "op", Attachments: [clip])]));
    }

    private static async Task InIsolatedMediaShellAsync(MainWindow owner, string profile, Func<MainWindow, MediaPage, Task> exercise,
        int expectedEntries = 7, Func<DesktopSessionHost>? sessionFactory = null)
    {
        if (sessionFactory == null)
        {
            await using DesktopSessionHost defaultHost = new(profile, Array.Empty<IImageBoard>());
            await InIsolatedMediaShellAsync(owner, defaultHost, exercise, expectedEntries);
            return;
        }

        await using DesktopSessionHost host = sessionFactory();
        await InIsolatedMediaShellAsync(owner, host, exercise, expectedEntries);
    }

    private static async Task InIsolatedMediaShellAsync(MainWindow owner, DesktopSessionHost host,
        Func<MainWindow, MediaPage, Task> exercise, int expectedEntries)
    {
        await using MainWindow shell = new(host) { Width = 1350, Height = 880 };
        Exception? failure = null;
        try
        {
            shell.Show(owner);
            await UntilAsync(() => host.State == DesktopSessionState.Ready && shell.FindControl<Button>("AddUrlButton")?.IsEnabled == true);
            MediaPage page = await OpenIsolatedMediaAsync(shell);
            Require(page.Snapshot!.Entries.Count == expectedEntries, $"The isolated media fixture must index {expectedEntries} occurrences.");
            await exercise(shell, page);
        }
        catch (Exception thrown) { failure = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failure, async () =>
            {
                CloseOwned(shell);
                MethodInfo close = typeof(MainWindow).GetMethod("CloseApplicationAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await ((Task)close.Invoke(shell, null)!).WaitAsync(Deadline);
                await UntilAsync(() => !shell.IsVisible);
            }, exception => Console.Error.WriteLine("SMOKE isolated media shell cleanup failed: " + exception));
        }

        static void CloseOwned(Window parent)
        {
            foreach (Window child in parent.OwnedWindows.Where(child => child.IsVisible).ToArray())
            {
                CloseOwned(child);
                child.Close();
            }
        }
    }

    private static async Task<MediaPage> OpenIsolatedMediaAsync(MainWindow shell)
    {
        SmokeNavigation.GoTo(shell, MainWindow.WorkspacePage.Media);
        await UntilAsync(() => shell.SelectedPage == MainWindow.WorkspacePage.Media
            && shell.MediaPageForTests is { Snapshot.Complete: true, BuildTask.IsCompleted: true, IsEffectivelyVisible: true });
        return shell.MediaPageForTests!;
    }

    private static async Task AssignMediaPerformerAsync(MainWindow shell, MediaPage page, string profile, string catalogFile)
    {
        await ClickPerformerTileAsync(page, shell, PerformerDuplicate);
        await ClickPerformerTileAsync(page, shell, PerformerImage, PrimaryModifier);
        ClickPerformerButton(page, "MediaSelectionTag");
        await UntilAsync(() => page.SelectionTagPopover is { IsOpen: true, Surface: not null });
        SmokeActionClick.Execute(page.SelectionTagPopover!.Surface!.AdvancedButton);
        await UntilAsync(() => page.SelectionTagWindow is MediaSelectionTagDialog { IsVisible: true });
        Window tags = page.SelectionTagWindow!;
        Window editor = await OpenPerformerEditorAsync(tags, "MediaSelectionTagPerformers");
        Expander occurrences = C<Expander>(editor, "MediaPersonOccurrencesExpander");
        occurrences.IsExpanded = true;
        await UntilAsync(() => PerformerOccurrenceBoxes(editor).Length == 3);
        CheckBox sibling = PerformerOccurrenceBoxes(editor).Single(box => ((TextBlock?)box.Content)?.Text?.Contains(PerformerSibling, StringComparison.Ordinal) == true);
        Require(PerformerOccurrenceBoxes(editor).All(box => box.IsChecked == true), "All three occurrences must start included.");
        sibling.IsChecked = false;

        await CreatePerformerAsync(editor, "Photo");
        await RequirePerformerCoverageAsync(editor, "all");
        RequireBoundPerformerThreads(catalogFile, "Photo", "600", "800");
        await CheckPerformerUndoAfterMetadataSaveAsync(editor, catalogFile);

        occurrences.IsExpanded = true;
        sibling.IsChecked = true;
        await RequirePerformerCoverageAsync(editor, "some");
        Program.CaptureWindow(editor, "smoke-performers-partial.png");
        ClickPerformerButton(editor, "MediaPersonAddMissing");
        await RequirePerformerCoverageAsync(editor, "all");
        RequireBoundPerformerThreads(catalogFile, "Photo", "600", "700", "800");

        // The user changes the visible scope after committing. Undo still reverses the original delta only.
        sibling.IsChecked = false;
        ClickPerformerButton(editor, "MediaPersonUndo");
        await UntilAsync(() => C<Button>(editor, "MediaPersonClose").IsEnabled);
        sibling.IsChecked = true;
        await RequirePerformerCoverageAsync(editor, "some");
        RequireBoundPerformerThreads(catalogFile, "Photo", "600", "800");
        ClickPerformerButton(editor, "MediaPersonRemove");
        await RequirePerformerCoverageAsync(editor, "none");
        Require(PerformerAssignments(catalogFile).Length == 0, "Remove must delete only the two carried relationships.");
        ClickPerformerButton(editor, "MediaPersonUndo");
        await RequirePerformerCoverageAsync(editor, "some");
        RequireBoundPerformerThreads(catalogFile, "Photo", "600", "800");
        await RefuseReplacedPerformerOccurrenceAsync(editor, profile, catalogFile);

        await ClosePerformerEditorAsync(tags, editor, "MediaSelectionTagPerformers");
        tags.Close();
        await UntilAsync(() => page.SelectionTagWindow == null);
    }

    private static async Task CheckPerformerUndoAfterMetadataSaveAsync(Window editor, string catalogFile)
    {
        Button undo = C<Button>(editor, "MediaPersonUndo");
        Require(undo.IsEffectivelyEnabled && undo.IsEffectivelyVisible, "The new assignment must offer Undo before editing the person.");
        byte[] before = await File.ReadAllBytesAsync(catalogFile);
        Guid personId = ReadPerformerId(catalogFile, "Photo");

        await SavePerformerDetailsAsync(editor);
        Require(undo.IsEffectivelyEnabled && undo.IsEffectivelyVisible, "Saving unchanged details must keep the assignment Undo available.");
        byte[] unchangedCatalog = await File.ReadAllBytesAsync(catalogFile);
        Require(before.SequenceEqual(unchangedCatalog), "An unchanged details save must leave the catalog byte-identical.");

        await SavePerformerDetailsAsync(editor, "Alex Temporary");
        Require(C<ListBox>(editor, "MediaPersonResults").SelectedItem?.ToString()?.Contains("Alex Temporary", StringComparison.Ordinal) == true,
            "The editor must show the saved new name on the selected person.");
        Require(!undo.IsEffectivelyEnabled, "A committed rename must retire the previous assignment Undo.");
        Require(C<Button>(editor, "MediaPersonRemove").IsEffectivelyEnabled, "The selected person must still offer assignment changes after renaming.");
        Require(ReadPerformerId(catalogFile, "Photo") == personId, "The metadata save must preserve the person ID.");
        RequireBoundPerformerThreads(catalogFile, "Photo", "600", "800");

        await SavePerformerDetailsAsync(editor, "Alex");
        await RequirePerformerCoverageAsync(editor, "all");
    }

    private static async Task SavePerformerDetailsAsync(Window editor, string? name = null)
    {
        ClickPerformerButton(editor, "MediaPersonEdit");
        TextBox field = C<TextBox>(editor, "MediaPersonName");
        await UntilAsync(() => field.IsEffectivelyVisible);
        if (name != null) field.Text = name;
        ClickPerformerButton(editor, "MediaPersonSave");
        await UntilAsync(() => !field.IsEffectivelyVisible && C<Button>(editor, "MediaPersonEdit").IsEffectivelyEnabled);
    }

    private static async Task RefuseReplacedPerformerOccurrenceAsync(Window editor, string profile, string catalogFile)
    {
        string name = Path.Combine(profile, "media", "700", PerformerSibling);
        byte[] before = await File.ReadAllBytesAsync(catalogFile);
        byte[] original = await File.ReadAllBytesAsync(name);
        try
        {
            await File.WriteAllBytesAsync(name, BytesOf(PerformerImage));
            ClickPerformerButton(editor, "MediaPersonAddMissing");
            await UntilAsync(() => C<TextBlock>(editor, "MediaPersonStatus") is { IsEffectivelyVisible: true } status
                && status.Text == Texts.T("media.persons.conflict"));
            byte[] catalogAfterRefusal = await File.ReadAllBytesAsync(catalogFile);
            Require(before.SequenceEqual(catalogAfterRefusal), "Replacing an included occurrence must refuse the whole batch without writing.");
        }
        finally { await File.WriteAllBytesAsync(name, original); }
    }

    private static async Task AssignTaggingPerformerAsync(MainWindow shell, MediaPage page, string catalogFile)
    {
        TagQueueItem[] queued = page.Snapshot!.Entries.Where(entry => entry.Name is PerformerClip or PerformerLoose)
            .Select(entry => TagQueueItem.From(entry, DateTimeOffset.UtcNow) ?? throw new InvalidOperationException("Could not queue " + entry.Name)).ToArray();
        Require(queued.Length == 2, "Tagging must receive one bound clip and one loose image.");
        await shell.SessionHost.EnqueueTagQueueAsync(queued);
        SmokeNavigation.GoTo(shell, MainWindow.WorkspacePage.Tagging);
        await UntilAsync(() => shell.SelectedPage == MainWindow.WorkspacePage.Tagging && shell.TaggingPage is { IsBusy: false, Rows.Count: 2 });
        TaggingPage tagging = shell.TaggingPage!;
        tagging.ShownList.SelectedItems!.Add(tagging.Rows[0]);
        tagging.ShownList.SelectedItems!.Add(tagging.Rows[1]);
        ClickPerformerButton(tagging, "TaggingSelectionTag");
        await UntilAsync(() => tagging.TagPopover is { IsOpen: true, Surface: not null });
        SmokeActionClick.Execute(tagging.TagPopover!.Surface!.AdvancedButton);
        await UntilAsync(() => tagging.TagDialog is { IsVisible: true });
        MediaSelectionTagDialog tags = tagging.TagDialog!;
        Window editor = await OpenPerformerEditorAsync(tags, "MediaSelectionTagPerformers");
        await CreatePerformerAsync(editor, "Clip and local");
        await RequirePerformerCoverageAsync(editor, "all");
        Require(PerformerAssignments(catalogFile).Length == 4, "Tagging must persist both assignments in the same batch.");
        await ClosePerformerEditorAsync(tags, editor, "MediaSelectionTagPerformers");
        tags.Close();
        await UntilAsync(() => tagging.TagDialog == null);
    }

    private static async Task CheckDirectPerformerUndoAfterProjectionAsync(MainWindow shell, MediaPage page, string catalogFile)
    {
        await page.AudioScanTask.WaitAsync(Deadline);
        await page.PresentTask.WaitAsync(Deadline);
        // The earlier Media batch leaves a multi-selection that can contain this image.
        // Right-click inside that selection intentionally keeps the whole batch.
        page.ClearSelection();
        Require(page.SelectedTiles.Count == 0, "The direct context-menu case must start without a selection.");
        var image = page.Tiles.Select((tile, index) => (tile, index)).Single(item => item.tile.Entry.Name == PerformerImage);
        Require(!image.tile.IsGroup, "The direct context-menu case must target an ungrouped tile.");
        await RightContractClickAsync(await ClickContractTileAsync(page, image.index), shell);
        await UntilAsync(() => page.MediaMenu is { IsOpen: true });
        ContextMenu menu = page.MediaMenu!;
        Require(page.SelectedTiles is [{ Entry.Name: PerformerImage }], "The right-click must select only the exact image tile.");
        MenuItem rateAndTag = menu.Items.OfType<MenuItem>().Single(item => item.Tag as string == "media.rating.edit");
        Require(rateAndTag.IsEffectivelyEnabled, "The image must offer Rate and tag in its context menu.");
        await UntilAsync(() => rateAndTag.IsEffectivelyVisible && rateAndTag.Bounds.Width > 0 && TopLevel.GetTopLevel(rateAndTag) != null);
        TopLevel popup = TopLevel.GetTopLevel(rateAndTag)!;
        Point point = rateAndTag.TranslatePoint(new Point(rateAndTag.Bounds.Width / 2, rateAndTag.Bounds.Height / 2), popup)
            ?? throw new InvalidOperationException("The Rate and tag entry detached before the click.");
        using (Avalonia.Input.Pointer pointer = new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true))
        {
            rateAndTag.RaiseEvent(new PointerPressedEventArgs(rateAndTag, pointer, popup, point, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
            rateAndTag.RaiseEvent(new PointerReleasedEventArgs(rateAndTag, pointer, popup, point, 1,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            pointer.Capture(null);
        }
        await UntilAsync(() => shell.MediaPageTagPopover is { IsOpen: true, Surface: not null });
        var popover = shell.MediaPageTagPopover!;
        Require(popover.Surface!.TargetLabel == PerformerImage, "Rate and tag must open on the right-clicked image.");
        ClickPerformerButton(popover.Surface!, "MediaTagPopoverPerformers");
        Window editor = await WaitForPerformerEditorAsync(shell);
        Require(shell.MediaPageTagWindow == null, "The direct quick action must open the performer editor without the Advanced dialog.");
        ListBox people = C<ListBox>(editor, "MediaPersonResults");
        people.SelectedIndex = PersonChoiceIndex(people, "Clip and local");
        await RequirePerformerCoverageAsync(editor, "none");
        JsonElement[] original = PerformerAssignments(catalogFile);
        Guid personId = ReadPerformerId(catalogFile, "Clip and local");
        JsonElement exactImage = original.Select(assignment => assignment.GetProperty("Target")).Single(target =>
            target.GetProperty("Kind").GetString() == "bound" && target.GetProperty("Thread").GetString() == "600");

        int presentations = page.PresentCount;
        object? rows = page.Grid.ItemsSource;
        ClickPerformerButton(editor, "MediaPersonAddMissing");
        await RequirePerformerCoverageAsync(editor, "all");
        await UntilAsync(() => page.PresentCount > presentations && !ReferenceEquals(rows, page.Grid.ItemsSource));
        JsonElement[] assigned = PerformerAssignments(catalogFile);
        Require(assigned.Length == original.Length + 1, "The direct action must add exactly one relationship.");
        JsonElement relation = assigned.Single(assignment => assignment.GetProperty("PersonId").GetGuid() == personId
            && assignment.GetProperty("Target").GetRawText() == exactImage.GetRawText());
        Require(relation.GetProperty("Origin").GetString() == "manual", "The exact target must carry a manual relationship.");

        presentations = page.PresentCount;
        rows = page.Grid.ItemsSource;
        ClickPerformerButton(editor, "MediaPersonUndo");
        await RequirePerformerCoverageAsync(editor, "none");
        await UntilAsync(() => page.PresentCount > presentations && !ReferenceEquals(rows, page.Grid.ItemsSource));
        Require(PerformerAssignments(catalogFile).Select(assignment => assignment.GetRawText()).Order(StringComparer.Ordinal)
            .SequenceEqual(original.Select(assignment => assignment.GetRawText()).Order(StringComparer.Ordinal)),
            "Undo after re-projection must restore exactly the starting relationships.");
        ClickPerformerButton(editor, "MediaPersonClose");
        await UntilAsync(() => !editor.IsVisible);
    }

    private static async Task CheckSingleMediaPerformerAsync(MainWindow shell, MediaPage page, bool rename = false)
    {
        await ClickPerformerTileAsync(page, shell, PerformerImage);
        ClickPerformerButton(page, "MediaSelectionTag");
        await UntilAsync(() => shell.MediaPageTagPopover is { IsOpen: true, Surface: not null });
        SmokeActionClick.Execute(shell.MediaPageTagPopover!.Surface!.AdvancedButton);
        await UntilAsync(() => shell.OwnedWindows.OfType<MediaTagDialog>().Any(window => window.IsVisible));
        MediaTagDialog tags = shell.OwnedWindows.OfType<MediaTagDialog>().Single(window => window.IsVisible);
        if (rename)
        {
            tags.Input.Text = "portrait_smoke";
            SmokeActionClick.Execute(tags.AddButton);
            await UntilAsync(() => !tags.Session.Busy && tags.Session.Assigned.Any(tag => tag.Name.Display == "portrait_smoke"));
        }
        Window editor = await OpenPerformerEditorAsync(tags, "MediaTagPerformers");
        TextBox search = C<TextBox>(editor, "MediaPersonSearch");
        search.Text = PerformerAlias;
        ListBox people = C<ListBox>(editor, "MediaPersonResults");
        await UntilAsync(() => people.ItemCount == 2);
        people.SelectedIndex = PersonChoiceIndex(people, "Photo");
        await RequirePerformerCoverageAsync(editor, "all");
        people.SelectedIndex = PersonChoiceIndex(people, "Clip and local");
        await RequirePerformerCoverageAsync(editor, "none");
        if (rename)
        {
            people.SelectedIndex = PersonChoiceIndex(people, "Photo");
            await SavePerformerDetailsAsync(editor, "Alex Renamed");
            await UntilAsync(() => people.SelectedItem?.ToString()?.Contains("Alex Renamed", StringComparison.Ordinal) == true);
            await RequirePerformerCoverageAsync(editor, "all");
        }
        await ClosePerformerEditorAsync(tags, editor, "MediaTagPerformers");
        tags.Close();
        await UntilAsync(() => shell.MediaPageTagWindow == null);
    }

    private static async Task FilterPerformersByAliasAsync(MediaPage page, string catalogFile)
    {
        ComboBox? choice = null;
        EnterPerformerQuery(page, $"person:\"{PerformerAlias}\"");
        await UntilAsync(() => (choice = page.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(box => box.Name == "MediaQueryPersonChoice"))
            is { IsEffectivelyVisible: true, ItemCount: 2 });
        Require(choice!.SelectedIndex == -1, "A shared alias requires an explicit choice of person.");
        choice.SelectedIndex = PersonChoiceIndex(choice, "Photo");
        ClickPerformerButton(page, "MediaQueryPersonApply");
        await UntilAsync(() => PerformerResultsAre(page, PerformerImage, PerformerDuplicate));
        Require(page.Tiles.Single(tile => tile.Entry.Name == PerformerDuplicate).Occurrences.Any(entry => entry.Name == PerformerSibling),
            "The visible duplicate group must retain its physical sibling.");
        Guid personId = ReadPerformerId(catalogFile, "Photo");
        Require(MediaFilterQuery.Serialize(page.FilterTerms).Contains($"person:{personId:D}", StringComparison.Ordinal), "The selected alias must serialize as the canonical person ID.");
        await CheckPerformerFilterEditScopeAsync(page, catalogFile);

        page.ResetFilters();
        EnterPerformerQuery(page, $"person:\"{PerformerAlias}\"");
        await UntilAsync(() => choice is { IsEffectivelyVisible: true, ItemCount: 2 });
        ComboBox secondChoice = choice!;
        secondChoice.SelectedIndex = PersonChoiceIndex(secondChoice, "Clip and local");
        ClickPerformerButton(page, "MediaQueryPersonApply");
        await UntilAsync(() => PerformerResultsAre(page, PerformerClip, PerformerLoose));
        EnterPerformerQuery(page, "type:video");
        await UntilAsync(() => PerformerResultsAre(page, PerformerClip) && page.ActiveFilterCount == 2);
    }

    private static async Task CheckPerformerFilterEditScopeAsync(MediaPage page, string catalogFile)
    {
        page.ClearSelection();
        page.Grid.Selection.SelectRange(0, 1);
        Require(page.SelectedTiles.Count == 2, "The filtered scope must select both matching tiles.");
        await UntilAsync(() => C<Button>(page, "MediaSelectionTag") is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true });
        ClickPerformerButton(page, "MediaSelectionTag");
        await UntilAsync(() => page.SelectionTagPopover is { IsOpen: true, Surface: not null });
        SmokeActionClick.Execute(page.SelectionTagPopover!.Surface!.AdvancedButton);
        await UntilAsync(() => page.SelectionTagWindow is MediaSelectionTagDialog { IsVisible: true });

        Window tags = page.SelectionTagWindow!;
        Window editor = await OpenPerformerEditorAsync(tags, "MediaSelectionTagPerformers");
        C<Expander>(editor, "MediaPersonOccurrencesExpander").IsExpanded = true;
        await UntilAsync(() => PerformerOccurrenceBoxes(editor).Length >= 2);
        CheckBox[] boxes = PerformerOccurrenceBoxes(editor);
        Require(boxes.Length == 2 && boxes.All(box => box.IsChecked == true)
            && boxes.All(box => ((TextBlock?)box.Content)?.Text?.Contains(PerformerSibling, StringComparison.Ordinal) != true),
            "The filtered multi-selection must only offer matching occurrences in the performer editor.");
        ListBox people = C<ListBox>(editor, "MediaPersonResults");
        people.SelectedIndex = PersonChoiceIndex(people, "Clip and local");
        await RequirePerformerCoverageAsync(editor, "none");
        ClickPerformerButton(editor, "MediaPersonAddMissing");
        await RequirePerformerCoverageAsync(editor, "all");
        RequireBoundPerformerThreads(catalogFile, "Clip and local", "600", "800", "960");
        ClickPerformerButton(editor, "MediaPersonUndo");
        await RequirePerformerCoverageAsync(editor, "none");
        RequirePerformerFile(catalogFile);
        await ClosePerformerEditorAsync(tags, editor, "MediaSelectionTagPerformers");
        tags.Close();
        await UntilAsync(() => page.SelectionTagWindow == null);
    }

    private static bool ChipShowsRenamedPerformer(MediaPage page) => page.FilterChips.Children.OfType<Ursa.Controls.ClosableTag>()
        .Any(chip => chip.IsEffectivelyVisible && ArchivePage.FilterTagLabel(chip).Contains("Alex Renamed", StringComparison.Ordinal));

    private static void EnterPerformerQuery(MediaPage page, string query)
    {
        TextBox field = C<TextBox>(page, "MediaNameFilter");
        field.Focus();
        field.Text = query;
        field.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
    }

    private static async Task CreatePerformerAsync(Window editor, string qualifier)
    {
        ClickPerformerButton(editor, "MediaPersonNew");
        await UntilAsync(() => C<TextBox>(editor, "MediaPersonName").IsEffectivelyVisible);
        C<TextBox>(editor, "MediaPersonName").Text = "Alex";
        C<TextBox>(editor, "MediaPersonQualifier").Text = qualifier;
        C<TextBox>(editor, "MediaPersonAliases").Text = PerformerAlias;
        ClickPerformerButton(editor, "MediaPersonSave");
    }

    private static async Task<Window> OpenPerformerEditorAsync(Window tags, string buttonName)
    {
        ClickPerformerButton(tags, buttonName);
        return await WaitForPerformerEditorAsync(tags);
    }

    private static async Task<Window> WaitForPerformerEditorAsync(Window owner)
    {
        await UntilAsync(() => owner.OwnedWindows.Any(window => window.IsVisible && window.Name == "MediaPersonEditor"));
        return owner.OwnedWindows.Single(window => window.IsVisible && window.Name == "MediaPersonEditor");
    }

    private static async Task ClosePerformerEditorAsync(Window tags, Window editor, string buttonName)
    {
        ClickPerformerButton(editor, "MediaPersonClose");
        await UntilAsync(() => !editor.IsVisible && C<Button>(tags, buttonName).IsFocused);
    }

    private static int PersonChoiceIndex(ItemsControl control, string qualifier) => control.Items.Cast<object>()
        .Select((item, index) => (item, index)).Single(entry => entry.item.ToString()?.Contains(qualifier, StringComparison.Ordinal) == true).index;

    private static async Task ClickPerformerTileAsync(MediaPage page, Window shell, string name, KeyModifiers modifiers = KeyModifiers.None)
    {
        int index = page.Tiles.Select((tile, position) => (tile, position)).Single(item => item.tile.Entry.Name == name).position;
        await ClickTileAsync(page, shell, index, modifiers);
    }

    private static CheckBox[] PerformerOccurrenceBoxes(Window editor) => editor.GetVisualDescendants().OfType<CheckBox>()
        .Where(box => box.Name?.StartsWith("MediaPersonOccurrence:", StringComparison.Ordinal) == true).ToArray();

    private static void ClickPerformerButton(Control root, string name)
    {
        Button button = C<Button>(root, name);
        Require(button.IsEffectivelyEnabled && button.IsEffectivelyVisible, "Expected visible enabled button " + name);
        button.Focus();
        SmokeActionClick.Execute(button);
    }

    private static bool PerformerResultsAre(MediaPage page, params string[] names) => page.ShownEntries.Select(entry => entry.Name).Order(StringComparer.Ordinal)
        .SequenceEqual(names.Order(StringComparer.Ordinal));

    private static JsonElement[] PerformerAssignments(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("Assignments").EnumerateArray().Select(assignment => assignment.Clone()).ToArray();
    }

    private static Guid ReadPerformerId(string path, string qualifier)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("Persons").EnumerateArray().Single(person => person.GetProperty("Qualifier").GetString() == qualifier)
            .GetProperty("PersonId").GetGuid();
    }

    private static void RequireBoundPerformerThreads(string path, string qualifier, params string[] threads)
    {
        Guid id = ReadPerformerId(path, qualifier);
        string?[] actual = PerformerAssignments(path).Where(assignment => assignment.GetProperty("PersonId").GetGuid() == id)
            .Select(assignment => assignment.GetProperty("Target")).Where(target => target.GetProperty("Kind").GetString() == "bound")
            .Select(target => target.GetProperty("Thread").GetString()).Order(StringComparer.Ordinal).ToArray();
        Require(actual.SequenceEqual(threads), "The bound performer relationships point at the wrong threads: " + string.Join(", ", actual));
    }

    private static void RequirePerformerFile(string path)
    {
        Guid photo = ReadPerformerId(path, "Photo"), clip = ReadPerformerId(path, "Clip and local");
        Require(photo != clip && photo != Guid.Empty && clip != Guid.Empty, "Equal names must have distinct durable person IDs.");
        RequireBoundPerformerThreads(path, "Photo", "600", "800");
        RequireBoundPerformerThreads(path, "Clip and local", "960");
        JsonElement[] assignments = PerformerAssignments(path);
        Require(assignments.Length == 4 && assignments.All(assignment => assignment.GetProperty("Origin").GetString() == "manual"
            && assignment.GetProperty("Role").GetString() == "performer"), "The file must hold four manual performer relationships only.");
        JsonElement local = assignments.Single(assignment => assignment.GetProperty("Target").GetProperty("Kind").GetString() == "local");
        Require(local.GetProperty("PersonId").GetGuid() == clip, "The loose image must belong to the Tagging performer.");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement[] people = document.RootElement.GetProperty("Persons").EnumerateArray().ToArray();
        Require(people.Length == 2 && people.All(person => person.GetProperty("Aliases").EnumerateArray().Single().GetString() == PerformerAlias),
            "Both locally distinct people must retain the shared alias.");
        JsonElement registration = document.RootElement.GetProperty("LocalOccurrences").EnumerateArray().Single();
        JsonElement revision = registration.GetProperty("Revisions").EnumerateArray().Single();
        JsonElement target = local.GetProperty("Target");
        Require(registration.GetProperty("RequestedFile").GetString() == PerformerLoose
            && registration.GetProperty("Id").GetGuid() == target.GetProperty("Occurrence").GetGuid()
            && revision.GetProperty("Id").GetGuid() == target.GetProperty("Revision").GetGuid()
            && string.Equals(revision.GetProperty("Sha256").GetString(), Convert.ToHexString(SHA256.HashData(BytesOf(PerformerLoose))), StringComparison.OrdinalIgnoreCase),
            "The loose relationship must reference the registered image revision in the same file.");
    }

    private static Task RequirePerformerCoverageAsync(Window editor, string state) =>
        UntilAsync(() => C<TextBlock>(editor, "MediaPersonCoverage") is { IsEffectivelyVisible: true } coverage
            && coverage.Text == Texts.T("media.persons." + state));
}
