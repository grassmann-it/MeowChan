using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InlineConfirmationFullscreenTests
{
    [Fact]
    public void EscapeCancelsTaggingClearAndKeepsFullscreenAndTheQueue() => WithFullscreenShell(async (window, host) =>
    {
        TagQueueItem item = new(new("4chan", "g", "123"), host.ProfileDirectory, "asset-1", new string('a', 64),
            1, "media-1", "original", "1", null, null, null, false, null, "1.png", SavedMediaKind.Image,
            TagQueueState.Open, DateTimeOffset.UnixEpoch);
        await host.EnqueueTagQueueAsync([item]);
        string path = Path.Combine(host.ProfileDirectory, TagQueueStore.FileName);
        byte[] before = await File.ReadAllBytesAsync(path);
        Assert.True(window.ShowTaggingPage());
        await BooruTestSupport.WaitAsync(() => window.TaggingPage is { IsBusy: false, Queue.Count: 1 }, "the tagging queue");
        TaggingPage page = window.TaggingPage!;
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Button more = page.SelectionMoreButton;
        Assert.True(more.IsEffectivelyVisible);
        page.ShowSelectionMenu();
        ContextMenu menu = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
        MenuItem clear = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tagging.clear"));
        Assert.True(clear.IsEffectivelyEnabled && clear.Command!.CanExecute(null));
        ContextGestures.Click(clear);
        window.UpdateLayout();
        Assert.Null(page.OpenSelectionMenu);
        Assert.True(page.ClearQuestionOpen);
        Button cancel = Assert.IsAssignableFrom<Button>(FindButton(page, "tagging.clear-cancel"));
        await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "focus on Cancel clear queue");
        Assert.True(cancel.IsFocused);

        Button stamp = Assert.IsAssignableFrom<Button>(FindButton(page, "tagging.stamp"));
        Flyout flyout = Assert.IsType<Flyout>(stamp.Flyout);
        flyout.ShowAt(stamp);
        TextBox editor = Assert.IsAssignableFrom<Control>(flyout.Content).GetVisualDescendants().OfType<TextBox>()
            .Single(control => AutomationProperties.GetAutomationId(control) == "tagging.stamp-input");
        await BooruTestSupport.WaitAsync(() => flyout.IsOpen && editor.IsFocused, "focus in the open stamp editor");

        PressEscape(window);

        Assert.False(flyout.IsOpen);
        // The TOGGLE audit returns focus to the working queue row after dismissal.
        Assert.True(page.ShownList.IsKeyboardFocusWithin);
        Assert.True(page.ClearQuestionOpen);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));

        PressEscape(window);

        Assert.False(page.ClearQuestionOpen);
        Assert.True(page.ShownList.IsKeyboardFocusWithin);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Single(host.GetTagQueue()!.Items);
    }, toolbarLayouts: ToolbarLayoutSet.Empty.With("TaggingActions", ToolbarLayout.Default with
    {
        Items = [new("tagging.toolbar.clear", ToolbarPlacement.Menu, false)]
    }).Format());

    [Fact]
    public void EscapeCancelsFolderSourceRemovalAndKeepsFullscreenAndTheSource() => WithFullscreenShell(async (window, host) =>
    {
        using TempDirectory folder = new();
        BooruComponentDispatcher.Checkpoint("linking the folder before opening Settings");
        FolderSourceRoot source = await host.AddFolderSourceAsync(folder.Path, "Photos", includeSubfolders: false);
        ContentControl settings = window.FindControl<ContentControl>("SettingsPageHost")!;
        window.FindControl<Button>("SettingsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.Checkpoint("waiting for the Settings page to mount");
        ContextGestures.CommitRender(window);
        await BooruTestSupport.WaitAsync(() => settings.Content is SettingsEditor { IsEffectivelyVisible: true, CanCommit: true },
            "the editable Settings page");
        var editor = Assert.IsType<SettingsEditor>(settings.Content);
        Assert.True(editor.RevealSetting(SettingsFieldId.MediaFolders));
        ContextGestures.Settle(window);
        var panel = Assert.IsType<FolderSourcesPanel>(editor.FolderSourcesSection);
        string removeName = "FolderSourceRemove_" + FolderSourceIdentity.Format(source.Id);
        var remove = Assert.IsAssignableFrom<Button>(FindButton(panel, removeName));
        Assert.True(remove.IsEffectivelyVisible && remove.IsEffectivelyEnabled);
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => FindButton(panel, "FolderSourceRemoveKeep") is { IsFocused: true }, "focus on Keep folder");
        Assert.True(FindButton(panel, "FolderSourceRemoveConfirm")!.IsEffectivelyVisible);

        PressEscape(window);

        Assert.Null(FindButton(panel, "FolderSourceRemoveConfirm"));
        Assert.True(FindButton(panel, removeName)!.IsFocused);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.Equal(source.Id, Assert.Single(host.ListFolderSources()).Root.Id);
    });

    private static Button? FindButton(Control root, string id) => root.GetVisualDescendants().OfType<Button>()
        .SingleOrDefault(button => AutomationProperties.GetAutomationId(button) == id);

    private static void PressEscape(MainWindow window)
    {
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
    }

    private static void WithFullscreenShell(Func<MainWindow, DesktopSessionHost, Task> test, string toolbarLayouts = "") => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ToolbarLayoutSet originalLayouts = ToolbarCustomization.Current;
        try { BooruComponentDispatcher.Wait(ExerciseAsync()); }
        finally { ToolbarCustomization.Load(originalLayouts.Format()); }

        async Task ExerciseAsync()
        {
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), DownloadsPaused = true, FolderSourceBackgroundHashing = false,
                FirstRunSetupVersion = 1, WorkspaceMode = "Advanced", Language = "en", ToolbarLayouts = toolbarLayouts
            }.SaveConfig(profile.Path);
            await using DesktopSessionHost host = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(host) { Width = 1440, Height = 800, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            window.ToggleFullscreen();
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            await test(window, host);
        }
    });
}
