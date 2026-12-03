using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Import;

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
            page.IsAvailable = true;
            window.Show();
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Empty(page.Grid.Items);
            Button open = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "MediaManagedImages");
            Assert.True(open.IsEffectivelyVisible && open.IsEffectivelyEnabled && HeaderBar.GetIsEnd(open));
            Assert.Equal(Texts.T("media.managed.open"), AutomationProperties.GetName(open));
            Assert.True(open.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal(1, openings);
            page.IsAvailable = false;
            Assert.False(open.IsEnabled);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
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
