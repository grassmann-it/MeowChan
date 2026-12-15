using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopSmoke;

internal static class GalleryTagSidebarChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly KeyModifiers Primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    internal static async Task RunAsync(MainWindow window)
    {
        string output = Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_TAG_SIDEBAR_OUTPUT") ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(output);
        DesktopSessionHost host = window.SessionHost;
        GalleryEntry[] entries = new GalleryEntry[6];
        for (int index = 0; index < entries.Length; index++)
        {
            entries[index] = await BoundEntryAsync(host.ProfileDirectory, index);
            Require(await host.SetFavoriteAsync(entries[index], true), "Could not save a fixture favorite.");
        }
        await host.SetMediaRatingAsync(FavoriteAssetKey.From(entries[0].Key.Thread, entries[0].Asset), 3);
        foreach (string tag in new[] { "cosplay", "set-a" })
            await host.SetThreadTagAsync((await host.DefinePrivateTagAsync(tag)).Tag, entries[0].Key.Thread, true);
        PrivateMediaTagTarget Target(int index) => GalleryMediaTagTarget.Resolve(entries[index], out _)
            ?? throw new InvalidOperationException("The fixture lost its attachment binding.");
        string[] suggestions = ["cute", "pov", "window-light", "street", "portrait", "blue", "amber", "backlit", "cloudy",
            "outdoors", "reflections", "paper", "wildflowers", "river-bank", "archway", "evening", "soft-focus", "silhouette"];
        foreach (string tag in suggestions) await host.DefinePrivateTagAsync(tag);
        foreach (string tag in suggestions.Take(2))
            await host.SetMediaTagAsync((await host.DefinePrivateTagAsync(tag)).Tag, Target(1), true);
        for (int index = 1; index <= 40; index++)
            await host.SetMediaTagAsync((await host.DefinePrivateTagAsync($"detail-{index:00}")).Tag, Target(2), true);

        await window.ArchivePage.OpenFavoritesGallery!(entries, entries[0].EntryKey, () => { });
        await GalleryViewerChecksAccess.WaitForLayoutAsync(window);
        ContentControl slot = window.FindControl<ContentControl>("GalleryHost")!;
        GalleryViewer viewer = (GalleryViewer)slot.Content!;
        await UntilAsync(() => Find<Image>(viewer, "GalleryImage").Source is Bitmap, "the first favorite to render");
        viewer.Focus();
        Press(viewer, Key.T, Primary | KeyModifiers.Shift);
        await UntilAsync(() => viewer.TagSurface?.Input.IsKeyboardFocusWithin == true, "Ctrl+Shift+T to focus media tags");
        QuickTagSurface surface = viewer.TagSurface!;
        GalleryThreadDock dock = Find<GalleryThreadDock>(surface, "GalleryThreadDock");
        ScrollViewer threadScroll = Find<ScrollViewer>(dock, "GalleryThreadDockScroll");
        ScrollViewer mediaScroll = Find<ScrollViewer>(surface, "GalleryTagPanelScroll");
        TextBlock summary = Find<TextBlock>(dock, "GalleryThreadDockSummary");
        Require(!dock.IsExpanded && summary.Text == "2 tags · 6 media", "The default dock is open or shows the wrong counts.");

        foreach (ThemeVariant theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            Application.Current!.RequestedThemeVariant = theme;
            await MoveAsync(viewer, entries[0]);
            window.QuickTagStampSet.Clear();
            Texts.SetLanguage("en");
            foreach ((int width, int height) in new[] { (1380, 850), (900, 850), (760, 850), (760, 480) })
            {
                viewer.PanelWidth = width == 1380 ? 320 : 280;
                await ResizeAsync(window, width, height);
                string key = $"{theme}-{width}x{height}".ToLowerInvariant();
                await CaptureAsync(key + "-closed");
                if (width == 1380 && height == 850)
                    VerifyDisabledButtonsContrast(window, theme, output, surface.UndoButton, surface.StampButton);
                PressAtFocus(window, Key.T, Primary);
                await UntilAsync(() => dock.GetVisualDescendants().OfType<GalleryThreadTagSection>()
                    .Any(section => section.Input.IsKeyboardFocusWithin),
                    "Ctrl+T to focus thread tags");
                Require(Find<Button>(dock, "GalleryStampStampAll").IsEnabled == false, "An empty stamp can be applied.");
                await CaptureAsync(key + "-open-empty");
                if (width == 1380 && height == 850)
                {
                    threadScroll.Offset = new Vector(0, threadScroll.Extent.Height);
                    await LayoutAsync(window);
                    VerifyDisabledButtonsContrast(window, theme, output,
                        Find<Button>(dock, "GalleryStampStampAll"), Find<Button>(dock, "GalleryStampApply"));
                }
                PressAtFocus(window, Key.T, Primary);
                Require(!dock.IsExpanded && surface.Input.IsKeyboardFocusWithin, "Ctrl+T did not return focus to the media editor.");
            }

            foreach (double panelWidth in new[] { 280.0, 360.0, 480.0 })
            {
                viewer.PanelWidth = panelWidth;
                await ResizeAsync(window, 1380, 850);
                Require(!dock.IsExpanded, "The dock must start closed for the raster check.");
                AssertSidebarRaster(viewer, surface, dock, $"{theme} {panelWidth} dock closed");
                PressAtFocus(window, Key.T, Primary);
                await UntilAsync(() => dock.IsExpanded, "Ctrl+T to open the dock for the raster check");
                await LayoutAsync(window);
                AssertSidebarRaster(viewer, surface, dock, $"{theme} {panelWidth} dock open");
                PressAtFocus(window, Key.T, Primary);
                await UntilAsync(() => !dock.IsExpanded, "Ctrl+T to close the dock after the raster check");
            }

            viewer.PanelWidth = 320;
            await ResizeAsync(window, 1380, 850);
            window.QuickTagStampSet.Replace(suggestions.Take(3));
            Click(dock.Header);
            Click(Find<Button>(dock, "GalleryMarkAll"));
            Require(viewer.Marks?.Count == 6, "Select all media did not mark all six favorites.");
            Require(AutomationProperties.GetName(surface.Input) == "Tags for marked media (6)",
                "The media field did not announce the marked targets.");
            Button apply = Find<Button>(dock, "GalleryStampApply");
            Require(apply.IsEnabled && summary.Text?.Contains("6 marked", StringComparison.Ordinal) == true, "The dock did not show the marked scope.");
            await CaptureAsync($"{theme}-1380x850-marked".ToLowerInvariant());
            Click(dock.Header);
            PressAtFocus(window, Key.Enter, Primary | KeyModifiers.Shift);
            await UntilAsync(() => summary.Text?.Contains("Stamped", StringComparison.Ordinal) == true, "a stamp result in the collapsed dock");
            Require(!dock.IsExpanded && host.GetPrivateTagSnapshot().Snapshot!.TagsOf(Target(0)).Count == 3,
                "The shortcut did not apply the stamp while the dock was closed.");
            Texts.SetLanguage("de");
            string translated = Texts.T("tags.quick.dock.stampResult", Texts.Count("tags.quick.files", 6));
            await UntilAsync(() => summary.Text == translated && AutomationProperties.GetItemStatus(dock.Header)?.EndsWith(
                " · " + translated, StringComparison.Ordinal) == true, "the existing stamp result to follow the language change");
            Require(!dock.IsExpanded, "Changing language opened the dock.");
            Texts.SetLanguage("en");
            await CaptureAsync($"{theme}-1380x850-collapsed-result".ToLowerInvariant());
            Click(dock.Header);
            Button undo = Find<Button>(dock, "GalleryStampUndo");
            await UntilAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo to become available");
            threadScroll.Offset = new Vector(0, threadScroll.Extent.Height);
            await CaptureAsync($"{theme}-1380x850-apply-undo".ToLowerInvariant());
            Click(undo);
            await UntilAsync(() => !undo.IsEffectivelyVisible, "the stamp to be undone");
            Require(host.GetPrivateTagSnapshot().Snapshot!.TagsOf(Target(0)).Count == 0, "Undo left stamp tags behind.");
            Click(surface.MarkedClearButton);
            Click(dock.Header);
            await MoveAsync(viewer, entries[2]);
            Require(!dock.IsExpanded && summary.Text == "2 tags · 6 media" && surface.AssignedButtons.Count == 40,
                "Navigation did not clear the result or show all assigned media tags.");
            mediaScroll.Offset = new Vector(0, 190);
            await RevealScrollbarAsync(window, mediaScroll);
            await CaptureAsync($"{theme}-1380x850-long-tags".ToLowerInvariant());
            await ResizeAsync(window, 760, 850);
            viewer.PanelWidth = 280;
            mediaScroll.Offset = new Vector(0, 200);
            await RevealScrollbarAsync(window, mediaScroll);
            await CaptureAsync($"{theme}-760x850-long-tags".ToLowerInvariant());

            viewer.SidePanel.PostButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await LayoutAsync(window);
            Require(!viewer.IsTagPanelOpen && viewer.SidePanel.Segment == GallerySidePanelSegment.Post
                && !viewer.SidePanel.GetVisualDescendants().OfType<GalleryThreadDock>().Any(item => item.IsEffectivelyVisible),
                "The thread dock appeared in Post.");
            await CaptureAsync($"{theme}-760x850-post".ToLowerInvariant());
            Click(viewer.SidePanel.TagsButton);
            await LayoutAsync(window);
            surface = viewer.TagSurface!;
            dock = Find<GalleryThreadDock>(surface, "GalleryThreadDock");
            threadScroll = Find<ScrollViewer>(dock, "GalleryThreadDockScroll");
            mediaScroll = Find<ScrollViewer>(surface, "GalleryTagPanelScroll");
            summary = Find<TextBlock>(dock, "GalleryThreadDockSummary");
        }

        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        await MoveAsync(viewer, entries[1]);
        Require(surface.Execute(new(QuickTagKeyAction.MarkNext)), "Could not mark one medium.");
        await UntilAsync(() => viewer.CurrentEntry?.EntryKey == entries[2].EntryKey && viewer.Marks?.Count == 1,
            "one medium to stay marked after advancing");
        foreach ((string locale, string singular) in new[] { ("es", "1 marcado"), ("fr", "1 marqué") })
        {
            Texts.SetLanguage(locale);
            await LayoutAsync(window);
            Require(summary.Text?.EndsWith(" · " + singular, StringComparison.Ordinal) == true,
                "The dock did not show the singular mark in " + locale + ".");
            string fieldName = Texts.T("tags.quick.dock.markedMediaField", 1);
            Require(AutomationProperties.GetName(surface.Input) == fieldName
                && AutomationProperties.GetName(Find<TextBox>(surface.Input, "PART_TextBox")) == fieldName,
                "The marked target name did not reach the media editor in " + locale + ".");
            Require(AutomationProperties.GetName(surface) == Texts.T("tags.quick.name", Texts.Count("tags.quick.files", 1)),
                "The Tags surface still named the marked target in the previous language.");
        }
        Click(surface.MarkedClearButton);
        Require(AutomationProperties.GetName(surface.Input) == Texts.T("tags.quick.dock.mediaField"),
            "Clearing the mark did not restore the single-media field name.");
        foreach (string locale in new[] { "de", "es", "ru" })
        {
            Texts.SetLanguage(locale);
            Require(Texts.Language == locale, $"The {locale} pack is unavailable.");
            Click(dock.Header);
            await CaptureAsync($"dark-760x850-{locale}-open");
            Click(dock.Header);
        }
        Texts.SetLanguage("en");
        Click(dock.Header);
        await UntilAsync(() => host.Config.GalleryThreadDockExpanded, "the expanded preference to persist");
        Click(Find<Button>(viewer, "GalleryClose"));
        await window.GalleryCleanupTask.WaitAsync(Deadline);

        (IReadOnlyList<TagQueueItem> items, _) = TagQueueActions.ItemsOf(entries, DateTimeOffset.UtcNow);
        await host.EnqueueTagQueueAsync(items);
        TagQueueSnapshot queue = await host.LoadTagQueueAsync();
        Require(window.ShowTaggingPage(), "The Tagging page could not open.");
        await window.OpenTaggingWalkAsync(queue, queue.Items, entries, entries[0].EntryKey);
        await GalleryViewerChecksAccess.WaitForLayoutAsync(window);
        viewer = (GalleryViewer)slot.Content!;
        await UntilAsync(() => viewer.IsTaggingMode && viewer.TagSurface is { } tagSurface
            && tagSurface.GetVisualDescendants().OfType<GalleryThreadDock>().Any(queueDock => queueDock.IsEffectivelyVisible && queueDock.Bounds.Height > 0),
            "the queue Tags panel and its dock to finish layout");
        surface = viewer.TagSurface!;
        dock = Find<GalleryThreadDock>(surface, "GalleryThreadDock");
        Require(dock.IsExpanded && !dock.GetVisualDescendants().OfType<MediaStampBar>().Any(), "The queue did not restore the thread-only dock.");
        await CaptureAsync("dark-760x850-queue");
        TaggingWalk? walk = window.GalleryTagging;
        QuickTagStamp stamp = surface.Session.Stamp;
        await ResizeAsync(window, 1380, 850);
        Click(Find<Button>(viewer, "GalleryModeView"));
        Require(!viewer.IsTaggingMode && !viewer.IsTagPanelOpen, "View did not park the queue and close its Tags panel.");
        viewer.Focus();
        Press(viewer, Key.T, Primary | KeyModifiers.Shift);
        await UntilAsync(() => viewer.TagSurface is { } viewSurface && viewSurface.GetVisualDescendants().OfType<GalleryThreadDock>()
            .Any(viewDock => viewDock.IsExpanded && viewDock.GetVisualDescendants().OfType<MediaStampBar>().Any()),
            "View to reopen the expanded dock with batch actions");
        surface = viewer.TagSurface!;
        dock = Find<GalleryThreadDock>(surface, "GalleryThreadDock");
        Require(ReferenceEquals(stamp, surface.Session.Stamp), "The View fixture did not reuse the queue stamp.");
        Click(Find<Button>(viewer, "GalleryModeTag"));
        await LayoutAsync(window);
        Require(viewer.IsTaggingMode && walk != null && ReferenceEquals(walk, window.GalleryTagging), "Tag did not resume the parked queue.");
        Require(ReferenceEquals(surface, viewer.TagSurface) && dock.IsExpanded
            && !dock.GetVisualDescendants().OfType<MediaStampBar>().Any()
            && AutomationProperties.GetName(dock.Header) == Texts.T("gallery.thread"),
            "Resuming reused the Tags panel but did not restore its thread-only dock.");
        await CaptureAsync("dark-1380x850-queue-resumed");
        Click(Find<Button>(viewer, "GalleryClose"));
        await window.GalleryCleanupTask.WaitAsync(Deadline);
        Console.WriteLine("Gallery tag sidebar smoke passed.");

        async Task CaptureAsync(string key)
        {
            await LayoutAsync(window);
            Program.CaptureWindow(window, $"gallery-tags-{key}.png", output);
        }
    }

    private static void VerifyDisabledButtonsContrast(Window window, ThemeVariant theme, string output, params Button[] buttons)
    {
        List<string> failures = new();
        Avalonia.Media.Color expectedMuted = SmokeThemeResources.Color(window, "Workspace.Muted");
        foreach (Button button in buttons)
        {
            Require(!button.IsEnabled && button.IsEffectivelyVisible, $"Expected {button.Name} to be visible and disabled.");
            string image = $"gallery-tags-{theme.ToString().ToLowerInvariant()}-disabled-{button.Name}.png";
            CommandButtonContrastChecks.VerifyRenderedContrast(window, button, theme, "disabled", "gallery-tag-sidebar",
                image, failures, output, expectedMuted);
        }
        Require(failures.Count == 0, "Disabled tag sidebar contrast: " + string.Join("; ", failures));
    }

    private static async Task<GalleryEntry> BoundEntryAsync(string profile, int index)
    {
        string post = (81 + index).ToString(CultureInfo.InvariantCulture);
        string file = $"favorite-{index + 1}.png";
        GalleryEntry fixture = await GalleryToolbarLayoutChecks.EntryAsync(Path.Combine(profile, "gallery-tag-sidebar", post), file, post, post, index % 2);
        MediaAssetReference asset = fixture.Asset;
        MediaProviderMetadata provider = new(post, "original", "https://offline.invalid/" + file, file, asset.Length, asset.Md5, asset.Sha256);
        string revision = MediaRevisionKeys.CreateAttachmentKey(fixture.Key.Thread, post, 0, provider);
        MediaAttachmentBinding binding = new(new(fixture.Key.Thread, post, 0, revision),
            MediaRevisionKeys.CreateAcquisitionKey(fixture.Key.Thread, provider), asset.AssetId, provider,
            new(asset.Length, asset.Md5, asset.Sha256),
            new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch, "fixture-profile", "fixture-owner", fixture.Key.Thread.Source, 1));
        string manifest = Path.Combine(fixture.Key.Directory, ".meowchan-manifest.json");
        using JsonDocument original = JsonDocument.Parse(await File.ReadAllTextAsync(manifest));
        JsonElement record = original.RootElement.GetProperty("Entries").GetProperty(file);
        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new
        {
            Version = 3, Entries = new Dictionary<string, object> { [file] = record },
            Assets = new Dictionary<string, object> { [asset.AssetId] = new { RequestedFileName = file, Entry = record } },
            AttachmentBindings = new Dictionary<string, MediaAttachmentBinding> { [revision] = binding }
        }));
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(fixture.Key.Directory);
        CapturedAttachment attachment = new(0, post, Url: provider.Url, OriginalFileName: file, ExpectedSize: asset.Length,
            ExpectedMd5: asset.Md5) { ExpectedSha256 = asset.Sha256, AttachmentRevisionKey = revision };
        return fixture with
        {
            Manifest = snapshot, Asset = snapshot.GetPage().Single(),
            Post = fixture.Post! with { Attachments = [attachment] }, Attachment = attachment,
            AttachmentResolution = MediaAttachmentResolver.Resolve(snapshot, fixture.Key.Thread, post, attachment)
                ?? throw new InvalidOperationException("The smoke could not bind its exact media version.")
        };
    }

    // UI-Ne2: the undo and stamp buttons sit in their own row above the dock (never under it), share one width, and the counter sits against the close button.
    private static void AssertSidebarRaster(GalleryViewer viewer, QuickTagSurface surface, GalleryThreadDock dock, string context)
    {
        Border pinned = Find<Border>(surface, "GalleryTagPanelPinnedActions");
        Button undo = surface.UndoButton, stamp = surface.StampButton;
        Rect Bounds(Control control, Visual relativeTo) => new(control.TranslatePoint(default, relativeTo) ?? default, control.Bounds.Size);
        Rect pinnedBox = Bounds(pinned, surface), dockBox = Bounds(dock, surface);
        Rect undoBox = Bounds(undo, surface), stampBox = Bounds(stamp, surface);
        Require(pinnedBox.Bottom <= dockBox.Top + 0.5, $"The pinned undo/stamp row reaches into the thread dock ({context}).");
        Require(undoBox.Bottom <= dockBox.Top + 0.5 && stampBox.Bottom <= dockBox.Top + 0.5, $"The thread dock covers undo or stamp ({context}).");
        Require(Math.Abs(undoBox.Top - stampBox.Top) <= 0.5, $"Undo and stamp do not share one row: tops {undoBox.Top} vs {stampBox.Top} ({context}).");
        Require(stampBox.Left >= undoBox.Right && stampBox.Left - undoBox.Right <= 9, $"Undo and stamp are not side by side ({context}).");
        Require(Math.Abs(undoBox.Width - stampBox.Width) <= 1, $"Undo and stamp differ in width: {undoBox.Width} vs {stampBox.Width} ({context}).");
        Require(Math.Abs(undoBox.Width + stampBox.Width + (stampBox.Left - undoBox.Right) - pinnedBox.Width) <= 1,
            $"Undo and stamp do not span the full row width {pinnedBox.Width} ({context}).");
        Require(Math.Abs(undoBox.Left - pinnedBox.Left) <= 1 && Math.Abs(stampBox.Right - pinnedBox.Right) <= 1,
            $"Undo and stamp do not fill the pinned row ({context}).");
        Require(Math.Abs(pinnedBox.Left - Bounds(Find<Control>(surface, "GalleryTagPanelTags"), surface).Left) <= 1,
            $"The pinned row does not start on the content edge ({context}).");
        MediaPositionPill pill = viewer.SidePanel.Position;
        Rect pillBox = Bounds(pill, viewer.SidePanel), closeBox = Bounds(viewer.SidePanel.CloseButton, viewer.SidePanel);
        Require(pill.IsVisible && closeBox.Left - pillBox.Right <= MediaSidebarHeader.HeaderGap + 1 && closeBox.Left - pillBox.Right >= 0,
            $"The position pill does not sit against the close button ({context}).");
    }

    private static async Task MoveAsync(GalleryViewer viewer, GalleryEntry target)
    {
        while (viewer.CurrentEntry?.EntryKey != target.EntryKey)
        {
            int current = viewer.Filmstrip.CurrentIndex;
            int goal = Enumerable.Range(0, viewer.Filmstrip.Count).Single(index => viewer.Filmstrip.EntryAt(index)?.EntryKey == target.EntryKey);
            int direction = Math.Sign(goal - current);
            GalleryEntryKey expected = viewer.Filmstrip.EntryAt(current + direction)!.EntryKey;
            if (direction != 0)
                viewer.TagSurface!.Execute(new(direction > 0 ? QuickTagKeyAction.Next : QuickTagKeyAction.Previous));
            await UntilAsync(() => viewer.CurrentEntry?.EntryKey == expected && viewer.TagPanelController?.Entry.EntryKey == expected,
                "the Tags sidebar to follow navigation");
        }
    }

    private static async Task ResizeAsync(Window window, int width, int height)
    {
        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        await UntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height), $"window size {width}×{height}");
        await LayoutAsync(window);
    }

    private static async Task RevealScrollbarAsync(Window window, ScrollViewer scroll)
    {
        await LayoutAsync(window);
        Require(scroll.Offset.Y > 0 && scroll.Extent.Height > scroll.Viewport.Height, "The long list did not scroll.");
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1")
        {
            using MediaNativeInput input = new(window);
            await input.MoveAsync(scroll, new Point(scroll.Bounds.Width - 6, scroll.Bounds.Height / 2), requireHitTest: false);
        }
    }

    private static async Task LayoutAsync(Window window)
    {
        for (int pass = 0; pass < 3; pass++)
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }

    private static async Task UntilAsync(Func<bool> condition, string expectation)
    {
        DateTime deadline = DateTime.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Waited for " + expectation);
            await Task.Delay(20);
        }
    }

    private static T Find<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressAtFocus(Window window, Key key, KeyModifiers modifiers) =>
        Press((Control)window.FocusManager!.GetFocusedElement()!, key, modifiers);

    private static void Press(Control source, Key key, KeyModifiers modifiers) =>
        source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
