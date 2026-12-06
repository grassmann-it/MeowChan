using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Lifecycle;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ManagedMediaEntryPointTests
{
    [Fact]
    public void EmptyMediaPageExposesManagedImagesToTheKeyboard() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("The empty view must not open archive data."));
        Window window = new() { Content = page };
        int openings = 0;
        page.AttachManagedImages(() =>
        {
            openings++;
            return Task.CompletedTask;
        }, (_, _, _) => throw new InvalidOperationException("No media can be copied from an empty view."));
        try
        {
            typeof(MediaPage).GetField("_snapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(page, new MediaLibrarySnapshot([], [], [], complete: true));
            page.IsAvailable = true;
            window.Show();
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Empty(page.Grid.Items);
            Assert.False(page.ToolbarRow.IsEffectivelyVisible);
            Button more = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "MediaMore");
            Assert.True(more.IsEffectivelyVisible && more.Focus(NavigationMethod.Tab));
            MenuFlyout menu = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
            menu.ShowAt(more);
            window.UpdateLayout();
            MenuItem open = Assert.Single(menu.Items.OfType<MenuItem>(),
                item => AutomationProperties.GetAutomationId(item) == "MediaManagedImages");
            Assert.Equal(Texts.T("media.managed.open") + "…", AutomationProperties.GetName(open));
            Assert.True(open.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal(1, openings);
            menu.Hide();
            page.IsAvailable = false;
            menu.ShowAt(more);
            Assert.False(Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaManagedImages").IsEnabled);

        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void LocalSourceQueryOpensOnlyMatchingManagedImages() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ManagedMediaEntry keep = Image("keep.png");
        ManagedMediaEntry discard = Image("discard.png");
        IReadOnlySet<Guid>? opened = null;
        MediaPage page = new(_ => throw new FileNotFoundException())
        {
            ReadManagedSource = _ => Task.FromResult<IReadOnlyList<ManagedMediaEntry>>([keep, discard]),
            OpenManagedMatches = ids => { opened = ids; return Task.CompletedTask; }
        };
        Window window = new() { Content = page };
        try
        {
            window.Show();
            page.IsAvailable = true;
            await page.ActivateAsync();
            Button results = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaManagedMatches");
            Assert.True(page.TryApplySavedFilter(new SavedFilter(Guid.NewGuid(), "Local", "source:local source:meowchan-managed keep",
                1, UsesSourceKinds: true)));
            await page.PresentTask;
            Assert.True(results.IsEffectivelyVisible);
            results.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(keep.Id, Assert.Single(opened!));
            Assert.True(page.TryApplySavedFilter(new SavedFilter(Guid.NewGuid(), "Remote", "-source:local", 1, UsesSourceKinds: true)));
            await page.PresentTask;
            Assert.False(results.IsVisible);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }

        static ManagedMediaEntry Image(string name) =>
            new(Guid.NewGuid(), name, "image/png", 1, 1, new string('a', 64), 1, false, false, DateTimeOffset.UtcNow, null);
    });

    [Fact]
    public void ManagedImagesEnterOpensOnlyTheFocusedImageAndKeepsTrashActionsSeparate() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        new Config
        {
            DownloadPath = Path.Combine(folder.Path, "downloads"), DownloadsPaused = true,
            AutomaticUpdateChecks = false, MinimumFreeSpaceGiB = 0
        }.SaveConfig(profile);
        await using DesktopSessionHost host = new(profile, providers: []);
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        ManagedMediaEntry selected = await Import("selected.png");
        ManagedMediaEntry focused = await Import("focused.png");
        ManagedMediaEntry parked = await Import("parked.png");
        await host.MoveManagedImageToTrashAsync(parked, default);

        Window owner = new() { Width = 900, Height = 750 };
        owner.Show();
        ManagedMediaDialog dialog = new(host, _ => throw new InvalidOperationException("Unexpected legacy trash."), selected.Id);
        try
        {
            Task shown = dialog.ShowDialog(owner);
            TabControl tabs = Find<TabControl>(dialog, "ManagedMediaTabs");
            Button open = Find<Button>(dialog, "ManagedMediaOpen");
            await BooruTestSupport.WaitAsync(() => open.IsEffectivelyEnabled, "managed images loaded");
            dialog.UpdateLayout();
            TabItem imagesTab = Find<TabItem>(dialog, "ManagedMediaImagesTab");
            TabItem trashTab = Find<TabItem>(dialog, "ManagedMediaTrashTab");
            Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.open"), 2), imagesTab.Header);
            Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.open"), 2), AutomationProperties.GetName(imagesTab));
            Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.trash"), 1), trashTab.Header);
            Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.trash"), 1), AutomationProperties.GetName(trashTab));
            ListBox images = Find<ListBox>(dialog, "ManagedMediaImages");
            Assert.Equal(Texts.T("media.managed.list"), AutomationProperties.GetName(images));
            Assert.Equal(Texts.T("media.managed.view"), AutomationProperties.GetName(open));
            Assert.Equal(selected.Id, Assert.IsType<ManagedMediaEntry>(images.SelectedItem).Id);
            ListBoxItem imageRow = Row(images, focused);
            Assert.True(imageRow.Focus(NavigationMethod.Tab));

            Send(imageRow, Key.Enter, handled: true);
            Send(imageRow, Key.Enter, modifiers: KeyModifiers.Control);
            Send(imageRow, Key.Space);
            Assert.True(open.IsEffectivelyEnabled);
            Assert.Empty(dialog.OwnedWindows);
            images.SelectedIndex = 1 - images.IndexFromContainer(imageRow);
            Assert.True(imageRow.IsFocused);

            Assert.True(Send(imageRow, Key.Enter));
            Assert.Equal(focused.Id, Assert.IsType<ManagedMediaEntry>(images.SelectedItem).Id);
            Assert.False(open.IsEffectivelyEnabled);
            Button stop = Find<Button>(dialog, "ManagedMediaStop");
            Assert.True(stop.IsFocused);
            Assert.True(Send(stop, Key.Enter)); // held key while the image is loading

            await BooruTestSupport.WaitAsync(() => dialog.OwnedWindows.Any(), "managed image preview");
            Window preview = Assert.Single(dialog.OwnedWindows);
            Assert.Equal("ManagedMediaPreview", AutomationProperties.GetAutomationId(preview));
            Assert.Equal(focused.DisplayName, preview.Title);
            preview.UpdateLayout();
            Assert.Equal(focused.DisplayName, AutomationProperties.GetName(Find<Image>(preview, "ManagedMediaPreviewImage")));
            Button previewClose = Find<Button>(preview, "ManagedMediaPreviewClose");
            Assert.True(previewClose.IsFocused);
            Assert.True(Send(previewClose, Key.Enter)); // still the same press after crossing into the modal
            Assert.Same(preview, Assert.Single(dialog.OwnedWindows));
            Assert.True(Send(previewClose, Key.Enter, release: true));
            preview.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await BooruTestSupport.WaitAsync(() => open.IsEffectivelyEnabled && imageRow.IsFocused, "focus returned to the image row");
            Assert.Empty(dialog.OwnedWindows);

            tabs.SelectedIndex = 1;
            dialog.UpdateLayout();
            ListBox trash = Find<ListBox>(dialog, "ManagedMediaTrash");
            Button restore = Find<Button>(dialog, "ManagedMediaRestore");
            Assert.False(open.IsEffectivelyVisible);
            Assert.Equal(Texts.T("media.managed.trashList"), AutomationProperties.GetName(trash));
            Assert.Equal(Texts.T("media.managed.restore"), AutomationProperties.GetName(restore));
            ListBoxItem trashRow = Row(trash, parked);
            Assert.True(trashRow.Focus(NavigationMethod.Tab));
            Send(trashRow, Key.Enter);
            Assert.True(trashRow.IsFocused);
            Assert.True(restore.IsEffectivelyEnabled);
            Assert.Empty(dialog.OwnedWindows);
            Assert.True(restore.Focus(NavigationMethod.Tab));
            dialog.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            dialog.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            await BooruTestSupport.WaitAsync(() => trash.ItemCount == 0 && tabs.IsEffectivelyEnabled, "restore via the focused button");
            Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.open"), 3), imagesTab.Header);
            Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.trash"), 0), trashTab.Header);
            dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            await shown;

            ManagedMediaDialog filtered = new(host, _ => throw new InvalidOperationException("Unexpected legacy trash."),
                matching: new HashSet<Guid> { focused.Id });
            Task filteredShown = filtered.ShowDialog(owner);
            ListBox matchingImages = Find<ListBox>(filtered, "ManagedMediaImages");
            await BooruTestSupport.WaitAsync(() => matchingImages.ItemCount == 1, "matching managed image loaded");
            Assert.Equal(focused.Id, Assert.IsType<ManagedMediaEntry>(matchingImages.Items[0]).Id);
            Assert.Single(Find<TabControl>(filtered, "ManagedMediaTabs").Items);
            filtered.Close();
            await filteredShown;
        }
        finally { owner.Close(); }

        async Task<ManagedMediaEntry> Import(string name)
        {
            string path = Path.Combine(folder.Path, name);
            await File.WriteAllBytesAsync(path, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII="));
            return await host.ImportManagedImagePathAsync(path, default);
        }

        static T Find<T>(Window window, string id) where T : Control => Assert.Single(window.GetVisualDescendants().OfType<T>(),
            control => AutomationProperties.GetAutomationId(control) == id);

        static ListBoxItem Row(ListBox list, ManagedMediaEntry entry)
        {
            ManagedMediaEntry row = Assert.Single(list.Items.OfType<ManagedMediaEntry>(), item => item.Id == entry.Id);
            ListBoxItem container = Assert.IsType<ListBoxItem>(list.ContainerFromItem(row));
            Assert.StartsWith(row.DisplayName + " · " + row.MediaType, AutomationProperties.GetName(container));
            return container;
        }

        static bool Send(Control source, Key key, KeyModifiers modifiers = KeyModifiers.None, bool handled = false, bool release = false)
        {
            KeyEventArgs e = new()
            {
                RoutedEvent = release ? InputElement.KeyUpEvent : InputElement.KeyDownEvent,
                Key = key, KeyModifiers = modifiers, Source = source, Handled = handled
            };
            source.RaiseEvent(e);
            return e.Handled;
        }
    });

    [Fact]
    public void OldImageCopyRequiresASavedManualImportOccurrence()
    {
        MediaLibraryEntry imported = new(ManualImportIdentity.Thread(Guid.Parse("ee930dd8-3d3f-4bfc-a795-2988fdd0f775")), "Import", 0,
            DateTimeOffset.UnixEpoch, null, null, null, null, null, null, "synthetic-manifest", "asset-1", new string('a', 64), 100,
            "file", "original", "fixture.bmp", SavedMediaKind.Image, MediaLibraryPresence.Present, true, false)
        {
            ImportItemId = Guid.Parse("c5125653-058a-4771-b131-62314dc09c26").ToString("N")
        };
        Assert.True(MediaPage.CanCopyManagedImage(imported));
        Assert.False(MediaPage.CanCopyManagedImage(imported with { ImportItemId = null }));
        Assert.False(MediaPage.CanCopyManagedImage(imported with { Thread = new ResourceId("chan", "b", "123") }));
        Assert.False(MediaPage.CanCopyManagedImage(imported with { ImportItemId = "stale" }));
        Assert.False(MediaPage.CanCopyManagedImage(imported with { FolderItemId = "linked-readonly" }));
        Assert.False(MediaPage.CanCopyManagedImage(imported with { Presence = MediaLibraryPresence.Missing }));
        Assert.False(MediaPage.CanCopyManagedImage(imported with { Kind = SavedMediaKind.Video }));
    }
}
