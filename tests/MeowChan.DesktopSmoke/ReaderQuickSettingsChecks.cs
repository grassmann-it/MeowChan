using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

// R7/RL1: the reader's settings popover (the gear "Settings") in a private profile with a detached reader. The host
// stands in for the shell: it keeps a Config, saves a change into it and applies it to the page the way the shell does. Checked:
// the gear, the popover under it with its fields, an edit applied to the reader within the live budget and
// shown on the page, Escape closing the popover and returning focus to the posts, "All reader settings" naming a setting,
// and a failed save keeping the confirmed value. A capture of the open popover in both themes is wanted from the central run.
internal static class ReaderQuickSettingsChecks
{
    private const string ThreadId = "700";

    internal static async Task CheckSettingsRoundTripAsync(MainWindow shell, string postId)
    {
        ArchivePage archive = shell.ArchivePage;
        ContentControl reader = shell.FindControl<ContentControl>("ReaderHost")!;
        ContentControl settings = shell.FindControl<ContentControl>("SettingsPageHost")!;
        ListBox posts = archive.FindControl<ListBox>("ArchivePosts")!;
        await Program.WaitUntilAsync(() => reader.IsEffectivelyVisible && (posts.SelectedItem as ArchivePostRow)?.Id == postId);
        object? frame = reader.Content;
        var thread = archive.CurrentThread;
        var anchor = archive.CurrentReaderAnchor;
        QuickSettingsSurface gear = await ReaderSettingsProbe.OpenAsync(archive);
        gear.AllSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Button back = shell.SettingsEditor.FindControl<Button>("SettingsReaderReturn")!;
        ComboBox field = shell.SettingsEditor.FindControl<ComboBox>("ReaderColorSchemeInput")!;
        await Program.WaitUntilAsync(() => !archive.IsQuickSettingsOpen && !reader.IsEffectivelyVisible && settings.IsEffectivelyVisible
            && back.IsEffectivelyVisible && field.IsEffectivelyVisible && field.IsKeyboardFocusWithin,
            () => "All reader settings did not expose and focus the real color-scheme editor.");
        Require(ReferenceEquals(reader.Content, frame), "Entering Settings replaced the existing full Reader frame.");

        back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => !settings.IsEffectivelyVisible && !back.IsVisible && reader.IsEffectivelyVisible
            && posts.IsKeyboardFocusWithin && (posts.SelectedItem as ArchivePostRow)?.Id == postId,
            () => "Back to post did not restore the full Reader and its selected post focus.");
        Require(ReferenceEquals(reader.Content, frame) && ReferenceEquals(archive.CurrentThread, thread),
            "Back to post must resume the same Reader session.");
        Require(anchor == null || archive.CurrentReaderAnchor is { } returned && returned.PostId == anchor.Value.PostId
            && Math.Abs(returned.Top - anchor.Value.Top) < 3, "Back to post lost the reading position.");
    }

    internal static async Task RunAsync(MainWindow owner)
    {
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-reader-quick-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        new Config { ReadingFontSize = "Normal", PersonalAppearance = new() { ReaderFontDip = 24 } }.SaveConfig(profile);
        ProfileLease lease = ProfileLease.Acquire(profile);
        ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        ResourceId id = new("4chan", "g", ThreadId);
        Window? window = null;
        ArchivePage? page = null;
        try
        {
            CapturedPost[] posts = Enumerable.Range(0, 30).Select(index => new CapturedPost((700 + index).ToString(), index, PostFieldPresence.All,
                PostedAt: DateTimeOffset.UnixEpoch.AddMinutes(index), Html: "<p>Quick settings post " + (700 + index) + ".</p>")).ToArray();
            await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://boards.4chan.org/g/thread/" + ThreadId, "Quick settings " + ThreadId,
                ThreadSourceState.Active, DateTimeOffset.UtcNow, profile, posts));
            page = new ArchivePage(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { });
            Control pane = page.DetachReader();
            window = new Window { Width = 1440, Height = 900, Content = pane, Title = "Private reader quick settings" };
            window.Show(owner);
            page.IsAvailable = true;
            await page.LoadThreadAsync(id);
            ListBox list = page.FindControl<ListBox>("ArchivePosts")!;
            await Program.WaitUntilAsync(() => !page.IsBusy && list.ItemCount > 0);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await CheckAsync(page, window, profile, lease);
        }
        finally
        {
            page?.EndLifetime();
            window?.Close();
            await catalog.DisposeAsync();
            lease.Dispose();
            Directory.Delete(profile, recursive: true);
        }
        Console.WriteLine("SMOKE reader quick settings: settings gear, live color schemes in light and dark, live display edits, Escape and focus return, all-settings request and failed save passed.");
    }

    private static async Task CheckAsync(ArchivePage page, Window window, string profile, ProfileLease lease)
    {
        Config config = Config.LoadConfig(profile, lease);
        ReaderSettingsPreferences.Apply(page, config);
        List<string?> allSettings = new();
        Exception? fail = null;
        int saves = 0;
        page.QuickSettingsHost = new QuickSettingsHost
        {
            CurrentConfig = () => config,
            SaveAsync = change =>
            {
                saves++;
                if (fail != null) throw fail;
                change(config);
                config.Validate();
                config.SaveConfig(profile);
                ReaderSettingsPreferences.Apply(page, config);
                page.ReaderPostWidthPreference = config.ReaderPostWidth;
                return Task.CompletedTask;
            },
            ShowAllSettings = allSettings.Add
        };

        // RL1: the gear "Settings" is the entry; it carries the popover, and "Reader settings…" stays reachable as a command (shortcut, "More").
        Button view = page.FindControl<Button>("ReaderSettingsOpen")!;
        Require(view.IsEffectivelyVisible && view.Content as string == Texts.T("settings.reader.display"),
            "The settings gear is missing or has the wrong label.");
        Require(page.ReaderViewOptionIds.Last() == "reader.quick-settings", "The option list does not end with the reader settings entry: " + string.Join(", ", page.ReaderViewOptionIds));
        view.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen, () => "the popover did not open from the gear");
        await ReaderSettingsProbe.CloseAsync(page);
        Require(page.ToggleReaderViewOption("reader.quick-settings"), "The entry is not reachable like the other view options.");
        await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen, () => "the popover did not open");
        QuickSettingsSurface surface = page.ReaderQuickSettings!.Surface;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        // One editor per registered field (R7 started with six; the layout's rows are ReaderQuickSettings.Fields).
        Require(surface.Width == 360 && surface.Editors.Count == ReaderQuickSettings.Fields.Count
            && ReaderQuickSettings.Fields.All(field => surface.EditorOf(field.Id) != null),
            "The popover is not 360 wide with one editor per registered field: " + surface.Width + ", " + surface.Editors.Count + " of " + ReaderQuickSettings.Fields.Count);
        Require(surface.Title.Text == Texts.T("quicksettings.reader.title"), "The popover has no title.");
        Point? close = surface.CloseButton.TranslatePoint(new Point(surface.CloseButton.Bounds.Width, 0), surface);
        Require(close is { } edge && surface.Bounds.Width - edge.X <= surface.Padding.Right + 1, "The close button is not at the right edge: " + close + " of " + surface.Bounds.Width
            + "; header " + surface.Header.Bounds + " at " + surface.Header.TranslatePoint(default, surface) + ", close " + surface.CloseButton.Bounds + " margin " + surface.CloseButton.Margin
            + ", columns " + string.Join("/", surface.Header.ColumnDefinitions.Select(column => column.ActualWidth)) + ", body " + surface.Body.Bounds + " extent " + surface.Body.Extent
            + ", padding " + surface.Padding);
        ComboBox scheme = (ComboBox)surface.EditorOf(SettingsFieldId.ReaderColorScheme)!;
        await CheckColorSchemesAsync(page, window, config, scheme, surface);

        ComboBox fontSize = (ComboBox)surface.EditorOf(SettingsFieldId.ReadingFontSize)!;
        Require(page.ReadingFontSizePreference == 24 && fontSize.SelectedItem == null
            && fontSize.PlaceholderText == Texts.T("r08d.settings.fontCustom", "24"),
            "The open popover must show the saved custom size.");
        fontSize.SelectedItem = ((IEnumerable<QuickSettingsSurface.ChoiceItem>)fontSize.ItemsSource!).Single(item => item.Value == "Normal");
        await Program.WaitUntilAsync(() => page.ReadingFontSizePreference == 15 && config.PersonalAppearance.ReaderFontDip == null);
        Require(Config.LoadConfig(profile).EffectiveReaderFontDip == 15 && page.IsQuickSettingsOpen,
            "Choosing Normal did not persist 15 DIP while the popover stayed open.");

        // A choice and a number are applied to the reader within the live budget and the editors keep showing them.
        ComboBox width = (ComboBox)surface.EditorOf(SettingsFieldId.ReaderPostWidth)!;
        width.SelectedItem = ((IEnumerable<QuickSettingsSurface.ChoiceItem>)width.ItemsSource!).Single(item => item.Value == Config.ReaderPostWidthFull);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        await Program.WaitUntilAsync(() => config.ReaderPostWidth == Config.ReaderPostWidthFull, () => "post width not saved, saves " + saves);
        Require(watch.ElapsedMilliseconds <= 500, "Applying the post width took " + watch.ElapsedMilliseconds + " ms.");
        Require(page.ReaderPostWidthPreference == Config.ReaderPostWidthFull, "The reader did not take the post width.");
        AccessibleNumberInput thumbs = (AccessibleNumberInput)surface.EditorOf(SettingsFieldId.ReaderThumbnailWidth)!;
        thumbs.Value = 180;
        await Program.WaitUntilAsync(() => config.ReaderThumbnailWidth == 180, () => "thumbnail width not saved");
        Require(page.ReaderThumbnailWidth == 180, "The reader did not take the image width: " + page.ReaderThumbnailWidth);
        ComboBox spoilers = (ComboBox)surface.EditorOf(SettingsFieldId.ReaderSpoilers)!;
        spoilers.SelectedItem = ((IEnumerable<QuickSettingsSurface.ChoiceItem>)spoilers.ItemsSource!).Single(item => item.Value == "Always");
        await Program.WaitUntilAsync(() => config.ReaderSpoilers == "Always", () => "spoilers not saved");
        Require((width.SelectedItem as QuickSettingsSurface.ChoiceItem)?.Value == Config.ReaderPostWidthFull && thumbs.Value == 180, "The editors lost the saved values.");

        // A failed save is reported in the popover and the confirmed value comes back. Since W3-15 the popover shows a localized cause
        // (UserFacingError), never Exception.Message: an unknown failure reads "error.cause.other", an IOException "error.cause.io".
        QuickSettingsSurface.ChoiceItem yotsuba = ((IEnumerable<QuickSettingsSurface.ChoiceItem>)scheme.ItemsSource!)
            .Single(item => item.Value == "Yotsuba");
        foreach ((Exception failure, string cause) in new (Exception, string)[]
        {
            (new InvalidOperationException("smoke failure"), "error.cause.other"),
            (new IOException("smoke failure"), "error.cause.io")
        })
        {
            fail = failure;
            string expected = Texts.T("quicksettings.failed", Texts.T(cause));
            scheme.SelectedItem = yotsuba;
            await Program.WaitUntilAsync(() => surface.Status.IsVisible && surface.Status.Text == expected, () => "no failure shown as '" + expected + "': " + surface.Status.Text);
            Require(!surface.Status.Text!.Contains("smoke failure") && config.ReaderColorScheme == ReaderPalette.AppTheme
                && scheme.SelectedItem is QuickSettingsSurface.ChoiceItem { Value: ReaderPalette.AppTheme }
                && ThemePresetChecks.Solid(page.FindControl<Grid>("ReaderPostSurface")!.Background) == SmokeThemeResources.Color(window, "Reader.Canvas"),
                "A failed save did not keep the app palette and confirmed choice: " + surface.Status.Text);
        }
        fail = null;

        // The settings opener stays keyboard-focusable, and Escape returns focus to the reader's work target.
        Require(view.Focusable, "The settings opener lost keyboard focus reachability.");
        surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => !page.IsQuickSettingsOpen, () => "Escape did not close the popover");
        Require(page.IsReaderDialogOpen == false, "Escape closed more than the popover.");
        ListBox posts = window.GetVisualDescendants().OfType<ListBox>()
            .Single(list => Avalonia.Automation.AutomationProperties.GetAutomationId(list) == "ArchivePosts");
        await Program.WaitUntilAsync(() => posts.IsKeyboardFocusWithin, () => "the focus did not return to the reader posts");

        // Simulate the shell applying a palette saved from the full Settings page while the popover is closed.
        config.ReaderColorScheme = "Photon";
        ReaderSettingsPreferences.Apply(page, config);
        page.OpenReaderQuickSettings();
        await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen, () => "the popover did not open again");
        QuickSettingsSurface again = page.ReaderQuickSettings!.Surface;
        Require(((ComboBox)again.EditorOf(SettingsFieldId.ReaderPostWidth)!).SelectedItem is QuickSettingsSurface.ChoiceItem { Value: Config.ReaderPostWidthFull },
            "The reopened popover does not show the confirmed values.");
        Require(scheme.SelectedItem is QuickSettingsSurface.ChoiceItem { Value: "Photon" }, "The reopened popover missed the palette from full Settings.");
        // "All reader settings" reveals the most recently edited field.
        again.AllSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => !page.IsQuickSettingsOpen, () => "all settings did not close the popover");
        Require(ReferenceEquals(again, surface), "Reopening built a second popover surface.");
        Require(allSettings.Count == 1 && allSettings[0] == SettingsFieldId.ReaderColorScheme, "All reader settings named " + string.Join(",", allSettings));
    }

    private static async Task CheckColorSchemesAsync(ArchivePage page, Window window, Config config, ComboBox scheme, QuickSettingsSurface surface)
    {
        QuickSettingsSurface.ChoiceItem[] choices = ((IEnumerable<QuickSettingsSurface.ChoiceItem>)scheme.ItemsSource!).ToArray();
        Require(choices.Select(item => item.Value).SequenceEqual(new[] { "AppTheme", "Yotsuba", "Yotsuba B", "Futaba", "Tomorrow", "Photon" })
            && choices[0].Label == Texts.T("settings.reader.palette.app"), "The Reader palette choices differ from Settings.");
        Point? bottom = scheme.TranslatePoint(new Point(0, scheme.Bounds.Height), surface.Body);
        Require(scheme.Bounds.Height > 0 && bottom is { } edge && edge.Y <= surface.Body.Viewport.Height,
            "The Reader color scheme requires scrolling to reach it.");

        Grid postSurface = page.FindControl<Grid>("ReaderPostSurface")!;
        Border quote = page.FindControl<Border>("QuotePreviewCard")!;
        ThemeVariant? savedTheme = window.RequestedThemeVariant;
        try
        {
            foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = variant;
                await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant && postSurface.ActualThemeVariant == variant);
                Color appCanvas = SmokeThemeResources.Color(window, "Reader.Canvas");
                Color appCard = SmokeThemeResources.Color(window, "Reader.Card");
                Color appShell = SmokeThemeResources.Color(window, "Workspace.Background");
                foreach (QuickSettingsSurface.ChoiceItem choice in choices.Skip(1).Append(choices[0]))
                {
                    scheme.SelectedItem = choice;
                    await Program.WaitUntilAsync(() => config.ReaderColorScheme == choice.Value);
                    ReaderPalette? palette = ReaderPalette.Find(choice.Value);
                    Color canvas = palette == null ? appCanvas : Color.Parse(palette.Canvas);
                    Color card = palette == null ? appCard : Color.Parse(palette.Card);
                    Require(ThemePresetChecks.Solid(postSurface.Background) == canvas && SmokeThemeResources.Color(quote, "Reader.Card") == card
                        && SmokeThemeResources.Color(window, "Workspace.Background") == appShell,
                        $"Reader color scheme {choice.Value} did not apply to posts and quote previews in {variant}.");
                }
            }
        }
        finally { window.RequestedThemeVariant = savedTheme; }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
