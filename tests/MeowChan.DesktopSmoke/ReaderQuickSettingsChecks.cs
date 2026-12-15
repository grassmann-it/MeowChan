using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
        ViewFlyout view = await ReaderSettingsProbe.OpenAsync(archive);
        ((Button)view.EditorOf("view.all")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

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

        Button trigger = page.FindControl<Button>("ReaderSettingsOpen")!;
        Require(trigger.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(trigger) == Texts.T("view.name"),
            "The View button is missing or has the wrong label.");
        trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen);
        await ReaderSettingsProbe.CloseAsync(page);
        Require(page.ToggleReaderViewOption("reader.quick-settings"), "The existing command no longer opens View.");
        ViewFlyout view = await ReaderSettingsProbe.OpenAsync(page);
        ComboBox scheme = (ComboBox)view.EditorOf(SettingsFieldId.ReaderColorScheme + ":AppTheme")!;
        await CheckColorSchemesAsync(page, window, config, scheme);

        string font = SettingsFieldId.ReadingFontSize;
        Require(page.ReadingFontSizePreference == 24 && new[] { "Small", "Normal", "Large" }.All(
            size => ((ToggleButton)view.EditorOf(font + ":" + size)!).IsChecked == false),
            "An imported custom font size must leave the size segment unselected.");
        Choose(font, "Normal");
        await Program.WaitUntilAsync(() => page.ReadingFontSizePreference == 15 && config.PersonalAppearance.ReaderFontDip == null);
        Require(Config.LoadConfig(profile).EffectiveReaderFontDip == 15 && view.IsOpen,
            "Choosing Normal did not persist 15 DIP while View stayed open.");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Choose(SettingsFieldId.ReaderPostWidth, Config.ReaderPostWidthFull);
        await Program.WaitUntilAsync(() => config.ReaderPostWidth == Config.ReaderPostWidthFull, () => "post width not saved, saves " + saves);
        Require(watch.ElapsedMilliseconds <= 500 && page.ReaderPostWidthPreference == Config.ReaderPostWidthFull, "Post width was not applied live.");
        Require(view.EditorOf(SettingsFieldId.ReaderThumbnailWidth) == null, "Numeric settings are still present in View.");
        Choose(SettingsFieldId.ReaderSpoilers, "Always");
        await Program.WaitUntilAsync(() => config.ReaderSpoilers == "Always");

        foreach (Exception failure in new Exception[] { new InvalidOperationException("smoke failure"), new IOException("smoke failure") })
        {
            fail = failure;
            int attempts = saves;
            scheme.SelectedIndex = 1;
            await Program.WaitUntilAsync(() => saves > attempts && scheme.SelectedIndex == 0);
            Require(config.ReaderColorScheme == ReaderPalette.AppTheme && view.IsOpen,
                "A failed save did not restore the confirmed palette.");
        }
        fail = null;

        Require(trigger.Focusable, "View lost keyboard focus reachability.");
        view.Surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => !view.IsOpen && trigger.IsKeyboardFocusWithin, () => "Escape did not close View and return focus.");
        Require(!page.IsReaderDialogOpen, "Escape closed more than View.");

        config.ReaderColorScheme = "Photon";
        ReaderSettingsPreferences.Apply(page, config);
        await ReaderSettingsProbe.OpenAsync(page);
        Require(((ToggleButton)view.EditorOf(SettingsFieldId.ReaderPostWidth + ":Full")!).IsChecked == true,
            "Reopened View did not show the confirmed width.");
        Require(((ComboBox)view.EditorOf(SettingsFieldId.ReaderColorScheme + ":Photon")!).SelectedIndex == 5,
            "Reopened View missed the palette from full Settings.");
        ((Button)view.EditorOf("view.all")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!view.IsOpen && allSettings.SequenceEqual(new[] { SettingsFieldId.ReaderColorScheme }), "All settings did not open the display settings.");
        return;

        void Choose(string field, string value) =>
            ((ToggleButton)view.EditorOf(field + ":" + value)!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task CheckColorSchemesAsync(ArchivePage page, Window window, Config config, ComboBox scheme)
    {
        QuickSettingChoice[] choices = ReaderQuickSettings.ColorSchemeField.Choices.ToArray();
        Require(((IEnumerable<string>)scheme.ItemsSource!).SequenceEqual(choices.Select(choice => choice.Label)),
            "The Reader palette choices differ from Settings.");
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
                foreach (int index in Enumerable.Range(1, choices.Length - 1).Append(0))
                {
                    QuickSettingChoice choice = choices[index];
                    scheme.SelectedIndex = index;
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
