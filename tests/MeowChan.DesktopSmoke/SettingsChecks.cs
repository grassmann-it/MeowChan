using MeowChan.Testing;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

internal static class SettingsChecks
{
    private static readonly string[] FirstValidationFields =
    [
        "RecheckTimerInput", "BandwidthInput", "ParallelDownloadsInput", "ReserveInput",
        "ProductionWorkersInput", "WorkerIdleMinutesInput", "SourceHeapMiBInput", "FilterHeapMiBInput",
        "PrivateTagLimitInput", "PrivateTagFileMiBInput", "PrivateTagCustomKindLimitInput", "MediaIndexCacheMiBInput",
        "JournalStartupCacheMiBInput", "FavoriteEntryLimitInput", "FavoriteFileLimitMiBInput", "PostBookmarkLimitInput",
        "SavedSearchLimitInput", "ReaderGroupLimitInput", "ProfileRegistryLimitInput", "SourcesWatchPreviewRowsInput",
        "ExportConfirmFilesInput", "ExportConfirmGiBInput",
    ];

    private static readonly string[] SecondValidationFields =
    [
        "PosterCacheLimitMiBInput", "PosterCacheFileLimitInput", "AudioProbeCacheLimitMiBInput", "AudioProbeCacheEntriesInput",
        "ThumbnailCacheTilesInput", "GalleryImageCacheMiBInput", "GalleryPreloadAheadInput", "GalleryPreloadBehindInput",
        "ImageTileDiskCacheMiBInput", "PixelBufferReleaseSecondsInput", "ClipboardUrlLimitInput", "ClipboardTextLimitKiBInput",
        "ImportMaxFilesPerBatchInput", "ImportMaxBatchGiBInput", "ImportMaxFileMiBInput", "ImportMaxTotalFilesInput",
        "ImportCatalogLimitMiBInput", "ImportMaxTagsPerBatchInput", "ImportMaxBatchesInput", "MediaIndexMaxEntriesInput",
        "MediaIndexMaxThreadsInput",
    ];

    internal static async Task RunFieldValidationAsync(MainWindow owner, string language, bool secondHalf)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("meowchan-settings-fields-");
        string originalLanguage = Texts.Language;
        IReadOnlyList<string> fields = secondHalf ? SecondValidationFields : FirstValidationFields;
        try
        {
            await CheckFieldErrorsAsync(owner, profile, language, fields);
            Console.WriteLine($"SMOKE settings fields: language={language}; validated {fields.Count} fields.");
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            Directory.Delete(profile, recursive: true);
        }
    }

    internal static Task RunCoreAsync(MainWindow owner) => RunAsync(owner, includeFieldValidation: false);

    internal static async Task RunAsync(MainWindow owner, bool includeFieldValidation = true)
    {
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-settings-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            await CheckApplyAsync(owner, Path.Combine(profile, "apply"));
            await CheckOwnerCloseWhileBusyAsync(owner, Path.Combine(profile, "owner-close"));
            await CheckDirectSaveAsync(owner, Path.Combine(profile, "direct-save"));
            await CheckPickerAsync(owner, Path.Combine(profile, "picker"));
            await SettingsSectionChecks.RunAsync(owner, Path.Combine(profile, "sections"));
            if (includeFieldValidation)
            {
                foreach (string language in new[] { "en", "de" })
                {
                    await RunFieldValidationAsync(owner, language, secondHalf: false);
                    await RunFieldValidationAsync(owner, language, secondHalf: true);
                }
            }
            await CheckNumericBlurDraftAsync(owner, Path.Combine(profile, "blur-drafts"));
            await CheckCancelPreferencesAsync(owner, Path.Combine(profile, "cancel-preferences"));
            await CheckGalleryVolumeMergeAsync(owner, Path.Combine(profile, "gallery-volume"));
            CheckGalleryPairMigration(Path.Combine(profile, "gallery-pair-migration"));
            await CheckGalleryPlaybackDraftAsync(owner, Path.Combine(profile, "gallery-playback"));
            await CheckTaggingSettingsDraftAsync(owner, Path.Combine(profile, "tagging"));
            await CheckSavedStatusRetiredAsync(owner, Path.Combine(profile, "saved-status"));
            Console.WriteLine("SMOKE settings: pending close/duplicate protection, visible errors, validation, retry, appearance persistence/cancel and folder-picker outcomes passed.");
        }
        finally
        {
            if (Directory.Exists(profile))
                Directory.Delete(profile, recursive: true);
        }
    }

    private static async Task CheckGalleryPlaybackDraftAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        Require(config.GalleryOverlayControls && config.GalleryAutoHideControls,
            "A fresh profile must use the paired overlay/auto-hide-ON default.");
        config.VideoVolume = 70;
        config.SaveConfig(profile);
        int commits = 0;
        SettingsWindow window = new(config, candidate =>
        {
            config.CopySettingsFieldsFrom(candidate);
            config.SaveConfig(profile);
            commits++;
            return Task.CompletedTask;
        });
        Task dialog = window.ShowDialog(owner);
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            await SettingsSectionChecks.OpenAsync(window.Editor, "settings.reading-media");
            window.Editor.SelectedGalleryPlaybackMode = window.Editor.GalleryPlaybackModeChoices.Single(choice => choice.Value == "Slideshow");
            NumericUpDown seconds = window.Editor.FindControl<NumericUpDown>("GallerySlideshowSecondsInput")!;
            seconds.Text = "invalid duration";
            await SettingsSectionChecks.OpenAsync(window.Editor, "settings.downloads");
            Click(window.Editor.FindControl<Button>("SaveSettingsButton")!);
            await WaitUntilAsync(() => window.Editor.FindControl<TextBlock>("GallerySlideshowSecondsInputError")!.IsEffectivelyVisible);
            Require(commits == 0 && window.IsVisible, "Invalid slideshow duration was saved or discarded.");
            seconds.Text = "9";
            window.Editor.GalleryMediaFocus = false;
            window.Editor.GalleryOverlayControls = true;
            Require(window.Editor.GalleryOverlayControls && window.Editor.GalleryAutoHideControls,
                "Overlay ON did not immediately pair auto-hide ON in the settings draft.");
            window.Editor.GalleryAutoHideControls = false; // Legacy property remains an explicit paired alias.
            Require(!window.Editor.GalleryOverlayControls && !window.Editor.GalleryAutoHideControls,
                "Legacy auto-hide OFF left an inconsistent overlay draft.");
            window.Editor.GalleryAutoHideControls = true;
            Require(window.Editor.GalleryOverlayControls && window.Editor.GalleryAutoHideControls,
                "Legacy auto-hide ON failed to enable the same pair.");
            window.Editor.GalleryOverlayPostContext = true;
            window.UpdateLayout();
            ToggleSwitch[] controlsChoices = window.Editor.GetVisualDescendants().OfType<ToggleSwitch>()
                .Where(c => c.Name is "GalleryOverlayControlsInput" or "GalleryAutoHideControlsInput")
                .Where(c => c.IsEffectivelyVisible).ToArray();
            Require(controlsChoices.Length == 1 && controlsChoices[0].IsEffectivelyEnabled
                && controlsChoices[0].IsChecked == true,
                "Settings must expose exactly one paired controls/auto-hide choice, independent of MediaFocus.");
            config.VideoVolume = 29; // An independent live adjustment while the editor is open.
            config.SaveConfig(profile);
            Click(window.Editor.FindControl<Button>("SaveSettingsButton")!);
            await WaitUntilAsync(() => !window.IsVisible);
            await dialog;
            Config loaded = Config.LoadConfig(profile);
            Require(commits == 1 && loaded.GalleryPlaybackMode == "Slideshow" && loaded.GallerySlideshowSeconds == 9
                && !loaded.GalleryMediaFocus && loaded.GalleryOverlayControls && loaded.GalleryAutoHideControls
                && loaded.GalleryOverlayPostContext && loaded.VideoVolume == 29,
                "The gallery settings commit lost a chosen field or overwrote a newer volume.");
            string committed = File.ReadAllText(Path.Combine(profile, "settings.json"));
            SettingsWindow cancel = new(loaded);
            Task cancelled = cancel.ShowDialog(owner);
            try
            {
                await WaitUntilAsync(() => cancel.IsVisible);
                cancel.Editor.SelectedGalleryPlaybackMode = cancel.Editor.GalleryPlaybackModeChoices.Single(choice => choice.Value == "Manual");
                cancel.Editor.GalleryMediaFocus = true;
                cancel.Editor.GalleryOverlayControls = false;
                Require(!cancel.Editor.GalleryAutoHideControls, "Cancelled draft was not paired OFF.");
                Click(cancel.Editor.FindControl<Button>("CancelSettingsButton")!);
                await cancelled;
                Require(File.ReadAllText(Path.Combine(profile, "settings.json")) == committed,
                    "Cancelling gallery playback preferences wrote the draft.");
            }
            finally { if (cancel.IsVisible) cancel.CloseWithoutAsking(); await cancelled; }
        }
        finally { if (window.IsVisible) window.CloseWithoutAsking(); await dialog; }
        Console.WriteLine("SMOKE gallery settings: duration validation, single paired overlay/auto-hide, legacy migration, profile commit, concurrent volume and discard passed.");
    }

    // PT7: the Tagging group of the Reading and media page: defaults, the card slots swap instead of repeating, a bad number is refused
    // with its own error line, and a save writes the numbers, the card choice and the start choice (and only the start choice when changed).
    private static async Task CheckTaggingSettingsDraftAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        Require(config.TagStampSize == 9 && config.TagQueueWalkWindow == 200 && config.TaggingCardCount == 5 && !config.TaggingCardsDefault,
            "A fresh profile lost a tagging default.");
        config.SaveConfig(profile);
        int commits = 0;
        SettingsWindow window = new(config, candidate =>
        {
            config.CopySettingsFieldsFrom(candidate);
            config.SaveConfig(profile);
            commits++;
            return Task.CompletedTask;
        });
        Task dialog = window.ShowDialog(owner);
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            SettingsEditor editor = window.Editor;
            await SettingsSectionChecks.OpenAsync(editor, "settings.reading-media");
            Require(editor.FindControl<Control>("SettingsTaggingHeading") != null && editor.TaggingCardChoices.Count == 10,
                "The Tagging group or its card choices are missing.");
            Require(string.Join(",", new[] { editor.SelectedTaggingCard1, editor.SelectedTaggingCard2, editor.SelectedTaggingCard3,
                editor.SelectedTaggingCard4, editor.SelectedTaggingCard5 }.Select(choice => choice?.Value)) == "back,skip,favorite,stamp,done",
                "The card slots do not show the default cards.");
            // Card 3 takes "back" (card 1's decision): the two swap and no decision is ever twice.
            editor.SelectedTaggingCard3 = editor.TaggingCardChoices.Single(choice => choice.Value == "back");
            Require(editor.SelectedTaggingCard1?.Value == "favorite" && editor.SelectedTaggingCard3?.Value == "back",
                "Choosing a decision another card has did not swap the two cards.");
            editor.TagStampSize = 12;
            editor.TagQueueWalkWindow = 50;
            editor.TaggingCardCount = 3;
            editor.TaggingCardsDefault = true;
            NumericUpDown stamp = editor.FindControl<NumericUpDown>("TagStampSizeInput")!;
            stamp.Text = "not a number";
            Click(editor.FindControl<Button>("SaveSettingsButton")!);
            await WaitUntilAsync(() => editor.FindControl<TextBlock>("TagStampSizeInputError")!.IsEffectivelyVisible);
            Require(commits == 0 && window.IsVisible, "An invalid stamp size was saved or discarded.");
            stamp.Text = "12";
            Click(editor.FindControl<Button>("SaveSettingsButton")!);
            await WaitUntilAsync(() => !window.IsVisible);
            await dialog;
            Config loaded = Config.LoadConfig(profile);
            Require(commits == 1 && loaded.TagStampSize == 12 && loaded.TagQueueWalkWindow == 50 && loaded.TaggingCardCount == 3
                && loaded.TaggingCardsDefault && string.Join(",", loaded.TaggingCards) == "favorite,skip,back,stamp,done",
                "The tagging settings commit lost a chosen field.");
        }
        finally { if (window.IsVisible) window.CloseWithoutAsking(); await dialog; }
        Console.WriteLine("SMOKE tagging settings: defaults, swapping card slots, own error line, commit of stamp size, walk window, card count, card choice and start choice passed.");
    }

    private static void CheckGalleryPairMigration(string profile)
    {
        // Raw legacy JSON is intentional: SaveConfig would normalize before the load under test.
        foreach (var (overlay, autoHide) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            string path = Path.Combine(profile, $"{overlay}-{autoHide}");
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new
            { GalleryOverlayControls = overlay, GalleryAutoHideControls = autoHide, VideoStartMuted = false }));
            Config loaded = Config.LoadConfig(path);
            Require(loaded.GalleryOverlayControls == overlay && loaded.GalleryAutoHideControls == overlay,
                "Legacy overlay choice was not authoritative when migrating the controls pair.");
            Require(!loaded.VideoStartMuted, "Pair migration changed the explicit audio start policy.");
            loaded.SaveConfig(path);
            Config reopened = Config.LoadConfig(path);
            Require(reopened.GalleryOverlayControls == overlay && reopened.GalleryAutoHideControls == overlay,
                "Saving/reopening the migrated controls pair changed its effective choice.");
        }
        Config defaults = Config.LoadConfig(Path.Combine(profile, "defaults"));
        Require(defaults.GalleryOverlayControls && defaults.GalleryAutoHideControls,
            "A fresh profile no longer defaults to paired overlay/auto-hide ON.");
    }

    private static async Task CheckGalleryVolumeMergeAsync(MainWindow owner, string profile)
    {
        foreach (bool editVolume in new[] { false, true })
        {
            string currentProfile = Path.Combine(profile, editVolume ? "edited" : "unchanged");
            Config config = Config.LoadConfig(currentProfile);
            config.VideoVolume = 70;
            config.SaveConfig(currentProfile);
            int commits = 0;
            SettingsWindow window = new(config, candidate =>
            {
                config.CopySettingsFieldsFrom(candidate);
                config.SaveConfig(currentProfile);
                commits++;
                return Task.CompletedTask;
            });
            Task dialog = window.ShowDialog(owner);
            try
            {
                await WaitUntilAsync(() => window.IsVisible && window.Editor.Bounds.Width > 0);
                // The open editor retains its original draft while the gallery
                // publishes a newer direct volume preference on the shared config.
                config.VideoVolume = 29;
                config.SaveConfig(currentProfile);
                if (editVolume) window.Editor.VideoVolume = 0;
                Click(window.Editor.FindControl<Button>("SaveSettingsButton")!);
                await WaitUntilAsync(() => !window.IsVisible);
                await dialog;
                int expected = editVolume ? 0 : 29;
                Require(commits == 1 && config.VideoVolume == expected
                    && Config.LoadConfig(currentProfile).VideoVolume == expected,
                    "An open settings draft lost the newer gallery volume or ignored an explicit volume edit.");
            }
            finally
            {
                if (window.IsVisible) window.CloseWithoutAsking();
                await dialog;
            }
        }
        Console.WriteLine("SMOKE gallery volume: unchanged settings draft preserves direct preference; explicit mute-volume edit persists.");
    }

    private static async Task CheckNumericBlurDraftAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        int commits = 0;
        SettingsWindow window = new SettingsWindow(config, _ => { commits++; return Task.CompletedTask; });
        Task dialog = window.ShowDialog(owner);
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            Button save = window.Editor.FindControl<Button>("SaveSettingsButton")!;
            foreach (var rejected in new (string Field, string Raw)[] { ("RecheckTimerInput", "invalid draft"),
                ("RecheckTimerInput", "0"), ("RecheckTimerInput", "60.5"), ("ProductionWorkersInput", "9") })
            {
                Console.WriteLine($"SMOKE settings blur begin: field={rejected.Field}; raw='{rejected.Raw}'.");
                window.Editor.CancelChanges();
                await SettingsSectionChecks.OpenFieldAsync(window.Editor, rejected.Field);
                NumericUpDown number = window.Editor.FindControl<NumericUpDown>(rejected.Field)!;
                for (var parent = number.Parent; parent != null; parent = parent.Parent)
                    if (parent is Expander group) group.IsExpanded = true;
                window.UpdateLayout();
                number.ApplyTemplate();
                number.BringIntoView();
                TextBox input = number.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == "PART_TextBox");
                await WaitUntilAsync(() => input.IsEffectivelyVisible && input.Bounds.Height > 0);
                input.Focus();
                decimal? previousValue = number.Value;
                input.Text = rejected.Raw;
                await WaitUntilAsync(() => number.Text == rejected.Raw);
                if (rejected.Raw != "60.5")
                    Require(number.Value == previousValue, "The raw/model mismatch fixture did not retain the last accepted numeric value.");
                save.Focus(); // A genuine click changes focus before raising Click.
                Require(number.Text == rejected.Raw, "Leaving the numeric text box silently replaced its rejected draft.");
                foreach (string part in new[] { "PART_IncreaseButton", "PART_DecreaseButton" })
                {
                    Button spinner = number.GetVisualDescendants().OfType<Button>().Single(button => button.Name == part);
                    spinner.Focus();
                    Require(spinner.IsFocused && number.Text == rejected.Raw && input.Text == rejected.Raw,
                        "Explicit spinner focus redirected to the editor or replaced a rejected draft.");
                    save.Focus();
                }
                Click(save);
                TextBlock error = window.Editor.FindControl<TextBlock>(rejected.Field + "Error")!;
                await WaitUntilAsync(() => error.IsEffectivelyVisible && input.IsFocused);
                Require(number.Text == rejected.Raw && input.Text == rejected.Raw && commits == 0 && !window.Editor.HasErrorDetails,
                    "Saving/revealing an invalid raw number corrected it, committed it or produced a storage error.");
                input.Focus();
                Require(number.Text == rejected.Raw, "Refocusing the same numeric editor changed its invalid draft.");
                Console.WriteLine($"SMOKE settings blur passed: field={rejected.Field}; raw='{number.Text}'; value={number.Value}; commits={commits}.");
            }
            window.Editor.CancelChanges();
            await SettingsSectionChecks.OpenAsync(window.Editor, "settings.downloads");
            NumericUpDown timer = window.Editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            TextBox validInput = timer.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == "PART_TextBox");
            validInput.Focus();
            validInput.Text = "120";
            save.Focus();
            Click(save);
            await dialog.WaitAsync(TimeSpan.FromSeconds(5));
            Require(commits == 1 && config.RecheckTimer == 120, "Preserving rejected drafts changed valid numeric commit behavior.");
        }
        finally
        {
            if (window.IsVisible) window.CloseWithoutAsking();
            await dialog;
        }
    }

    private static async Task CheckFieldErrorsAsync(MainWindow owner, string profile, string language,
        IReadOnlyList<string> fields)
    {
        Config config = Config.LoadConfig(profile);
        int commits = 0;
        SettingsWindow window = new SettingsWindow(config, _ => { commits++; return Task.CompletedTask; });
        Task dialog = window.ShowDialog(owner);
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            Texts.SetLanguage(language);
            foreach (string name in fields)
            {
                Console.WriteLine($"SMOKE settings field begin: language={language}; field={name}; window={window.Bounds}; state={window.WindowState}.");
                window.Editor.CancelChanges();
                await SettingsSectionChecks.OpenFieldAsync(window.Editor, name);
                NumericUpDown input = window.Editor.FindControl<NumericUpDown>(name)!;
                List<Expander> groups = new();
                for (var parent = input.Parent; parent != null; parent = parent.Parent)
                    if (parent is Expander group) { groups.Add(group); group.IsExpanded = true; }
                window.UpdateLayout();
                input.ApplyTemplate();
                TextBox editingSurface = input.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == "PART_TextBox");
                decimal? previousValue = input.Value;
                editingSurface.Focus();
                editingSurface.Text = "invalid draft";
                // App changes the vendor locale before the editor's Texts handler.
                // Preserve raw text even before Save has created a field error.
                Texts.SetLanguage(language == "en" ? "de" : "en");
                Require(input.Text == "invalid draft" && !window.Editor.HasError && commits == 0,
                    "The vendor locale refresh replaced an unvalidated numeric draft or committed it.");
                Texts.SetLanguage(language);
                Require(input.Text == "invalid draft", "Restoring the vendor locale replaced an unvalidated numeric draft.");
                // Users enter text in an existing editor, then may hide its group.
                // Save must reopen that group and restore the actual editing focus.
                await SettingsSectionChecks.OpenAsync(window.Editor, "settings.interface");
                foreach (Expander group in groups) group.IsExpanded = false;
                window.UpdateLayout();
                Button save = window.Editor.FindControl<Button>("SaveSettingsButton")!;
                save.Focus();
                Click(save);
                TextBlock error = window.Editor.FindControl<TextBlock>(name + "Error")!;
                try
                {
                    await WaitUntilAsync(() => !window.Editor.IsBusy && error.IsEffectivelyVisible
                        && (input.IsFocused || input.IsKeyboardFocusWithin));
                }
                catch
                {
                    ScrollViewer scroll = window.Editor.FindControl<ScrollViewer>("SettingsScrollViewer")!;
                    TextBox? inner = input.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(text => text.Name == "PART_TextBox");
                    Console.WriteLine($"SMOKE settings field failure: language={language}; field={name}; raw='{input.Text}'; value={input.Value}; busy={window.Editor.IsBusy}; error='{error.Text}'; hasError={window.Editor.HasError}; details='{window.Editor.ErrorDetails}'; commits={commits}.");
                    Console.WriteLine($"SMOKE settings field geometry: window={window.Bounds}; input={input.Bounds}; inputVisible={input.IsEffectivelyVisible}; inputEnabled={input.IsEffectivelyEnabled}; inputOrigin={input.TranslatePoint(default, scroll)}; error={error.Bounds}; errorVisible={error.IsEffectivelyVisible}; errorOrigin={error.TranslatePoint(default, scroll)}; scroll={scroll.Bounds}; viewport={scroll.Viewport}; offset={scroll.Offset}.");
                    Console.WriteLine($"SMOKE settings field focus: focused={window.FocusManager?.GetFocusedElement()}; rootFocused={input.IsFocused}; rootFocusWithin={input.IsKeyboardFocusWithin}; innerExists={inner != null}; innerFocused={inner?.IsFocused}; innerVisible={inner?.IsEffectivelyVisible}; innerBounds={inner?.Bounds}; innerRaw='{inner?.Text}'.");
                    foreach (Expander group in input.GetVisualAncestors().OfType<Expander>())
                        Console.WriteLine($"SMOKE settings field ancestor: header='{group.Header}'; expanded={group.IsExpanded}; visible={group.IsEffectivelyVisible}; bounds={group.Bounds}.");
                    Program.CaptureWindow(window, $"smoke-settings-field-failure-{language}-{name}.png");
                    throw;
                }
                Console.WriteLine($"SMOKE settings field passed: language={language}; field={name}; raw='{input.Text}'.");
                Require(window.IsVisible && input.GetVisualDescendants().OfType<TextBox>().Any(text => text.Name == "PART_TextBox" && text.IsFocused),
                    "Revealing validation did not focus the materialized numeric text box.");
                Require(commits == 0 && input.Text == "invalid draft" && input.Value == previousValue,
                    "Invalid field text was committed/corrected or changed its last accepted numeric value.");
                Require(window.Editor.GetVisualDescendants().OfType<TextBlock>()
                    .Count(text => text.Name?.EndsWith("InputError") == true && text.IsVisible) == 1,
                    "An invalid field marked unrelated settings fields.");
                if (name == "ReserveInput")
                {
                    string alternate = language == "en" ? "de" : "en";
                    Texts.SetLanguage(alternate);
                    await WaitUntilAsync(() => error.Text?.Contains(window.Editor.ReserveLabel) == true
                        && Avalonia.Automation.AutomationProperties.GetHelpText(input) == error.Text);
                    Require(input.Text == "invalid draft", "Translating a field error changed its invalid draft text.");
                    Texts.SetLanguage(language);
                    Require(input.Text == "invalid draft", "Restoring the UI language changed its invalid draft text.");
                }
                Require(Avalonia.Automation.AutomationProperties.GetHelpText(input) == error.Text,
                    "The input's accessible help did not identify its validation error.");
                Point? position = error.TranslatePoint(default, window.Editor.FindControl<ScrollViewer>("SettingsScrollViewer")!);
                Require(position.HasValue && position.Value.Y >= -1, "The field error stayed above the scroll viewport.");
            }
            window.Editor.CancelChanges();
            await WaitUntilAsync(() => Avalonia.Automation.AutomationProperties.GetHelpText(window.Editor.FindControl<NumericUpDown>("ReserveInput")!)
                == window.Editor.ReserveInputHelp);
            Require(Avalonia.Automation.AutomationProperties.GetHelpText(window.Editor.FindControl<NumericUpDown>("ReserveInput")!)?.Contains(window.Editor.ReserveHint) == true,
                "Discard removed the reserve explanation from accessible help.");
            foreach ((string advanced, string hint) in new[]
            {
                ("ProductionWorkersInput", window.Editor.ProductionWorkersHint),
                ("WorkerIdleMinutesInput", window.Editor.WorkerIdleMinutesHint),
                ("SourceHeapMiBInput", window.Editor.SourceHeapMiBHint),
                ("FilterHeapMiBInput", window.Editor.FilterHeapMiBHint)
            })
                Require(Avalonia.Automation.AutomationProperties.GetHelpText(window.Editor.FindControl<NumericUpDown>(advanced)!)?.Contains(hint) == true,
                    "Discard or a language change removed the advanced worker budget explanation for " + advanced + ".");
            Require(!window.Editor.HasError && !window.Editor.HasErrorDetails, "Discard retained validation or technical error state.");
        }
        finally
        {
            if (window.IsVisible) window.CloseWithoutAsking();
            await dialog;
        }
    }

    private static async Task CheckApplyAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        config.DownloadPath = Path.Combine(profile, "downloads");
        config.SaveConfig();
        string original = File.ReadAllText(Path.Combine(profile, "settings.json"));
        TaskCompletionSource pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task applyResult = pending.Task;
        int applies = 0;
        SettingsWindow window = new SettingsWindow(config, async candidate =>
        {
            applies++;
            await applyResult;
            candidate.SaveConfig();
        });
        Task dialog = window.ShowDialog(owner);
        Exception? failureBeforeCleanup = null;
        try
        {
            await WaitUntilAsync(() => window.IsVisible && window.Bounds.Width > 0);
            NumericUpDown timer = window.Editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            Require(timer.Maximum == 4294967, "Settings allowed a timer above the runtime limit.");
            window.Editor.RecheckTimer = 120;
            SetAppearance(window);
            Button save = await WaitForButtonAsync(window, "Save & Close");
            Click(save);
            Require(window.Editor.IsBusy && !save.IsEffectivelyEnabled && applies == 1, "Pending settings apply did not disable the form.");
            Click(save);
            Require(applies == 1, "A duplicate save entered the pending callback twice.");
            Func<WindowCloseReason, bool> requestClose = window.PlatformImpl?.Closing
                ?? throw new InvalidOperationException("Settings native close callback is missing.");
            Require(requestClose(WindowCloseReason.WindowClosing), "Native close was allowed during a pending settings apply.");
            Require(window.IsVisible && !dialog.IsCompleted, "Pending settings dialog closed before apply completed.");
            pending.SetException(new IOException("Synthetic settings apply failure."));
            await WaitUntilAsync(() => !window.Editor.IsBusy && window.Editor.HasError);
            Require(window.IsVisible && !dialog.IsCompleted, "Apply failure closed the settings dialog.");
            Require(window.Editor.HasErrorDetails && window.Editor.ErrorDetails!.Contains("Synthetic settings apply failure.")
                && !window.Editor.FindControl<Expander>("SettingsErrorDetails")!.IsExpanded,
                "Save failure did not retain its technical details behind an explicit expander.");
            Require(config.RecheckTimer == 60, "Apply failure changed the live configuration.");
            Require(config.Theme == "Dark" && config.WorkspaceMode == "Simple" && config.Language == "en" && !config.CompactDensity,
                "Apply failure changed live appearance preferences.");
            Require(File.ReadAllText(Path.Combine(profile, "settings.json")) == original, "The dialog saved settings before its apply callback committed.");
            await AssertErrorInViewportAsync(window);

            Require(window.Editor.FindControl<TextBlock>("BandwidthUnlimitedStatus") == null,
                "Settings kept a loose unlimited line beneath the bandwidth input.");
            TextBlock bandwidthHint = window.Editor.FindControl<TextBlock>("BandwidthHintText")!;
            await WaitUntilAsync(() => bandwidthHint.IsVisible);
            Require(bandwidthHint.Text?.Contains(Texts.T("settings.bandwidthUnlimited"), StringComparison.Ordinal) == true,
                "Settings did not explain zero as unlimited in the bandwidth description.");

            (string Field, Action Edit)[] invalidEdits =
            {
                ("RecheckTimerInput", () => window.Editor.RecheckTimer = null),
                ("RecheckTimerInput", () => window.Editor.RecheckTimer = 60.5m),
                ("ParallelDownloadsInput", () => window.Editor.MaxParallelDownloads = 1.5m),
                ("BandwidthInput", () => window.Editor.BandwidthLimiterMB = -1),
                ("BandwidthInput", () => window.Editor.BandwidthLimiterMB = 8796093022208m)
            };
            foreach (var invalid in invalidEdits)
            {
                window.Editor.RecheckTimer = 120;
                window.Editor.MaxParallelDownloads = 3;
                window.Editor.BandwidthLimiterMB = 2;
                invalid.Edit();
                decimal? rejectedModel = invalid.Field == "RecheckTimerInput" ? window.Editor.RecheckTimer
                    : invalid.Field == "ParallelDownloadsInput" ? window.Editor.MaxParallelDownloads : window.Editor.BandwidthLimiterMB;
                Click(save);
                await WaitUntilAsync(() => !window.Editor.IsBusy);
                TextBlock fieldError = window.Editor.FindControl<TextBlock>(invalid.Field + "Error")!;
                await WaitUntilAsync(() => fieldError.IsEffectivelyVisible);
                Require(window.Editor.HasError && !window.Editor.HasErrorDetails && applies == 1,
                    "An invalid setting entered the commit callback or became a technical storage error.");
                decimal? retainedModel = invalid.Field == "RecheckTimerInput" ? window.Editor.RecheckTimer
                    : invalid.Field == "ParallelDownloadsInput" ? window.Editor.MaxParallelDownloads : window.Editor.BandwidthLimiterMB;
                Require(retainedModel == rejectedModel, "Revealing a direct model validation error corrected its draft value.");
                Require(config.RecheckTimer == 60 && config.MaxParallelDownloads == 5, "An invalid setting changed the live configuration.");
            }

            window.Editor.RecheckTimer = 120;
            window.Editor.MaxParallelDownloads = 3;
            window.Editor.BandwidthLimiterMB = 0;
            await WaitUntilAsync(() => bandwidthHint.IsVisible);
            Require(bandwidthHint.IsVisible && bandwidthHint.Text?.Contains(Texts.T("settings.bandwidthUnlimited"), StringComparison.Ordinal) == true,
                "Settings did not label zero as unlimited in the bandwidth description.");
            window.Editor.JournalStartupCacheMiB = 64;
            applyResult = Task.CompletedTask;
            Click(save);
            await dialog.WaitAsync(TimeSpan.FromSeconds(5));
            Require(applies == 2 && !window.IsVisible && !window.Editor.IsBusy, "Successful settings retry did not close exactly once.");
            Require(config.RecheckTimer == 120 && config.MaxParallelDownloads == 3, "Successful settings apply did not update the live configuration.");
            Require(Config.LoadConfig(profile).RecheckTimer == 120, "Successful settings apply did not commit the isolated profile.");
            Config saved = Config.LoadConfig(profile);
            Require(config.BandwidthLimiter == 0 && saved.BandwidthLimiter == 0,
                "Settings did not persist unlimited bandwidth as zero.");
            Require(config.JournalStartupCacheMiB == 64 && saved.JournalStartupCacheMiB == 64,
                "Successful settings apply did not persist the work journal startup cache budget.");
            Require(config.Theme == "Light" && config.WorkspaceMode == "Advanced" && config.Language == "de" && config.CompactDensity
                && saved.Theme == "Light" && saved.WorkspaceMode == "Advanced" && saved.Language == "de" && saved.CompactDensity,
                "Successful settings apply did not persist all appearance preferences.");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                pending.TrySetCanceled();
                if (window.IsVisible)
                {
                    await WaitUntilAsync(() => !window.Editor.IsBusy);
                    window.CloseWithoutAsking();
                }
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SettingsChecks: " + exception));
        }
    }

    private static async Task CheckCancelPreferencesAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        config.SaveConfig();
        string original = File.ReadAllText(Path.Combine(profile, "settings.json"));
        int applies = 0;
        SettingsWindow window = new SettingsWindow(config, candidate =>
        {
            applies++;
            return Task.CompletedTask;
        });
        Task dialog = window.ShowDialog(owner);
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            SetAppearance(window);
            string originalTitle = window.Title ?? string.Empty;
            Texts.SetLanguage("de");
            await WaitUntilAsync(() => window.Title != originalTitle && window.Editor.SelectedLanguage?.Code == "de");
            Require(window.Editor.SelectedTheme?.Value == "Light" && window.Editor.SelectedWorkspaceMode?.Value == "Advanced" && window.Editor.CompactDensity,
                "Changing language while settings were open discarded pending appearance edits.");
            Click(FindButton(window, "Cancel"));
            await dialog.WaitAsync(TimeSpan.FromSeconds(5));
            Require(applies == 0 && config.Theme == "Dark" && config.WorkspaceMode == "Simple"
                && config.Language == "en" && !config.CompactDensity,
                "Cancelling appearance edits changed live settings or invoked apply.");
            Require(File.ReadAllText(Path.Combine(profile, "settings.json")) == original,
                "Cancelling appearance edits changed persisted settings.");
        }
        finally
        {
            Texts.SetLanguage("en");
            if (window.IsVisible)
                window.CloseWithoutAsking();
        }
    }

    private static void SetAppearance(SettingsWindow window)
    {
        window.Editor.FindControl<ComboBox>("ThemeInput")!.SelectedItem = window.Editor.ThemeChoices.Single(choice => choice.Value == "Light");
        window.Editor.FindControl<ComboBox>("WorkspaceModeInput")!.SelectedItem = window.Editor.WorkspaceChoices.Single(choice => choice.Value == "Advanced");
        window.Editor.FindControl<ComboBox>("LanguageInput")!.SelectedItem = window.Editor.LanguageChoices.Single(choice => choice.Code == "de");
        window.Editor.FindControl<ToggleSwitch>("CompactDensityInput")!.IsChecked = true;
        Require(window.Editor.SelectedTheme?.Value == "Light" && window.Editor.SelectedWorkspaceMode?.Value == "Advanced"
            && window.Editor.SelectedLanguage?.Code == "de" && window.Editor.CompactDensity,
            "Appearance controls did not update the detached settings edit.");
    }

    // X1: the success message belongs to the saved draft only. A later real edit retires it; save restores it.
    private static async Task CheckSavedStatusRetiredAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        config.DownloadPath = Path.Combine(profile, "downloads");
        using SettingsEditor editor = new(config, async candidate => { await Task.Yield(); candidate.SaveConfig(); });
        Window host = new() { Width = 900, Height = 700, Content = editor };
        host.Show(owner);
        string originalLanguage = Texts.Language;
        try
        {
            await WaitUntilAsync(() => editor.Bounds.Width > 0);
            TextBlock status = editor.FindControl<TextBlock>("SettingsFooterStatusText")!;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;

            Task WaitForStatusAsync(string key, string language)
            {
                string expected = Texts.T(key);
                return WaitUntilAsync(() => Texts.Language == language && !editor.IsBusy
                    && editor.StatusMessage == expected && editor.BusyStatusMessage == expected
                    && status.IsEffectivelyVisible && status.Bounds.Width > 0 && status.Bounds.Height > 0
                    && status.Text == expected,
                    () => $"language={Texts.Language} (expected {language}), busy={editor.IsBusy}, expected='{expected}', "
                        + $"model='{editor.StatusMessage}', footer model='{editor.BusyStatusMessage}', "
                        + $"footer visible={status.IsEffectivelyVisible}, bounds={status.Bounds}, footer text='{status.Text}'");
            }

            Require(editor.StatusMessage != Texts.T("settings.saved"), "A fresh editor claims saved settings.");
            editor.RecheckTimer = 125;
            Require(editor.StatusMessage != Texts.T("settings.saved"), "An edit before any save claims saved settings.");
            Click(save);
            await WaitForStatusAsync("settings.saved", originalLanguage);
            Require(Config.LoadConfig(profile).RecheckTimer == 125, "Saved status without the first value on disk.");

            string translatedLanguage = originalLanguage == "de" ? "en" : "de";
            Texts.SetLanguage(translatedLanguage);
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            await WaitForStatusAsync("settings.saved", translatedLanguage);
            Texts.SetLanguage(originalLanguage);
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            await WaitForStatusAsync("settings.saved", originalLanguage);

            await SettingsSectionChecks.OpenAsync(editor, "settings.downloads");
            NumericUpDown timer = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            _ = SettingsSectionChecks.NumericEditingSurface(editor, timer);
            await WaitForStatusAsync("settings.saved", originalLanguage);
            timer.SetCurrentValue(NumericUpDown.ValueProperty, 130m);
            await WaitUntilAsync(() => editor.RecheckTimer == 130m);
            await WaitForStatusAsync("settings.unsaved", originalLanguage);
            Require(Config.LoadConfig(profile).RecheckTimer == 125, "Editing the timer wrote the draft before Save.");
            editor.ShowShortcutHelp = !editor.ShowShortcutHelp;
            Click(save);
            await WaitForStatusAsync("settings.saved", originalLanguage);
            Require(Config.LoadConfig(profile).RecheckTimer == 130, "Saved status without the persisted value.");
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            host.Close();
        }
    }

    private static async Task CheckDirectSaveAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        config.DownloadPath = Path.Combine(profile, "downloads");
        Directory.CreateDirectory(Path.Combine(profile, "settings.json"));
        SettingsWindow window = new SettingsWindow(config);
        Task dialog = window.ShowDialog(owner);
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            window.Editor.RecheckTimer = 120;
            Button save = await WaitForButtonAsync(window, "Save & Close");
            Click(save);
            await WaitUntilAsync(() => !window.Editor.IsBusy && window.Editor.HasError);
            Require(window.IsVisible && config.RecheckTimer == 60, "Direct save failure closed the dialog or changed live settings.");
            Require(Directory.Exists(Path.Combine(profile, "settings.json")), "Direct save failure replaced an unreadable settings path.");
            await AssertErrorInViewportAsync(window);
            Directory.Delete(Path.Combine(profile, "settings.json"));
            Click(await WaitForButtonAsync(window, "Save & Close"));
            // After a failed save the settings window can still be releasing
            // its pages after the retry has already committed the file.
            await dialog.WaitAsync(TimeSpan.FromSeconds(30));
            Require(!window.IsVisible, "The successfully retried settings dialog stayed open.");
            Require(config.RecheckTimer == 120 && Config.LoadConfig(profile).RecheckTimer == 120, "Direct save retry failed to commit settings.");
        }
        finally
        {
            if (window.IsVisible)
                window.CloseWithoutAsking();
        }
    }

    private static async Task CheckOwnerCloseWhileBusyAsync(MainWindow owner, string profile)
    {
        Config config = Config.LoadConfig(profile);
        TaskCompletionSource pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Window parent = new Window { Title = "Settings owner-close fixture", Width = 480, Height = 480 };
        parent.Show(owner);
        SettingsWindow window = new SettingsWindow(config, candidate => pending.Task);
        Task dialog = window.ShowDialog(parent);
        Exception? failureBeforeCleanup = null;
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            window.Editor.RecheckTimer = 120;
            Click(FindButton(window, "Save & Close"));
            Require(window.Editor.IsBusy, "Owner-close fixture did not enter pending settings apply.");
            parent.Close();
            await dialog.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!parent.IsVisible && !window.IsVisible, "A busy settings dialog blocked its owner from closing.");
            pending.SetException(new IOException("Apply finished after its owner closed."));
            await WaitUntilAsync(() => !window.Editor.IsBusy);
            Require(config.RecheckTimer == 60, "An apply failure after owner close changed live settings.");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                pending.TrySetCanceled();
                await WaitUntilAsync(() => !window.Editor.IsBusy);
                if (window.IsVisible)
                    window.CloseWithoutAsking();
                if (parent.IsVisible)
                    parent.Close();
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SettingsChecks: " + exception));
        }
    }

    internal static async Task CheckPickerAsync(MainWindow owner, string profile)
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        FixtureStorageProvider provider = new FixtureStorageProvider();
        AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new FixtureStorageProviderFactory(provider));
        Config config = Config.LoadConfig(profile);
        string originalPath = Path.Combine(profile, "original");
        config.DownloadPath = originalPath;
        SettingsWindow window = new SettingsWindow(config);
        Task dialog = window.ShowDialog(owner);
        bool wrongThread = false;
        window.Editor.PropertyChanged += (object? sender, PropertyChangedEventArgs args) =>
        {
            if (args.PropertyName == nameof(SettingsEditor.DownloadPath) && !Dispatcher.UIThread.CheckAccess())
                wrongThread = true;
        };
        TaskCompletionSource<IReadOnlyList<IStorageFolder>> pending = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? failureBeforeCleanup = null;
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            await SettingsSectionChecks.OpenAsync(window.Editor, "settings.downloads");
            Button browse = FindButton(window, "Browse");
            provider.CanPickFolder = false;
            Click(browse);
            Require(window.Editor.HasError && !window.Editor.IsBusy && provider.PickerCalls == 0, "Unavailable picker was not handled without starting a dialog.");
            await AssertErrorInViewportAsync(window);

            provider.CanPickFolder = true;
            provider.Result = cancelled.Task;
            Click(browse);
            await WaitUntilAsync(() => provider.PickerCalls == 1 && window.Editor.IsBusy);
            cancelled.SetResult(Array.Empty<IStorageFolder>());
            await WaitUntilAsync(() => !window.Editor.IsBusy);
            Require(!window.Editor.HasError && window.Editor.DownloadPath == originalPath && config.DownloadPath == originalPath,
                "Cancelling the folder picker changed settings or reported an error.");

            provider.Result = Task.FromException<IReadOnlyList<IStorageFolder>>(new IOException("Synthetic folder picker failure."));
            Click(browse);
            await WaitUntilAsync(() => !window.Editor.IsBusy);
            Require(window.Editor.HasError && !window.Editor.IsBusy && window.Editor.DownloadPath == originalPath, "Folder picker failure was not shown without changing the path.");
            await AssertErrorInViewportAsync(window);

            provider.Result = pending.Task;
            Click(browse);
            await WaitUntilAsync(() => provider.PickerCalls == 3);
            Require(window.Editor.IsBusy && !browse.IsEffectivelyEnabled, "Pending folder picker did not disable the form.");
            int calls = provider.PickerCalls;
            Click(browse);
            Require(provider.PickerCalls == calls, "Pending folder picker was opened twice.");
            Require(window.PlatformImpl!.Closing!(WindowCloseReason.WindowClosing), "Pending folder picker allowed its parent dialog to close.");
            string selectedPath = Path.Combine(profile, "selected");
            using FixtureStorageFolder selected = new(new Uri(selectedPath));
            await Task.Run(() => pending.SetResult(new IStorageFolder[] { selected }));
            await WaitUntilAsync(() => !window.Editor.IsBusy);
            Require(window.Editor.DownloadPath == selectedPath && !window.Editor.HasError && selected.Disposed, "Local picker result was not applied and disposed.");
            Require(!wrongThread && config.DownloadPath == originalPath, "Folder picker changed live configuration or raised bindings off the UI thread.");

            FixtureStorageFolder remote = new FixtureStorageFolder(new Uri("content://fixture/nonlocal"));
            provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(new IStorageFolder[] { remote });
            Click(browse);
            await WaitUntilAsync(() => !window.Editor.IsBusy);
            Require(window.Editor.HasError && window.Editor.DownloadPath == selectedPath && remote.Disposed, "Nonlocal folder was accepted or not disposed.");
            // A provider response after the editor lifetime ends must still be disposed.
            provider.Result = late.Task;
            Click(browse);
            await WaitUntilAsync(() => provider.PickerCalls == 5);
            window.Editor.Dispose();
            var ignored = new FixtureStorageFolder(new Uri(Path.Combine(profile, "late ignored")));
            late.SetResult(new IStorageFolder[] { ignored });
            await WaitUntilAsync(() => !window.Editor.IsBusy);
            Require(ignored.Disposed && window.Editor.DownloadPath == selectedPath && config.DownloadPath == originalPath,
                "A late picker result escaped disposal or changed a completed editor/live config.");
            window.Close();
            await dialog.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                cancelled.TrySetCanceled();
                pending.TrySetCanceled();
                late.TrySetCanceled();
                if (window.IsVisible)
                {
                    await WaitUntilAsync(() => !window.Editor.IsBusy);
                    window.CloseWithoutAsking();
                }
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SettingsChecks: " + exception));
        }
    }

    private static async Task AssertErrorInViewportAsync(SettingsWindow window)
    {
        TextBlock error = window.Editor.FindControl<TextBlock>("SettingsError")!;
        // The settings window has a category navigation ScrollViewer ahead of the page one: use the one that holds the error.
        ScrollViewer scroll = error.FindAncestorOfType<ScrollViewer>() ?? throw new InvalidOperationException("The settings error is not inside a ScrollViewer.");
        try
        {
            await WaitUntilAsync(() =>
            {
                Point? point = error.TranslatePoint(new Point(0, 0), scroll);
                return error.IsVisible && error.Bounds.Height > 0 && point.HasValue &&
                    point.Value.Y >= -1 && point.Value.Y + error.Bounds.Height <= scroll.Bounds.Height + 1;
            });
        }
        catch
        {
            window.UpdateLayout();
            Console.WriteLine("SMOKE settings error layout failure: window=" + window.Bounds
                + "; state=" + window.WindowState + "; scale=" + window.RenderScaling);
            Console.WriteLine("SMOKE settings error: text=" + error.Text + "; bounds=" + error.Bounds
                + "; window-origin=" + error.TranslatePoint(new Point(0, 0), window)
                + "; scroll-origin=" + error.TranslatePoint(new Point(0, 0), scroll)
                + "; visible=" + error.IsEffectivelyVisible + "; desired=" + error.DesiredSize);
            Console.WriteLine("SMOKE settings scroll: bounds=" + scroll.Bounds
                + "; window-origin=" + scroll.TranslatePoint(new Point(0, 0), window)
                + "; offset=" + scroll.Offset + "; extent=" + scroll.Extent + "; viewport=" + scroll.Viewport);
            Program.CaptureWindow(window, "smoke-settings-error-failure.png");
            throw;
        }
    }

    private static Button FindButton(SettingsWindow window, string content) => window.Editor.FindControl<Button>(content switch
    {
        "Save & Close" => "SaveSettingsButton",
        "Browse" => "BrowseButton",
        "Cancel" => "CancelSettingsButton",
        _ => throw new ArgumentOutOfRangeException(nameof(content))
    }) ?? throw new InvalidOperationException("The settings action is missing: " + content);

    private static async Task<Button> WaitForButtonAsync(SettingsWindow window, string content)
    {
        Button button = FindButton(window, content);
        await WaitUntilAsync(() =>
        {
            window.UpdateLayout();
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0)
                return false;
            Point? position = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
            Visual? hit = position.HasValue ? window.InputHitTest(position.Value) as Visual : null;
            return ReferenceEquals(hit, button) || ReferenceEquals(hit?.FindAncestorOfType<Button>(), button);
        });
        return button;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? describe = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(describe == null ? "Settings smoke condition was not met."
                    : "Settings smoke condition was not met. " + describe());
            await Task.Delay(20);
        }
    }

    internal sealed class FixtureStorageProviderFactory : IStorageProviderFactory
    {
        private readonly IStorageProvider _provider;
        public FixtureStorageProviderFactory(IStorageProvider provider) => _provider = provider;
        public IStorageProvider CreateProvider(TopLevel topLevel) => _provider;
    }

    internal sealed class FixtureStorageProvider : IStorageProvider
    {
        public bool CanOpen => false;
        public bool CanSave => PickedSaveFile != null;
        internal IStorageFile? PickedSaveFile { get; set; }
        public bool CanPickFolder { get; set; } = true;
        public int PickerCalls { get; private set; }
        public Task<IReadOnlyList<IStorageFolder>> Result { get; set; } = Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options)
        {
            Require(!options.AllowMultiple, "Settings picker unexpectedly allowed multiple folders.");
            PickerCalls++;
            return Result;
        }
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => Task.FromResult(PickedSaveFile);
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
    }

    internal sealed class FixtureStorageFolder : IStorageFolder
    {
        public FixtureStorageFolder(Uri path) => Path = path;
        public string Name => "Fixture folder";
        public Uri Path { get; }
        public bool CanBookmark => false;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public IAsyncEnumerable<IStorageItem> GetItemsAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetFolderAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFile?> GetFileAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFile?> CreateFileAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFolder?> CreateFolderAsync(string name) => throw new NotSupportedException();
    }
}
